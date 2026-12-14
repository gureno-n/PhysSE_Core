"""Verify the native glass/debris path through MCP without listening to reference WAVs."""
import argparse
import copy
import hashlib
import json
from pathlib import Path
import tempfile

from mcp_smoke import Mcp

FIXTURE = Path(__file__).resolve().parent / "fixtures" / "glass_native.json"


def run_case(dll, output):
    output.mkdir()
    fixture = json.loads(FIXTURE.read_text(encoding="utf-8"))
    hashes = {}
    with Mcp(dll, output) as mcp:
        for enabled in (True, False):
            args = copy.deepcopy(fixture["arguments"])
            args["scene"]["simulation"]["enableDebrisOrSplash"] = enabled
            suffix = "On" if enabled else "Off"
            wav = output / f"Glass_Debris_{suffix}.wav"
            args["outputPath"] = str(wav)
            details = mcp.tool(fixture["name"], args)["files"][0]
            summary = details["paramsSummary"]

            assert summary["phenomenon"] == "contact_fluid", details
            assert summary["bodyAMaterial"] == "Glass", details
            assert summary["willCollideNaturally"] and details["impactCount"] > 0, details
            safety = mcp.analyze(wav)["safety"]
            assert not safety["isSilent"] and not safety["clipped"], safety
            hashes[suffix] = hashlib.sha256(wav.read_bytes()).hexdigest()

    assert hashes["On"] != hashes["Off"], "native glass scene must respond to its debris toggle"
    return hashes


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("dll", type=lambda value: str(Path(value).resolve()))
    parser.add_argument("--baseline-dll", type=lambda value: str(Path(value).resolve()),
                        help="optional same-platform zero-change check against a specified older DLL")
    args = parser.parse_args()
    with tempfile.TemporaryDirectory() as temp:
        base = Path(temp)
        hashes = run_case(args.dll, base / "current")
        if args.baseline_dll:
            baseline = run_case(args.baseline_dll, base / "baseline")
            assert baseline == hashes, f"native glass output changed: baseline={baseline} current={hashes}"
        print("PASS native glass MCP fixture:", hashes)


if __name__ == "__main__":
    main()
