"""CLI-only smoke check of the versioned MCP schema, renderer, and WAV analyzer."""
import argparse
import hashlib
import json
import math
from pathlib import Path
import subprocess
import tempfile

class Mcp:
    def __init__(self, project_dll, directory):
        self.directory = directory
        self.n = 0
        self.p = subprocess.Popen(
            ["dotnet", project_dll, "--stdio", "--output-dir", str(directory),
             "--allowed-output-root", str(directory)],
            stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, encoding="utf-8",
        )

    def call(self, method, params):
        self.n += 1
        self.p.stdin.write(json.dumps({"jsonrpc": "2.0", "id": self.n,
                                       "method": method, "params": params}) + "\n")
        self.p.stdin.flush()
        line = self.p.stdout.readline()
        if not line:
            raise RuntimeError(f"MCP terminated while calling {method}, status={self.p.poll()}")
        response = json.loads(line)
        if response.get("id") != self.n or "error" in response:
            raise RuntimeError(response)
        return response["result"]

    def tool(self, name, params):
        result = self.call("tools/call", {"name": name, "arguments": params})
        if result.get("isError"):
            raise RuntimeError(result)
        return json.loads(result["content"][0]["text"])

    def generate(self, name, args):
        path = self.directory / name
        self.tool("generate_material", {**args, "outputPath": str(path)})
        assert path.exists(), path
        return path

    def analyze(self, path):
        r = self.tool("analyze_audio", {"inputPath": str(path)})["report"]
        assert math.isfinite(r["dynamics"]["peakDb"]), r
        assert isinstance(r["safety"]["clipped"], bool), r
        return r

    def __enter__(self):
        self.call("initialize", {"protocolVersion": "2024-11-05", "capabilities": {},
                                 "clientInfo": {"name": "physse-ci", "version": "1"}})
        return self

    def __exit__(self, *_):
        self.p.stdin.close()
        try:
            self.p.wait(timeout=5)
        except subprocess.TimeoutExpired:
            self.p.kill()
            self.p.wait()
        self.p.stdout.close()

LEGACY_CASES = {
    "contact.wav": {"phenomenon": "contact_fluid",
                    "scene": {"simulation": {"seed": 83, "durationSec": 0.5}}},
    "air.wav": {"phenomenon": "air_wind",
                "scene": {"continuousDurationSec": 0.7, "simulation": {"seed": 84}}},
}

def generate_legacy(m):
    hashes = {}
    for filename, kwargs in LEGACY_CASES.items():
        path = m.generate(filename, kwargs)
        r = m.analyze(path)
        assert not r["safety"]["isSilent"], (filename, r)
        hashes[filename] = hashlib.sha256(path.read_bytes()).hexdigest()
    return hashes

def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("dll", type=lambda x: str(Path(x).resolve()))
    parser.add_argument("--baseline-dll", type=lambda x: str(Path(x).resolve()))
    args = parser.parse_args()
    with tempfile.TemporaryDirectory() as tmp:
        base = Path(tmp)
        current = base / "current"
        current.mkdir()
        with Mcp(args.dll, current) as m:
            current_hashes = generate_legacy(m)
            schemas = {item["name"]: item["inputSchema"] for item in m.call("tools/list", {})["tools"]}
            g = schemas["generate_material"]["properties"]
            assert "flowing_water" in g["phenomenon"]["enum"], g["phenomenon"]
            common = {"phenomenon": "flowing_water",
                      "scene": {"continuousDurationSec": 0.65, "simulation": {"seed": 85},
                                "flowingWater": {"flowSpeedMs": 0.85, "waterDepthM": 0.12,
                                                 "slopeDeg": 4.0, "bedRoughnessM": 0.025,
                                                 "aeration": 0.35}}}
            water = m.generate("flow.wav", common)
            r = m.analyze(water)
            assert not r["safety"]["isSilent"] and not r["safety"]["clipped"], r
            assert 0.6 <= r["durationSec"] <= 0.8, r
            m.generate("still.wav", {"phenomenon": "flowing_water",
                         "scene": {**common["scene"], "flowingWater":
                                   {**common["scene"]["flowingWater"], "flowSpeedMs": 0.0}}})
            assert m.analyze(current / "still.wav")["safety"]["isSilent"]
            m.generate("foliage.wav", {"phenomenon": "air_wind",
                       "scene": {"continuousDurationSec": 0.7, "simulation": {"seed": 84},
                                 "airWind": {"leafRustleMix": 0.6, "leafSizeMm": 65.0,
                                             "leafDensity": 0.58}}})
            assert not m.analyze(current / "foliage.wav")["safety"]["isSilent"]
            assert (current / "foliage.wav").read_bytes() != (current / "air.wav").read_bytes()
            print("PASS MCP tools/list, contact, wind, moving water, still water, opt-in foliage and analyzer")

            contact = {
                "phenomenon": "contact_fluid",
                "scene": {
                    "bodyA": {"shape": "Sphere", "material": "Steel", "sizeMm": 30,
                              "position": [0.0, 0.4, 0.0], "velocity": [0.0, 0.0, 0.0]},
                    "bodyB": {"shape": "Plate", "material": "Steel", "isStatic": True,
                              "position": [0.0, 0.0, 0.0], "sizeMm3": [300, 4, 250],
                              "plateResonance": {"support": "SimplySupported", "dampingRatio": 0.015}},
                    "room": {"enableFloor": False, "enableReverb": False},
                    "simulation": {"strictContacts": True, "spatializeEmissions": True,
                                   "durationSec": 0.65, "enableImpact": True, "seed": 85},
                },
            }
            stationary = m.generate("no-contact.wav", contact)
            assert m.analyze(stationary)["safety"]["isSilent"]
            contact["scene"]["bodyA"]["velocity"] = [0.0, -1.0, 0.0]
            moving = m.generate("plate-contact.wav", contact)
            assert not m.analyze(moving)["safety"]["isSilent"]

            for end, filename, expect_silence in [(0.15, "early-stop.wav", True),
                                                  (0.3, "reaches-stop.wav", False)]:
                path = current / filename
                m.tool("synthesize_recipe", {
                    "outputPath": str(path), "recipe": {
                        "durationSec": 0.6, "seed": 86, "autoNormalize": False,
                        "sliderMotion": {"friction": {"kind": "RailSlide", "gain": 0},
                                         "keyframes": [{"timeSec": 0, "positionM": 0},
                                                       {"timeSec": 0.3, "positionM": end}]},
                    },
                })
                assert m.analyze(path)["safety"]["isSilent"] == expect_silence, filename
            print("PASS strict no-contact/plate hit and slider early stop/end contact over MCP")

            assert "synthesize_inverse" in schemas, schemas.keys()
            inverse_properties = schemas["synthesize_inverse"]["properties"]["inverseScene"]["properties"]
            for primitive in ("freeImpacts", "rolling", "rotaryRatchets",
                              "threadedRotations", "elasticReleases"):
                assert primitive in inverse_properties, primitive
            inverse_scene = {
                "durationSec": 0.8, "seed": 87,
                "parts": [
                    {"id": "ball", "material": "Steel", "shape": "Sphere",
                     "dimensionsM": [0.03, 0.03, 0.03], "positionM": [0.0, 0.5, 0.0],
                     "support": {"kind": "Free"}},
                    {"id": "plate", "material": "Steel", "shape": "Plate",
                     "dimensionsM": [0.3, 0.004, 0.25], "positionM": [0.0, 0.05, 0.0]},
                ],
                "room": {"enableFloor": False, "enableReverb": False},
                "freeImpacts": [{"movingPartId": "ball", "targetPartId": "plate",
                                 "dropHeightM": 0.0, "initialVelocityMs": [0.0, 0.0, 0.0],
                                 "angularSpeedRadSec": 0.0}],
            }
            stationary_inverse = m.tool("synthesize_inverse", {
                "outputPath": str(current / "inverse-stationary.wav"),
                "inverseScene": inverse_scene,
            })
            assert stationary_inverse["isSilent"] == True, stationary_inverse
            inverse_scene["freeImpacts"][0]["dropHeightM"] = 0.45
            inverse_scene["elasticReleases"] = [
                {"elasticPartId": "plate", "stopPartId": "ball",
                 "startTimeSec": 0.1, "deflectionM": 0.002, "stiffnessNPerM": 200.0},
            ]
            active_inverse = m.tool("synthesize_inverse", {
                "outputPath": str(current / "inverse-active.wav"),
                "inverseScene": inverse_scene,
            })
            assert active_inverse["isSilent"] == False, active_inverse
            assert active_inverse["clipped"] == False, active_inverse
            assert Path(active_inverse["outputPath"]).exists(), active_inverse
            assert m.analyze(active_inverse["outputPath"])["safety"]["isSilent"] == False
            print("PASS synthesize_inverse schema and Phase 2 primitives over MCP")
            for primitive in ("sheetDeformations", "fluidInteractions", "airflows", "combustion"):
                assert primitive in inverse_properties, primitive
            phase3_scene = {
                "durationSec": 0.8, "seed": 88,
                "parts": [
                    {"id": "sheet", "material": "SoftwoodCedar", "shape": "Plate",
                     "dimensionsM": [0.21, 0.001, 0.297], "positionM": [0.0, 0.82, 0.0],
                     "support": {"kind": "Free"}},
                    {"id": "cup", "material": "Glass", "shape": "Cylinder",
                     "dimensionsM": [0.08, 0.14, 0.08], "wallThicknessM": 0.003,
                     "openFaces": 1, "positionM": [0.25, 0.85, 0.0]},
                    {"id": "fuel", "material": "SoftwoodCedar", "shape": "Box",
                     "dimensionsM": [0.20, 0.10, 0.15], "positionM": [-0.25, 0.20, 0.0]},
                ],
                "room": {"enableFloor": False, "enableReverb": False},
                "sheetDeformations": [
                    {"sheetPartId": "sheet", "startTimeSec": 0.0, "durationSec": 0.6,
                     "thicknessM": 0.00011, "bendingModulusGpa": 3.5,
                     "bendAngleRad": 0.0, "bendingAngularSpeedRadSec": 0.0, "cycleCount": 1},
                ],
                "fluidInteractions": [
                    {"containerPartId": "cup", "startTimeSec": 0.0, "durationSec": 0.8,
                     "volumeFlowRateM3PerSec": 0.0, "jetDiameterM": 0.007,
                     "jetDropHeightM": 0.0, "dropHeightM": 0.0, "impactSpeedMs": 0.0,
                     "initialFillRatio": 0.08},
                ],
                "airflows": [
                    {"cavityPartId": "cup", "startTimeSec": 0.0, "durationSec": 0.8,
                     "apertureDiameterM": 0.018, "flowSpeedStartMs": 0.0,
                     "flowSpeedEndMs": 0.0, "turbulenceIntensity": 0.5, "gustIntensity": 0.6},
                ],
                "combustion": [
                    {"sourcePartId": "fuel", "startTimeSec": 0.0, "durationSec": 0.8,
                     "heatReleaseRateW": 0.0, "releaseEnergyJ": 0.0, "overpressurePa": 0.0,
                     "regularity": 0.05, "turbulenceIntensity": 0.55},
                ],
            }
            stationary_phase3 = m.tool("synthesize_inverse", {
                "outputPath": str(current / "inverse-phase3-stationary.wav"),
                "inverseScene": phase3_scene,
            })
            assert stationary_phase3["isSilent"] == True, stationary_phase3
            phase3_scene["sheetDeformations"][0].update(
                bendAngleRad=2.4, bendingAngularSpeedRadSec=4.2)
            phase3_scene["fluidInteractions"][0].update(
                volumeFlowRateM3PerSec=0.00014, jetDropHeightM=0.2)
            phase3_scene["airflows"][0].update(flowSpeedStartMs=10.0, flowSpeedEndMs=18.0)
            phase3_scene["combustion"][0]["heatReleaseRateW"] = 4500.0
            active_phase3 = m.tool("synthesize_inverse", {
                "outputPath": str(current / "inverse-phase3-active.wav"),
                "inverseScene": phase3_scene,
            })
            assert active_phase3["isSilent"] == False, active_phase3
            assert active_phase3["clipped"] == False, active_phase3
            for count in ("sheetDeformationCount", "fluidPourCount", "airflowCount", "combustionCount"):
                assert active_phase3[count] >= 1, active_phase3
            assert Path(active_phase3["outputPath"]).exists(), active_phase3
            assert m.analyze(active_phase3["outputPath"])["safety"]["isSilent"] == False
            print("PASS synthesize_inverse Phase 3 primitives over MCP")
        if args.baseline_dll:
            original = base / "original"
            original.mkdir()
            with Mcp(args.baseline_dll, original) as m:
                prior_hashes = generate_legacy(m)
            for case in prior_hashes:
                same = prior_hashes[case] == current_hashes[case]
                print(f"Legacy WAV comparison {case}: {'bit-exact' if same else 'changed'} "
                      f"{prior_hashes[case][:12]} → {current_hashes[case][:12]}")

if __name__ == "__main__":
    main()
