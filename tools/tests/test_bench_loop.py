import contextlib
import copy
import io
import json
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import bench_loop as bench


def analyzer_report():
    # Mirror the wire names in McpToolHandlers.BuildPerceptualReport.
    return {
        "durationSec": 0.62,
        "safety": {"isSilent": False, "clipped": False, "clippedSamples": 0, "dcOffsetSignificant": False},
        "spectrum": {
            "centroidHz": 1400.0, "rolloff85Hz": 4380.0, "meanSpectralFlatness": 0.22, "spectralPeaks": [],
            "bandEnergyRatios": {
                "subLt80Hz": 0.03, "low80To250Hz": 0.04,
                "lowMid250To800Hz": 0.12, "mid800To2500Hz": 0.36,
                "highMid2500To6000Hz": 0.24, "high6000To12000Hz": 0.16, "airGt12000Hz": 0.05,
            },
        },
        "dynamics": {
            "peakDb": -1.0, "activeCrestFactorDb": 14.0, "timeDomainKurtosis": 7.0,
            "primaryAttackTimeSec": 0.020, "primaryAttackRiseTimeMs": 0.3,
            "peakToTail35MsDb": 23.0, "peakToTail150MsDb": 69.0,
            "bandDecayT20Ms": {
                "subLowLt300HzT20Ms": 132.0, "mid300To2kHzT20Ms": 98.0,
                "highMid2kTo6kHzT20Ms": 54.0, "highGt6kHzT20Ms": 40.0,
            },
        },
        "timeStructure": {
            "onsets": [{"timeSec": 0.02, "deltaFromPrevMs": 0.0, "peakDb": -1.0, "riseTimeMs": 0.3}],
            "segments": [], "transientDensityPerSec": 1.6,
        },
        "microTime": {
            "temporalPhaseCoherence": 0.71, "spectralPhaseCoherence": 0.83, "primaryAttackAsymmetry": 0.2,
        },
        "spatial": {"stereoCorrelation": 0.64, "stereoBalanceDb": 0.65},
    }


class AnalyzerTests(unittest.TestCase):
    def test_reads_nested_report_without_inventing_removed_metrics(self):
        metrics = bench.extract_key_metrics(analyzer_report())
        self.assertEqual(metrics["peakDb"], -1)
        self.assertEqual(metrics["centroidHz"], 1400)
        self.assertEqual(metrics["onsetCount"], 1)
        self.assertEqual(metrics["spectralPhaseCoherence"], 0.83)
        self.assertEqual(metrics["bandDecayT20Ms"]["mid300To2kHzT20Ms"], 98)
        self.assertEqual(metrics["stereoCorrelation"], 0.64)
        self.assertEqual(metrics["mid250To2500Pct"], 48)
        self.assertAlmostEqual(metrics["lowBandLt250Pct"], 7)
        self.assertEqual(bench.check_technical_faults(metrics), [])
        for removed in ("rmsDb", "maxSpectralCrest", "dcOffset"):
            self.assertNotIn(removed, metrics)

    def test_faults_reflect_analyzer_safety_and_measured_peak(self):
        data = analyzer_report()
        data["dynamics"]["peakDb"] = 0.0
        data["safety"].update(clipped=True, clippedSamples=12, dcOffsetSignificant=True)
        metrics = bench.extract_key_metrics(data)
        self.assertEqual(bench.check_technical_faults(metrics), ["CLIPPED(12)", "DC_OFFSET"])
        data["dynamics"]["peakDb"] = -85.0
        data["safety"].update(isSilent=True, clipped=False, clippedSamples=0, dcOffsetSignificant=False)
        self.assertEqual(
            bench.check_technical_faults(bench.extract_key_metrics(data)),
            ["SILENT_AUDIO", "LOW_PEAK(-85.0dB)"],
        )

    def test_mono_and_silent_reports_can_omit_stereo_measurements(self):
        data = analyzer_report()
        data["spatial"] = {}
        metrics = bench.extract_key_metrics(data)
        self.assertNotIn("stereoCorrelation", metrics)
        self.assertNotIn("stereoBalanceDb", metrics)

    def test_rejects_legacy_and_missing_or_nonfinite_fields(self):
        with self.assertRaisesRegex(bench.BenchmarkError, r"Missing report.safety"):
            bench.extract_key_metrics({"peakDb": -1.0, "rmsDb": -18.0, "clipped": False})
        for value in (None, True, float("nan"), float("inf"), "-1.0"):
            with self.subTest(value=value):
                data = analyzer_report()
                data["dynamics"]["peakDb"] = value
                with self.assertRaisesRegex(bench.BenchmarkError, r"Invalid report.dynamics.peakDb"):
                    bench.extract_key_metrics(data)
        data = analyzer_report()
        del data["spectrum"]["bandEnergyRatios"]["high6000To12000Hz"]
        with self.assertRaisesRegex(bench.BenchmarkError, r"Missing report.spectrum.bandEnergyRatios"):
            bench.extract_key_metrics(data)

    def test_removed_target_metric_is_not_treated_as_zero(self):
        with self.assertRaisesRegex(bench.BenchmarkError, "Missing target metrics.rmsDb"):
            bench.check_target_ranges(bench.extract_key_metrics(analyzer_report()), {"rmsDb": [-10, 10]})


class CommandTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve()
        self.bases = self.root / "baselines"
        self.report = analyzer_report()
        self.fail_second_case = False
        self.calls = []

        dotnet = patch.object(bench, "find_dotnet", return_value="mock-dotnet")
        self.find_dotnet = dotnet.start()
        self.addCleanup(dotnet.stop)

        def call_tool(name, args):
            self.calls.append((name, dict(args)))
            if name == "synthesize_recipe":
                if self.fail_second_case and Path(args["outputPath"]).stem == "reg_glass_clink":
                    raise RuntimeError("synthetic failure on second render")
                Path(args["outputPath"]).write_bytes(b"test WAV")
                return {}
            if name == "analyze_audio":
                Path(args["spectrogramPath"]).write_bytes(b"test PNG")
                return {"report": copy.deepcopy(self.report)}
            raise AssertionError(name)

        client = patch.object(bench, "McpClient")
        client_stub = client.start()
        client_stub.return_value.call_tool.side_effect = call_tool
        self.addCleanup(client.stop)
        png = patch.object(bench, "HAS_PIL", False)
        png.start()
        self.addCleanup(png.stop)

        self.suite = self.root / "suite.json"
        data = json.loads(bench.DEFAULT_SUITE.read_text(encoding="utf-8"))
        ids = {"reg_wood_knock", "reg_glass_clink"}
        data["cases"] = [c for c in data["cases"] if c["id"] in ids]
        self.suite.write_text(json.dumps(data), encoding="utf-8")

    def cli(self, *args):
        argv = [
            "bench_loop.py", "--skip-build", "--out-root", str(self.root), "--suite", str(self.suite), *args,
        ]
        out, err = io.StringIO(), io.StringIO()
        with patch.object(sys, "argv", argv), contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
            code = bench.main()
        return code, out.getvalue(), err.getvalue()

    def test_staged_success_can_compare_and_detect_regression(self):
        self.assertEqual(self.cli("--save-baseline", "first")[0], 0)
        base = self.bases / "first"
        self.assertEqual(sorted(p.name for p in self.bases.iterdir()), ["first"])
        summary = json.loads((base / "summary.json").read_text(encoding="utf-8"))
        self.assertEqual(summary["metricsSchemaVersion"], bench.METRICS_SCHEMA_VERSION)
        for entry in summary["cases"].values():
            self.assertTrue((base / entry["wavPath"]).is_file())
            self.assertTrue((base / entry["pngPath"]).is_file())
            self.assertIn("dynamics", entry["rawReport"])

        code, output, _ = self.cli("--compare", "first", "--run-name", "unchanged")
        self.assertEqual(code, 0)
        self.assertIn("**PASS**", output)
        self.assertIn("Active crest dB", output)
        self.assertNotIn("MaxCrest", output)

        self.report["spectrum"]["centroidHz"] *= 2
        code, output, _ = self.cli("--compare", "first", "--run-name", "changed")
        self.assertEqual(code, 2)
        self.assertIn("centroidHz ratio", output)

    def test_missing_regression_case_never_reaches_render(self):
        self.assertEqual(self.cli("--save-baseline", "wood", "--only", "reg_wood_knock")[0], 0)
        before = len(self.calls)
        code, output, err = self.cli("--compare", "wood", "--only", "reg_glass_clink")
        self.assertEqual(code, 1)
        self.assertEqual(len(self.calls), before)
        self.assertIn("no results for regression cases: reg_glass_clink", err)
        self.assertNotIn("PASS", output)

    def test_compare_rejects_legacy_baseline_before_render(self):
        legacy = self.bases / "legacy"
        legacy.mkdir(parents=True)
        (legacy / "summary.json").write_text('{"cases": {}}', encoding="utf-8")
        code, _, err = self.cli("--compare", "legacy")
        self.assertEqual(code, 1)
        self.assertIn("incompatible metrics format", err)
        self.find_dotnet.assert_not_called()

    def test_failed_and_partial_runs_never_replace_baseline(self):
        self.assertEqual(self.cli("--save-baseline", "good")[0], 0)
        good_summary = self.bases / "good" / "summary.json"
        original = good_summary.read_bytes()

        code, _, err = self.cli("--save-baseline", "good", "--only", "reg_glass_clink")
        self.assertEqual(code, 1)
        self.assertIn("already exists", err)
        self.assertEqual(good_summary.read_bytes(), original)

        self.fail_second_case = True
        code, _, err = self.cli("--save-baseline", "unfinished")
        self.assertEqual(code, 1)
        self.assertIn("failure on second render", err)
        self.assertEqual(sorted(p.name for p in self.bases.iterdir()), ["good"])
        self.assertEqual(good_summary.read_bytes(), original)

        self.fail_second_case = False
        self.report["safety"].update(clipped=True, clippedSamples=12)
        code, output, err = self.cli("--save-baseline", "fault")
        self.assertEqual(code, 2)
        self.assertIn("CLIPPED(12)", output)
        self.assertIn("Baseline not saved", err)
        self.assertEqual(sorted(p.name for p in self.bases.iterdir()), ["good"])
        self.assertEqual(good_summary.read_bytes(), original)

    def test_invalid_report_and_real_reference_do_not_publish_baseline(self):
        code, _, err = self.cli("--save-baseline", "bad_ref", "--real-ref", "invalid")
        self.assertEqual(code, 1)
        self.assertIn("Invalid --real-ref", err)
        self.assertFalse(self.bases.exists())
        self.find_dotnet.assert_not_called()

        del self.report["dynamics"]["peakDb"]
        code, _, err = self.cli("--save-baseline", "bad_report")
        self.assertEqual(code, 1)
        self.assertIn("reg_wood_knock: incompatible analyze_audio report", err)
        self.assertIn("Missing report.dynamics.peakDb", err)
        self.assertEqual(list(self.bases.iterdir()), [])

    def test_real_reference_also_uses_nested_layout(self):
        ref = self.root / "reference.wav"
        ref.write_bytes(b"test WAV")
        code, _, err = self.cli(
            "--save-baseline", "wood_ref", "--only", "reg_wood_knock",
            "--real-ref", f"reg_wood_knock={ref}",
        )
        self.assertEqual((code, err), (0, ""))
        base = self.bases / "wood_ref"
        data = json.loads((base / "summary.json").read_text(encoding="utf-8"))
        real = data["realReferences"]["reg_wood_knock"]
        self.assertEqual(real["metrics"]["peakDb"], -1)
        self.assertTrue((base / real["pngPath"]).is_file())


if __name__ == "__main__":
    unittest.main()
