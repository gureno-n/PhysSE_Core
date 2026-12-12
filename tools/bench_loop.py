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
  1: Build failure, missing baseline, or runtime error.
"""

from __future__ import annotations

import argparse
import datetime
import json
import os
import shutil
import subprocess
import sys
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


class McpClient:
    def __init__(self, dotnet_bin: str, dll_path: Path, workspace_root: Path) -> None:
        if not dll_path.exists():
            raise FileNotFoundError(f"MCP server DLL not found: {dll_path}")
        self._id = 0
        self._proc = subprocess.Popen(
            [dotnet_bin, str(dll_path), "--workspace-root", str(workspace_root)],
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


def extract_key_metrics(report: Dict[str, Any]) -> Dict[str, Any]:
    ptp = report.get("phaseTransientProfile", {})
    bd = report.get("bandDecay", {})
    br = report.get("bandEnergyRatios", {})
    onsets = report.get("discreteOnsets", [])
    low_lt250 = (br.get("subLt80Hz", 0.0) + br.get("low80To250Hz", 0.0)) * 100.0
    mid_250_2500 = (br.get("lowMid250To800Hz", 0.0) + br.get("mid800To2500Hz", 0.0)) * 100.0
    hm_2500_6000 = br.get("highMid2500To6000Hz", 0.0) * 100.0
    high_gt6000 = (br.get("high6000To12000Hz", 0.0) + br.get("airGt12000Hz", 0.0)) * 100.0

    return {
        "durationSec": report.get("durationSec", 0.0),
        "peakDb": report.get("peakDb", -120.0),
        "rmsDb": report.get("rmsDb", -120.0),
        "activeCrestFactorDb": ptp.get("activeCrestFactorDb", 0.0),
        "timeDomainKurtosis": ptp.get("timeDomainKurtosis", 0.0),
        "isSilent": report.get("isSilent", False),
        "clipped": report.get("clipped", False),
        "clippedSamples": report.get("clippedSamples", 0),
        "dcOffset": report.get("dcOffset", 0.0),
        "centroidHz": report.get("centroidHz", 0.0),
        "rolloff85Hz": report.get("rolloff85Hz", 0.0),
        "meanSpectralFlatness": report.get("meanSpectralFlatness", 0.0),
        "maxSpectralCrest": report.get("maxSpectralCrest", 0.0),
        "temporalPhaseCoherence": ptp.get("temporalPhaseCoherence", 0.0),
        "spectralPhaseCoherence": ptp.get("spectralPhaseCoherence", 0.0),
        "primaryAttackRiseTimeMs": ptp.get("primaryAttackRiseTimeMs", 0.0),
        "primaryAttackAsymmetry": ptp.get("primaryAttackAsymmetry", 0.0),
        "peakToTail35MsDb": ptp.get("peakToTail35MsDb", -1.0),
        "peakToTail150MsDb": ptp.get("peakToTail150MsDb", -1.0),
        "lowBandLt250Pct": low_lt250,
        "mid250To2500Pct": mid_250_2500,
        "highMid2500To6000Pct": hm_2500_6000,
        "highBandGt6000Pct": high_gt6000,
        "bandEnergyRatios": br,
        "bandDecay": bd,
        "onsetCount": len(onsets),
    }


def check_technical_faults(metrics: Dict[str, Any]) -> List[str]:
    faults: List[str] = []
    if metrics["isSilent"]:
        faults.append("SILENT_AUDIO")
    if metrics["clipped"] or metrics["clippedSamples"] > 0:
        faults.append(f"CLIPPED({metrics['clippedSamples']})")
    if abs(metrics["dcOffset"]) > 0.01:
        faults.append(f"DC_OFFSET({metrics['dcOffset']:.4f})")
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
        val = float(metrics.get(key, 0.0))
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
    rms_delta = abs(cand["rmsDb"] - base["rmsDb"])
    if rms_delta > tol["maxRmsDbDelta"]:
        reasons.append(f"rmsDb drifted {cand['rmsDb'] - base['rmsDb']:+.1f}dB (limit ±{tol['maxRmsDbDelta']}dB)")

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

    b_base = base.get("bandEnergyRatios", {})
    b_cand = cand.get("bandEnergyRatios", {})
    for band_k, bv in b_base.items():
        cv = b_cand.get(band_k, 0.0)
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
            "overwrite": True,
            "bitDepth": 16,
        })
        analysis = client.call_tool("analyze_audio", {
            "inputPath": str(wav_path),
            "spectrogramPath": str(png_path),
            "overwrite": True,
            "imageWidth": image_width,
            "imageHeight": image_height,
        })
        report = analysis["report"]
        metrics = extract_key_metrics(report)
        faults = check_technical_faults(metrics)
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
    lines.append("| Case | Role | Status | Centroid Hz | <250Hz % | 2.5-6k % | >6k % | Rise ms | Ph-S | P2T150 dB | MaxCrest |")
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
            f"{fmt(m['maxSpectralCrest'], bm['maxSpectralCrest'] if bm else None, '.0f')} |"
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


def main() -> int:
    parser = argparse.ArgumentParser(description="PhysSE_Core Automated Benchmark & Regression Loop Harness")
    parser.add_argument("--suite", type=Path, default=DEFAULT_SUITE, help="Path to benchmark_suite.json")
    parser.add_argument("--out-root", type=Path, default=DEFAULT_OUT_ROOT, help="Output root directory (default: out/bench)")
    parser.add_argument("--save-baseline", type=str, default=None, help="Save current run as named baseline")
    parser.add_argument("--compare", type=str, default=None, help="Compare current run against named baseline")
    parser.add_argument("--run-name", type=str, default=None, help="Custom run directory name")
    parser.add_argument("--only", type=str, default=None, help="Comma-separated subset of case IDs to run")
    parser.add_argument("--real-ref", action="append", default=[], help="Optional real WAV comparison: case_id=path/to/real.wav")
    parser.add_argument("--skip-build", action="store_true", help="Skip dotnet build step")
    parser.add_argument("--image-width", type=int, default=1200)
    parser.add_argument("--image-height", type=int, default=960)
    args = parser.parse_args()

    if not args.save_baseline and not args.compare:
        parser.error("Specify either --save-baseline <name> or --compare <baseline_name>.")

    suite = json.loads(args.suite.read_text(encoding="utf-8"))
    cases = suite["cases"]
    if args.only:
        allowed = {x.strip() for x in args.only.split(",") if x.strip()}
        cases = [c for c in cases if c["id"] in allowed]
        if not cases:
            print(f"No matching cases for --only={args.only}", file=sys.stderr)
            return 1

    dotnet_bin = find_dotnet()
    build_warns = 0
    if not args.skip_build:
        ok, build_warns, build_log = run_build(dotnet_bin, REPO_ROOT)
        if not ok:
            print("BUILD FAILED:\n" + build_log, file=sys.stderr)
            return 1
        print(f"[build] Release build succeeded (warnings={build_warns}).")

    ts = datetime.datetime.now().strftime("%Y%m%d_%H%M%S")
    if args.save_baseline:
        run_name = args.save_baseline
        run_dir = args.out_root / "baselines" / args.save_baseline
        if run_dir.exists():
            shutil.rmtree(run_dir)
    else:
        run_name = args.run_name or f"run_{ts}"
        run_dir = args.out_root / "runs" / run_name
    run_dir.mkdir(parents=True, exist_ok=True)

    # Parse optional real-ref mappings
    real_refs: Dict[str, Path] = {}
    for item in args.real_ref:
        if "=" not in item:
            print(f"Invalid --real-ref format (expected case_id=wav_path): {item}", file=sys.stderr)
            return 1
        cid, p = item.split("=", 1)
        real_refs[cid.strip()] = Path(p.strip()).resolve()

    # Determine common workspace root so real_refs outside repo are also accessible if needed
    ws_root = REPO_ROOT
    if real_refs:
        all_paths = [str(REPO_ROOT)] + [str(p.parent) for p in real_refs.values()]
        try:
            ws_root = Path(os.path.commonpath(all_paths))
        except ValueError:
            ws_root = REPO_ROOT

    client = McpClient(dotnet_bin, MCP_DLL, ws_root)
    try:
        case_results = run_suite(client, cases, run_dir, args.image_width, args.image_height)

        # Analyze optional real references
        real_ref_results: Dict[str, Any] = {}
        if real_refs:
            ref_png_dir = run_dir / "real_ref_png"
            ref_png_dir.mkdir(parents=True, exist_ok=True)
            for cid, rwav in real_refs.items():
                if not rwav.exists():
                    print(f"[warn] real-ref WAV not found for {cid}: {rwav}", file=sys.stderr)
                    continue
                rpng = ref_png_dir / f"{cid}_real_diag.png"
                analysis = client.call_tool("analyze_audio", {
                    "inputPath": str(rwav),
                    "spectrogramPath": str(rpng),
                    "overwrite": True,
                    "imageWidth": args.image_width,
                    "imageHeight": args.image_height,
                })
                real_ref_results[cid] = {
                    "wavPath": str(rwav),
                    "pngPath": str(rpng),
                    "metrics": extract_key_metrics(analysis["report"]),
                }
    finally:
        client.close()

    git_meta = git_info(REPO_ROOT)
    summary_payload = {
        "runName": run_name,
        "timestamp": datetime.datetime.now().isoformat(),
        "git": git_meta,
        "buildWarnings": build_warns,
        "cases": {k: {kk: vv for kk, vv in v.items() if kk != "rawReport"} for k, v in case_results.items()},
    }
    (run_dir / "summary.json").write_text(json.dumps(summary_payload, indent=2, ensure_ascii=False), encoding="utf-8")

    # Baseline-save mode
    if args.save_baseline:
        total_faults = sum(len(v["faults"]) for v in case_results.values())
        comp_stub = {
            "verdict": "PASS" if total_faults == 0 else "FAIL",
            "totalFaults": total_faults,
            "totalRegressions": 0,
            "cases": {
                cid: {
                    "role": v["role"],
                    "status": "FAIL" if v["faults"] else "BASELINE",
                    "faults": v["faults"],
                    "metrics": v["metrics"],
                    "targetChecks": check_target_ranges(v["metrics"], next(c for c in cases if c["id"] == cid).get("targetRanges", {}))
                    if v["role"] == "target" else None,
                }
                for cid, v in case_results.items()
            },
        }
        md = build_markdown_report(run_name, None, git_meta, build_warns, comp_stub)
        (run_dir / "report.md").write_text(md, encoding="utf-8")
        print(md)
        print(f"[saved baseline] {run_dir}")
        return 0 if total_faults == 0 else 2

    # Compare mode
    base_dir = args.out_root / "baselines" / args.compare
    base_summary_path = base_dir / "summary.json"
    if not base_summary_path.exists():
        print(f"Baseline '{args.compare}' not found at {base_summary_path}. Run --save-baseline {args.compare} first.", file=sys.stderr)
        return 1

    base_summary = json.loads(base_summary_path.read_text(encoding="utf-8"))
    tolerances = suite["regressionTolerances"]
    compare_cases: Dict[str, Any] = {}
    total_faults = 0
    total_regressions = 0

    for case in cases:
        cid = case["id"]
        cur = case_results[cid]
        base_entry = base_summary["cases"].get(cid)
        base_metrics = base_entry["metrics"] if base_entry else None
        faults = cur["faults"]
        total_faults += len(faults)

        reg_reasons: List[str] = []
        target_checks = None
        if cur["role"] == "regression" and base_metrics is not None:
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
