#!/usr/bin/env python3
"""
PhysSE_Core Automated Verification & Regression Benchmark Loop Harness.

Builds PhysSE.sln (Release), synthesizes a fixed cross-material + mechanism
benchmark suite via PhysSE.McpServer.dll, extracts objective metrics and
5-panel multi-resolution diagnostic PNGs via `analyze_audio`, compares against
a saved baseline, detects technical faults and cross-material regressions, and
stitches side-by-side comparison PNGs (when Pillow is installed).

Exit codes:
  0: Build passed, 0 technical faults, 0 cross-material regressions.
  2: Technical fault (silent/clipped/DC) or cross-material regression detected.
  1: Build failure, incompatible or missing baseline/report, or runtime error.
"""

from __future__ import annotations

import argparse
import datetime
import json
import math
import os
import re
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path
from typing import Any, Dict, List, Optional, Tuple

try:
    from PIL import Image, ImageDraw
    HAS_PIL = True
except ImportError:
    HAS_PIL = False


REPO_ROOT = Path(__file__).resolve().parent.parent
DEFAULT_SUITE = REPO_ROOT / "tools" / "benchmark_suite.json"
DEFAULT_OUT_ROOT = REPO_ROOT / "out" / "bench"
MCP_DLL = REPO_ROOT / "src" / "PhysSE.McpServer" / "bin" / "Release" / "net10.0" / "PhysSE.McpServer.dll"


def git_info(repo_root: Path) -> Dict[str, Any]:
    def run_git(args: List[str]) -> str:
        try:
            r = subprocess.run(
                ["git", "-C", str(repo_root)] + args,
                capture_output=True, text=True, check=False, timeout=10
            )
            return r.stdout.strip()
        except Exception:
            return ""
    commit = run_git(["rev-parse", "--short", "HEAD"])
    branch = run_git(["rev-parse", "--abbrev-ref", "HEAD"])
    dirty = bool(run_git(["status", "--porcelain"]))
    return {"branch": branch, "commit": commit, "dirty": dirty}


def find_dotnet() -> str:
    found = shutil.which("dotnet")
    if found:
        return found
    home_dotnet = Path.home() / ".dotnet" / ("dotnet.exe" if os.name == "nt" else "dotnet")
    if home_dotnet.exists():
        return str(home_dotnet)
    raise FileNotFoundError("dotnet SDK not found in PATH or ~/.dotnet")


def run_build(dotnet_bin: str, repo_root: Path) -> Tuple[bool, int, str]:
    sln = repo_root / "PhysSE.sln"
    proc = subprocess.run(
        [dotnet_bin, "build", str(sln), "-c", "Release", "--nologo"],
        capture_output=True, text=True, check=False
    )
    combined = (proc.stdout or "") + "\n" + (proc.stderr or "")
    warn_count = 0
    for line in combined.splitlines():
        if "Warning(s)" in line:
            parts = line.strip().split()
            if parts and parts[0].isdigit():
                warn_count = int(parts[0])
    return proc.returncode == 0, warn_count, combined.strip()


METRICS_SCHEMA_VERSION = 2
BAND_KEYS = (
    "subLt80Hz", "low80To250Hz", "lowMid250To800Hz", "mid800To2500Hz",
    "highMid2500To6000Hz", "high6000To12000Hz", "airGt12000Hz",
)
DECAY_KEYS = (
    "subLowLt300HzT20Ms", "mid300To2kHzT20Ms",
    "highMid2kTo6kHzT20Ms", "highGt6kHzT20Ms",
)


class BenchmarkError(ValueError):
    """Benchmark inputs cannot be compared or did not match the analyzer contract."""


class McpClient:
    def __init__(self, dotnet_bin: str, dll_path: Path, output_root: Path) -> None:
        if not dll_path.exists():
            raise FileNotFoundError(f"MCP server DLL not found: {dll_path}")
        configured_root = os.environ.get("PHYSSE_ALLOWED_OUTPUT_ROOT")
        if configured_root and not output_root.is_relative_to(Path(configured_root).resolve()):
            raise BenchmarkError("Benchmark output must be inside PHYSSE_ALLOWED_OUTPUT_ROOT.")
        self._id = 0
        self._proc = subprocess.Popen(
            [
                dotnet_bin, str(dll_path), "--stdio",
                "--output-dir", str(output_root), "--allowed-output-root", str(output_root),
            ],
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
            encoding="utf-8",
        )
        self.call_raw("initialize", {
            "protocolVersion": "2024-11-05",
            "capabilities": {},
            "clientInfo": {"name": "physse-bench-loop", "version": "1.0"}
        })

    def call_raw(self, method: str, params: Dict[str, Any]) -> Dict[str, Any]:
        self._id += 1
        req = {"jsonrpc": "2.0", "id": self._id, "method": method, "params": params}
        assert self._proc.stdin is not None and self._proc.stdout is not None
        self._proc.stdin.write(json.dumps(req, ensure_ascii=False) + "\n")
        self._proc.stdin.flush()
        line = self._proc.stdout.readline()
        if not line:
            stderr = self._proc.stderr.read() if self._proc.stderr else ""
            raise RuntimeError(f"MCP server terminated unexpectedly. stderr:\n{stderr}")
        resp = json.loads(line)
        if "error" in resp:
            raise RuntimeError(f"MCP JSON-RPC error: {resp['error']}")
        return resp["result"]

    def call_tool(self, name: str, arguments: Dict[str, Any]) -> Dict[str, Any]:
        res = self.call_raw("tools/call", {"name": name, "arguments": arguments})
        text_payload = res["content"][0]["text"]
        if res.get("isError"):
            raise RuntimeError(f"MCP tool '{name}' failed: {text_payload}")
        return json.loads(text_payload)

    def close(self) -> None:
        try:
            if self._proc.stdin:
                self._proc.stdin.close()
            self._proc.wait(timeout=10)
        except Exception:
            self._proc.kill()


def require_field(obj: Any, key: str, path: str, expected: str) -> Any:
    field = f"{path}.{key}"
    if not isinstance(obj, dict) or key not in obj:
        raise BenchmarkError(f"Missing {field} (expected {expected}).")
    value = obj[key]
    valid = {
        "object": lambda: isinstance(value, dict),
        "array": lambda: isinstance(value, list),
        "number": lambda: type(value) in (int, float) and math.isfinite(value),
        "boolean": lambda: type(value) is bool,
        "nonnegative integer": lambda: type(value) is int and value >= 0,
    }
    if not valid[expected]():
        raise BenchmarkError(f"Invalid {field} (expected {expected}).")
    return value


def extract_key_metrics(report: Dict[str, Any]) -> Dict[str, Any]:
    # The current analyze_audio response is the only supported analyzer contract.
    # In particular, missing values cannot tell us that the audio is quiet or unclipped.
    safety = require_field(report, "safety", "report", "object")
    spectrum = require_field(report, "spectrum", "report", "object")
    dynamics = require_field(report, "dynamics", "report", "object")
    time = require_field(report, "timeStructure", "report", "object")
    micro = require_field(report, "microTime", "report", "object")
    spatial = require_field(report, "spatial", "report", "object")
    ratios = require_field(spectrum, "bandEnergyRatios", "report.spectrum", "object")
    decay = require_field(dynamics, "bandDecayT20Ms", "report.dynamics", "object")

    bands = {
        k: require_field(ratios, k, "report.spectrum.bandEnergyRatios", "number")
        for k in BAND_KEYS
    }
    return {
        "durationSec": require_field(report, "durationSec", "report", "number"),
        **{
            k: require_field(dynamics, k, "report.dynamics", "number")
            for k in (
                "peakDb", "activeCrestFactorDb", "timeDomainKurtosis", "primaryAttackRiseTimeMs",
                "peakToTail35MsDb", "peakToTail150MsDb",
            )
        },
        **{
            k: require_field(safety, k, "report.safety", "boolean")
            for k in ("isSilent", "clipped", "dcOffsetSignificant")
        },
        "clippedSamples": require_field(safety, "clippedSamples", "report.safety", "nonnegative integer"),
        **{
            k: require_field(spectrum, k, "report.spectrum", "number")
            for k in ("centroidHz", "rolloff85Hz", "meanSpectralFlatness")
        },
        **{
            k: require_field(micro, k, "report.microTime", "number")
            for k in ("temporalPhaseCoherence", "spectralPhaseCoherence", "primaryAttackAsymmetry")
        },
        **{
            k: require_field(spatial, k, "report.spatial", "number")
            for k in ("stereoCorrelation", "stereoBalanceDb")
            if spatial.get(k) is not None  # Undefined for mono; the server omits nulls.
        },
        "lowBandLt250Pct": (bands["subLt80Hz"] + bands["low80To250Hz"]) * 100.0,
        "mid250To2500Pct": (bands["lowMid250To800Hz"] + bands["mid800To2500Hz"]) * 100.0,
        "highMid2500To6000Pct": bands["highMid2500To6000Hz"] * 100.0,
        "highBandGt6000Pct": (bands["high6000To12000Hz"] + bands["airGt12000Hz"]) * 100.0,
        "bandEnergyRatios": bands,
        "bandDecayT20Ms": {
            k: require_field(decay, k, "report.dynamics.bandDecayT20Ms", "number")
            for k in DECAY_KEYS
        },
        "onsetCount": len(require_field(time, "onsets", "report.timeStructure", "array")),
    }


def analyze_metrics(analysis: Dict[str, Any], label: str) -> Tuple[Dict[str, Any], Dict[str, Any]]:
    try:
        report = require_field(analysis, "report", "analyze_audio", "object")
        return extract_key_metrics(report), report
    except BenchmarkError as exc:
        raise BenchmarkError(f"{label}: incompatible analyze_audio report. {exc}") from exc


def check_technical_faults(metrics: Dict[str, Any]) -> List[str]:
    faults: List[str] = []
    if metrics["isSilent"]:
        faults.append("SILENT_AUDIO")
    if metrics["clipped"] or metrics["clippedSamples"] > 0:
        faults.append(f"CLIPPED({metrics['clippedSamples']})")
    if metrics["dcOffsetSignificant"]:
        faults.append("DC_OFFSET")
    if metrics["peakDb"] < -12.0:
        faults.append(f"LOW_PEAK({metrics['peakDb']:.1f}dB)")
    return faults


def check_target_ranges(
    metrics: Dict[str, Any],
    ranges: Dict[str, List[float]],
    base_metrics: Optional[Dict[str, Any]] = None
) -> Dict[str, Any]:
    details: Dict[str, Any] = {}
    in_range_count = 0
    improved_count = 0
    worsened_count = 0

    for key, bounds in ranges.items():
        lo, hi = float(bounds[0]), float(bounds[1])
        val = require_field(metrics, key, "target metrics", "number")
        in_rng = (lo <= val <= hi)
        if in_rng:
            in_range_count += 1

        def dist(v: float) -> float:
            if v < lo:
                return lo - v
            if v > hi:
                return v - hi
            return 0.0

        cur_dist = dist(val)
        status = "IN_RANGE" if in_rng else "OUT_OF_RANGE"
        delta_vs_base = None
        if base_metrics is not None and key in base_metrics:
            bval = float(base_metrics[key])
            bdist = dist(bval)
            delta_vs_base = val - bval
            if cur_dist < bdist - 1e-6:
                improved_count += 1
                status += " (IMPROVED)"
            elif cur_dist > bdist + 1e-6:
                worsened_count += 1
                status += " (WORSE)"

        details[key] = {
            "value": round(val, 4),
            "range": [lo, hi],
            "inRange": in_rng,
            "deltaVsBase": round(delta_vs_base, 4) if delta_vs_base is not None else None,
            "status": status,
        }

    return {
        "inRangeCount": in_range_count,
        "totalChecks": len(ranges),
        "improvedCount": improved_count,
        "worsenedCount": worsened_count,
        "checks": details,
    }


def check_regression(
    base: Dict[str, Any],
    cand: Dict[str, Any],
    tol: Dict[str, float]
) -> List[str]:
    reasons: List[str] = []
    if base["centroidHz"] > 10.0:
        ratio = cand["centroidHz"] / base["centroidHz"]
        if ratio < tol["centroidRatioMin"] or ratio > tol["centroidRatioMax"]:
            reasons.append(
                f"centroidHz ratio {ratio:.2f}x ({base['centroidHz']:.0f}->{cand['centroidHz']:.0f}Hz, "
                f"limit [{tol['centroidRatioMin']}..{tol['centroidRatioMax']}])"
            )

    flat_delta = abs(cand["meanSpectralFlatness"] - base["meanSpectralFlatness"])
    if flat_delta > tol["maxFlatnessDelta"]:
        reasons.append(f"flatness drifted {cand['meanSpectralFlatness'] - base['meanSpectralFlatness']:+.3f}")

    ph_delta = abs(cand["spectralPhaseCoherence"] - base["spectralPhaseCoherence"])
    if ph_delta > tol["maxPhaseCoherenceDelta"]:
        reasons.append(f"spectralPhaseCoh drifted {cand['spectralPhaseCoherence'] - base['spectralPhaseCoherence']:+.3f}")

    b_base = base["bandEnergyRatios"]
    b_cand = cand["bandEnergyRatios"]
    for band_k in BAND_KEYS:
        bv, cv = b_base[band_k], b_cand[band_k]
        if abs(cv - bv) > tol["maxSingleBandRatioDelta"]:
            reasons.append(f"band {band_k} shifted {(cv - bv) * 100:+.1f}% (limit ±{tol['maxSingleBandRatioDelta']*100:.0f}%)")

    return reasons


def stitch_side_by_side(
    left_png: Path,
    right_png: Path,
    out_png: Path,
    left_label: str,
    right_label: str,
    status_tag: str
) -> Optional[Path]:
    if not HAS_PIL or not left_png.exists() or not right_png.exists():
        return None
    im_l = Image.open(left_png)
    im_r = Image.open(right_png)
    banner_h = 34
    gap = 12
    h = max(im_l.height, im_r.height)
    canvas = Image.new("RGB", (im_l.width + gap + im_r.width, banner_h + h), (14, 17, 23))
    draw = ImageDraw.Draw(canvas)

    draw.rectangle([0, 0, im_l.width, banner_h], fill=(28, 44, 62))
    if "FAIL" in status_tag or "REGRESSION" in status_tag:
        r_fill = (110, 30, 36)
        r_txt = (255, 215, 215)
    elif "IMPROVED" in status_tag:
        r_fill = (24, 72, 46)
        r_txt = (205, 255, 220)
    else:
        r_fill = (48, 38, 62)
        r_txt = (230, 220, 255)

    draw.rectangle([im_l.width + gap, 0, canvas.width, banner_h], fill=r_fill)
    draw.text((14, 10), left_label, fill=(200, 230, 255))
    draw.text((im_l.width + gap + 14, 10), f"{right_label}  [{status_tag}]", fill=r_txt)
    canvas.paste(im_l, (0, banner_h))
    canvas.paste(im_r, (im_l.width + gap, banner_h))
    out_png.parent.mkdir(parents=True, exist_ok=True)
    canvas.save(out_png)
    return out_png


def run_suite(
    client: McpClient,
    cases: List[Dict[str, Any]],
    run_dir: Path,
    image_width: int,
    image_height: int
) -> Dict[str, Any]:
    wav_dir = run_dir / "wav"
    png_dir = run_dir / "png"
    wav_dir.mkdir(parents=True, exist_ok=True)
    png_dir.mkdir(parents=True, exist_ok=True)

    case_results: Dict[str, Any] = {}
    for case in cases:
        cid = case["id"]
        wav_path = wav_dir / f"{cid}.wav"
        png_path = png_dir / f"{cid}_diag.png"

        client.call_tool("synthesize_recipe", {
            "recipe": case["recipe"],
            "outputPath": str(wav_path),
            "bitDepth": 16,
        })
        analysis = client.call_tool("analyze_audio", {
            "inputPath": str(wav_path),
            "spectrogramPath": str(png_path),
            "imageWidth": image_width,
            "imageHeight": image_height,
        })
        metrics, report = analyze_metrics(analysis, cid)
        faults = check_technical_faults(metrics)
        if not wav_path.is_file() or not png_path.is_file():
            raise BenchmarkError(f"{cid}: analyzer/synthesizer did not write the expected WAV and PNG.")
        case_results[cid] = {
            "id": cid,
            "role": case.get("role", "regression"),
            "description": case.get("description", ""),
            "wavPath": str(wav_path),
            "pngPath": str(png_path),
            "faults": faults,
            "metrics": metrics,
            "rawReport": report,
        }
    return case_results


def build_markdown_report(
    run_name: str,
    baseline_name: Optional[str],
    git_meta: Dict[str, Any],
    build_warns: int,
    comp: Dict[str, Any]
) -> str:
    lines: List[str] = []
    verdict = comp["verdict"]
    lines.append(f"# PhysSE Benchmark Report: `{run_name}` — **{verdict}**")
    lines.append("")
    lines.append(
        f"- **Git**: `{git_meta.get('branch')}` @ `{git_meta.get('commit')}` "
        f"({'dirty' if git_meta.get('dirty') else 'clean'}) | **Build Warnings**: `{build_warns}`"
    )
    if baseline_name:
        lines.append(f"- **Baseline**: `{baseline_name}` | **Technical Faults**: `{comp['totalFaults']}` | **Cross-Material Regressions**: `{comp['totalRegressions']}`")
    else:
        lines.append(f"- **Mode**: Baseline Save | **Technical Faults**: `{comp['totalFaults']}`")
    lines.append("")
    lines.append("| Case | Role | Status | Centroid Hz | <250Hz % | 2.5-6k % | >6k % | Rise ms | Ph-S | P2T150 dB | Active crest dB |")
    lines.append("| :--- | :--- | :--- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |")

    for cid, entry in comp["cases"].items():
        m = entry["metrics"]
        bm = entry.get("baselineMetrics")
        def fmt(val: float, bval: Optional[float], spec: str, suffix: str = "") -> str:
            s = f"{val:{spec}}{suffix}"
            if bval is not None:
                d = val - bval
                s += f" ({d:+{spec}})"
            return s

        lines.append(
            f"| `{cid}` | {entry['role']} | **{entry['status']}** | "
            f"{fmt(m['centroidHz'], bm['centroidHz'] if bm else None, '.0f')} | "
            f"{fmt(m['lowBandLt250Pct'], bm['lowBandLt250Pct'] if bm else None, '.1f')} | "
            f"{fmt(m['highMid2500To6000Pct'], bm['highMid2500To6000Pct'] if bm else None, '.1f')} | "
            f"{fmt(m['highBandGt6000Pct'], bm['highBandGt6000Pct'] if bm else None, '.1f')} | "
            f"{fmt(m['primaryAttackRiseTimeMs'], bm['primaryAttackRiseTimeMs'] if bm else None, '.2f')} | "
            f"{fmt(m['spectralPhaseCoherence'], bm['spectralPhaseCoherence'] if bm else None, '.2f')} | "
            f"{fmt(m['peakToTail150MsDb'], bm['peakToTail150MsDb'] if bm else None, '.1f')} | "
            f"{fmt(m['activeCrestFactorDb'], bm['activeCrestFactorDb'] if bm else None, '.1f')} |"
        )

    lines.append("")
    for cid, entry in comp["cases"].items():
        notes: List[str] = []
        if entry["faults"]:
            notes.append("Faults: " + ", ".join(entry["faults"]))
        if entry.get("regressionReasons"):
            notes.append("Regressions: " + "; ".join(entry["regressionReasons"]))
        tc = entry.get("targetChecks")
        if tc and tc["totalChecks"] > 0:
            chk_strs = [f"{k}={v['value']} {v['status']} (target {v['range']})" for k, v in tc["checks"].items()]
            notes.append(f"Target ({tc['inRangeCount']}/{tc['totalChecks']} in-range): " + ", ".join(chk_strs))
        if entry.get("comparePngPath"):
            notes.append(f"Compare PNG: `{entry['comparePngPath']}`")
        if notes:
            lines.append(f"### `{cid}` ({entry['status']})")
            for n in notes:
                lines.append(f"- {n}")
            lines.append("")

    return "\n".join(lines).strip() + "\n"


def path_label(value: str) -> str:
    if not re.fullmatch(r"[A-Za-z0-9_-][A-Za-z0-9_.-]*", value) or value.endswith("."):
        raise BenchmarkError(f"Invalid run, baseline, or case name: {value!r}")
    return value


def read_baseline(base_dir: Path, cases: List[Dict[str, Any]]) -> Dict[str, Any]:
    path = base_dir / "summary.json"
    if not path.is_file():
        raise BenchmarkError(f"Baseline not found: {path}. Save a complete baseline first.")
    data = json.loads(path.read_text(encoding="utf-8"))
    if not isinstance(data, dict) or data.get("metricsSchemaVersion") != METRICS_SCHEMA_VERSION:
        raise BenchmarkError(
            f"Baseline {base_dir.name!r} uses an incompatible metrics format. "
            "Save a fresh baseline under a new name; do not compare the legacy placeholder values."
        )
    entries = require_field(data, "cases", "baseline", "object")
    missing = [
        c["id"] for c in cases if c.get("role", "regression") == "regression" and c["id"] not in entries
    ]
    if missing:
        raise BenchmarkError(
            f"Baseline {base_dir.name!r} has no results for regression cases: {', '.join(missing)}. "
            "Comparison not performed."
        )
    result: Dict[str, Any] = {}
    for case in cases:
        cid = case["id"]
        if cid not in entries:
            continue
        entry = require_field(entries, cid, "baseline.cases", "object")
        if entry.get("role") != case.get("role", "regression"):
            raise BenchmarkError(f"Baseline {base_dir.name!r}: case {cid!r} has a different role.")
        metrics, _ = analyze_metrics({"report": entry.get("rawReport")}, f"baseline case {cid!r}")
        if check_technical_faults(metrics) or entry.get("faults") != []:
            raise BenchmarkError(f"Baseline {base_dir.name!r}: case {cid!r} contains a technical fault.")
        result[cid] = {
            "metrics": metrics,
            "pngPath": base_dir / "png" / f"{cid}_diag.png",
        }
    return result


def collect_results(
    dotnet_bin: str,
    cases: List[Dict[str, Any]],
    args: argparse.Namespace,
    run_dir: Path,
    real_refs: Dict[str, Path],
) -> Tuple[Dict[str, Any], Dict[str, Any]]:
    client = McpClient(dotnet_bin, MCP_DLL, run_dir)
    try:
        case_results = run_suite(client, cases, run_dir, args.image_width, args.image_height)
        real_ref_results: Dict[str, Any] = {}
        if real_refs:
            ref_png_dir = run_dir / "real_ref_png"
            ref_png_dir.mkdir()
            for cid, wav_path in real_refs.items():
                png_path = ref_png_dir / f"{cid}_real_diag.png"
                analysis = client.call_tool("analyze_audio", {
                    "inputPath": str(wav_path),
                    "spectrogramPath": str(png_path),
                    "imageWidth": args.image_width,
                    "imageHeight": args.image_height,
                })
                metrics, _ = analyze_metrics(analysis, f"{cid} real reference")
                real_ref_results[cid] = {"metrics": metrics, "pngPath": png_path}
        return case_results, real_ref_results
    finally:
        client.close()


def write_summary(
    run_dir: Path, run_name: str, git_meta: Dict[str, Any], build_warns: int,
    case_results: Dict[str, Any], real_ref_results: Dict[str, Any],
) -> None:
    # Store artifact paths relative to summary.json so staging can be renamed and
    # the committed baseline can also be moved without leaving stale paths.
    def relative_paths(entry: Dict[str, Any]) -> Dict[str, Any]:
        return {
            k: Path(v).relative_to(run_dir).as_posix() if k in ("wavPath", "pngPath") else v
            for k, v in entry.items()
        }

    payload = {
        "metricsSchemaVersion": METRICS_SCHEMA_VERSION,
        "runName": run_name,
        "timestamp": datetime.datetime.now().isoformat(),
        "git": git_meta,
        "buildWarnings": build_warns,
        "cases": {k: relative_paths(v) for k, v in case_results.items()},
        "realReferences": {k: relative_paths(v) for k, v in real_ref_results.items()},
    }
    (run_dir / "summary.json").write_text(json.dumps(payload, indent=2, ensure_ascii=False, allow_nan=False), encoding="utf-8")


def save_baseline(
    base_dir: Path, dotnet_bin: str, cases: List[Dict[str, Any]],
    args: argparse.Namespace, real_refs: Dict[str, Path], build_warns: int,
) -> int:
    base_dir.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix=".baseline-stage-", dir=base_dir.parent) as temp_dir:
        stage = Path(temp_dir) / "run"
        stage.mkdir()
        results, real = collect_results(dotnet_bin, cases, args, stage, real_refs)
        git_meta = git_info(REPO_ROOT)
        total_faults = sum(len(v["faults"]) for v in results.values())
        baseline_report = {
            "verdict": "PASS" if total_faults == 0 else "FAIL",
            "totalFaults": total_faults,
            "totalRegressions": 0,
            "cases": {
                c["id"]: {
                    **results[c["id"]],
                    "status": "FAIL" if results[c["id"]]["faults"] else "BASELINE",
                    "targetChecks": check_target_ranges(results[c["id"]]["metrics"], c.get("targetRanges", {}))
                    if results[c["id"]]["role"] == "target" else None,
                }
                for c in cases
            },
        }
        md = build_markdown_report(base_dir.name, None, git_meta, build_warns, baseline_report)
        print(md)
        if total_faults:
            print("Baseline not saved: technical faults detected.", file=sys.stderr)
            return 2
        write_summary(stage, base_dir.name, git_meta, build_warns, results, real)
        (stage / "report.md").write_text(md, encoding="utf-8")

        # Never delete or write into an existing baseline. If concurrent writers
        # choose the same name, renaming onto the other's nonempty directory fails.
        if base_dir.exists() or base_dir.is_symlink():
            raise BenchmarkError(f"Baseline {base_dir.name!r} already exists; choose a new name.")
        stage.rename(base_dir)
    print(f"[saved baseline] {base_dir}")
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description="PhysSE_Core Automated Benchmark & Regression Loop Harness")
    parser.add_argument("--suite", type=Path, default=DEFAULT_SUITE, help="Path to benchmark_suite.json")
    parser.add_argument("--out-root", type=Path, default=DEFAULT_OUT_ROOT, help="Output root directory (default: out/bench)")
    modes = parser.add_mutually_exclusive_group(required=True)
    modes.add_argument("--save-baseline", help="Save a baseline under a new name (never overwrites)")
    modes.add_argument("--compare", help="Compare against a named baseline")
    parser.add_argument("--run-name", help="Custom run directory name")
    parser.add_argument("--only", help="Comma-separated subset of case IDs to run")
    parser.add_argument("--real-ref", action="append", default=[], help="Optional real WAV comparison: case_id=path/to/real.wav")
    parser.add_argument("--skip-build", action="store_true", help="Skip dotnet build step")
    parser.add_argument("--image-width", type=int, default=1200)
    parser.add_argument("--image-height", type=int, default=960)
    args = parser.parse_args()

    try:
        return execute(args)
    except (OSError, ValueError, RuntimeError, KeyError, TypeError) as exc:
        print(f"Benchmark error: {exc}", file=sys.stderr)
        return 1


def execute(args: argparse.Namespace) -> int:
    out_root = args.out_root.resolve()
    suite = json.loads(args.suite.read_text(encoding="utf-8"))
    cases = require_field(suite, "cases", "suite", "array")
    ids = [path_label(c["id"]) for c in cases]
    if not ids or len(ids) != len(set(ids)):
        raise BenchmarkError("The suite must contain cases with unique IDs.")
    if any(c.get("role", "regression") not in ("regression", "target") for c in cases):
        raise BenchmarkError("Each case role must be regression or target.")
    if args.only is not None:
        allowed = {x.strip() for x in args.only.split(",") if x.strip()}
        unknown = allowed.difference(ids)
        if not allowed or unknown:
            raise BenchmarkError(f"No valid --only selection; unknown case IDs: {', '.join(sorted(unknown))}")
        cases = [c for c in cases if c["id"] in allowed]

    real_refs: Dict[str, Path] = {}
    selected_ids = {c["id"] for c in cases}
    for item in args.real_ref:
        cid, sep, raw_path = item.partition("=")
        cid = cid.strip()
        if not sep or cid not in selected_ids or cid in real_refs or not raw_path.strip():
            raise BenchmarkError(f"Invalid --real-ref (use one case_id=wav_path per selected case): {item}")
        wav_path = Path(raw_path.strip()).resolve()
        if not wav_path.is_file():
            raise BenchmarkError(f"Real reference WAV not found for {cid}: {wav_path}")
        real_refs[cid] = wav_path

    if args.save_baseline is not None:
        base_dir = out_root / "baselines" / path_label(args.save_baseline)
        if base_dir.exists() or base_dir.is_symlink():
            raise BenchmarkError(f"Baseline {base_dir.name!r} already exists; choose a new name.")
    else:
        base_dir = out_root / "baselines" / path_label(args.compare)
        base_cases = read_baseline(base_dir, cases)

    dotnet_bin = find_dotnet()
    build_warns = 0
    if not args.skip_build:
        ok, build_warns, build_log = run_build(dotnet_bin, REPO_ROOT)
        if not ok:
            print("BUILD FAILED:\n" + build_log, file=sys.stderr)
            return 1
        print(f"[build] Release build succeeded (warnings={build_warns}).")

    if args.save_baseline is not None:
        return save_baseline(base_dir, dotnet_bin, cases, args, real_refs, build_warns)

    ts = datetime.datetime.now().strftime("%Y%m%d_%H%M%S_%f")
    run_name = path_label(args.run_name if args.run_name is not None else f"run_{ts}")
    run_dir = out_root / "runs" / run_name
    run_dir.mkdir(parents=True, exist_ok=False)
    case_results, real_ref_results = collect_results(dotnet_bin, cases, args, run_dir, real_refs)
    git_meta = git_info(REPO_ROOT)
    write_summary(run_dir, run_name, git_meta, build_warns, case_results, real_ref_results)

    tolerances = suite["regressionTolerances"]
    compare_cases: Dict[str, Any] = {}
    total_faults = 0
    total_regressions = 0

    for case in cases:
        cid = case["id"]
        cur = case_results[cid]
        base_entry = base_cases.get(cid)
        base_metrics = base_entry["metrics"] if base_entry else None
        faults = cur["faults"]
        total_faults += len(faults)

        reg_reasons: List[str] = []
        target_checks = None
        if cur["role"] == "regression":
            assert base_metrics is not None  # Required by read_baseline before rendering.
            reg_reasons = check_regression(base_metrics, cur["metrics"], tolerances)
            if reg_reasons:
                total_regressions += 1
        elif cur["role"] == "target" and case.get("targetRanges"):
            target_checks = check_target_ranges(cur["metrics"], case["targetRanges"], base_metrics)

        if faults:
            status = "FAIL_FAULT"
        elif reg_reasons:
            status = "REGRESSION"
        elif target_checks and target_checks["improvedCount"] > target_checks["worsenedCount"]:
            status = "IMPROVED"
        elif target_checks and target_checks["worsenedCount"] > target_checks["improvedCount"]:
            status = "TARGET_WORSE"
        else:
            status = "PASS"

        compare_png: Optional[Path] = None
        if base_entry:
            base_png = Path(base_entry["pngPath"])
            cur_png = Path(cur["pngPath"])
            compare_png = stitch_side_by_side(
                base_png, cur_png,
                run_dir / "compare" / f"{cid}_vs_{args.compare}.png",
                f"BASELINE ({args.compare}): {cid}",
                f"CANDIDATE ({run_name}): {cid}",
                status
            )

        real_compare_png: Optional[Path] = None
        if cid in real_ref_results:
            real_compare_png = stitch_side_by_side(
                Path(real_ref_results[cid]["pngPath"]),
                Path(cur["pngPath"]),
                run_dir / "compare" / f"{cid}_vs_real.png",
                f"REAL REF: {cid}",
                f"CANDIDATE ({run_name}): {cid}",
                status
            )

        compare_cases[cid] = {
            "role": cur["role"],
            "status": status,
            "faults": faults,
            "regressionReasons": reg_reasons,
            "targetChecks": target_checks,
            "metrics": cur["metrics"],
            "baselineMetrics": base_metrics,
            "wavPath": cur["wavPath"],
            "pngPath": cur["pngPath"],
            "comparePngPath": str(compare_png) if compare_png else None,
            "realComparePngPath": str(real_compare_png) if real_compare_png else None,
        }

    verdict = "PASS" if (total_faults == 0 and total_regressions == 0) else "FAIL"
    comp_payload = {
        "verdict": verdict,
        "runName": run_name,
        "baseline": args.compare,
        "git": git_meta,
        "buildWarnings": build_warns,
        "totalFaults": total_faults,
        "totalRegressions": total_regressions,
        "cases": compare_cases,
    }
    (run_dir / "comparison.json").write_text(json.dumps(comp_payload, indent=2, ensure_ascii=False), encoding="utf-8")
    md = build_markdown_report(run_name, args.compare, git_meta, build_warns, comp_payload)
    (run_dir / "report.md").write_text(md, encoding="utf-8")
    print(md)
    print(f"[comparison saved] {run_dir / 'comparison.json'}")
    return 0 if verdict == "PASS" else 2


if __name__ == "__main__":
    sys.exit(main())
