using PhysSE.Core;
using static InverseAuditFixtures;

internal static class InverseOrder6Checks
{
    public static void Run()
    {
        var failures = new List<string>();
        void Check(string name, bool ok, string detail)
        {
            if (!ok) failures.Add($"{name}: {detail}");
        }
        void Group(string name, Action action)
        {
            try { action(); }
            catch (Exception e) { failures.Add($"{name}: {e.GetType().Name}: {e.Message}"); }
        }
        void Different(string name, InverseSceneSpec a, InverseSceneSpec b)
        {
            double diff = MaxAbsDiff(Direct(a), Direct(b));
            Check(name, diff > 1e-4, $"MaxAbsDiff={diff}");
        }
        void Increasing(string name, float[][] waves)
        {
            var rms = waves.Select(ComputeTotalRmsDb).ToArray();
            Check(name, rms[0] < rms[1] && rms[1] < rms[2], $"RMS={string.Join(", ", rms)} dBFS");
        }
        void Reject(string name, Action action)
        {
            try { action(); Check(name, false, "Expected ArgumentException."); }
            catch (ArgumentException) { }
        }

        Group("H16_SheetTensionSnapAndSilentCompanion/tension", () =>
        {
            var a = Sheet(); a.SheetDeformations[0].BendAngleRad = 0.6f;
            var b = a.Clone(); b.SheetDeformations[0].InPlaneTensionNPerM = 500f;
            Different("H16/tension", a, b);
        });
        Group("H16_SheetTensionSnapAndSilentCompanion/snap", () =>
        {
            var s = Sheet(); s.SheetDeformations[0].BucklingSnapCount = 4;
            var p = PhysSEEngine.CompileInverse(s);
            Check("H16/standalone snaps", p.SheetDeformations.Any(e => e.BucklingSnapTimesSec.Count == 4),
                $"Sheet events={p.SheetDeformations.Count}");
            double rms = ComputeTotalRmsDb(Direct(s));
            Check("H16/snap audible", rms > -100, $"RMS={rms} dBFS");
        });
        Group("H16_SheetTensionSnapAndSilentCompanion/curvature", () =>
        {
            var s = Sheet(); s.SheetDeformations[0].CurvatureChangePerM = 1f;
            double direct = ComputeTotalRmsDb(Direct(s));
            Check("H16/subcritical direct silent", double.IsNegativeInfinity(direct), $"RMS={direct} dBFS");
            var recipe = PhysSEEngine.CompileInverse(s).BuildCompanionAtomicRecipe();
            recipe.Layers.RemoveAll(l => l.Kind != AtomicPrimitiveKind.FrictionSlide);
            // An absent slide layer is valid; render any emitted slides in isolation.
            if (recipe.Layers.Count > 0)
            {
                double rms = ComputeTotalRmsDb(PhysSEEngine.RenderRecipe(recipe).Samples);
                Check("H16/no audible companion slide", rms <= -100, $"RMS={rms} dBFS");
            }
        });
        Group("H17_FluidCompanionFidelity/pour", () =>
        {
            double high = CompanionRms(BuildPour(9e-5f, new Vec3(0.1f, 0.8f, 0f), true));
            double low = CompanionRms(BuildPour(1.5e-5f, new Vec3(0.1f, 0.8f, 0f), true));
            Check("H17/pour RMS responds", Math.Abs(high - low) > 0.5, $"RMS high/low={high}/{low}");
        });
        Group("H17_FluidCompanionFidelity/splash", () =>
        {
            double rms = CompanionRms(BuildSplashZeroBreakup());
            Check("H17/zero breakup audible", rms > -80, $"RMS={rms} dBFS");
        });
        Group("H18_FluidMissingImpactorAndSlowEntry/validate", () =>
        {
            var s = BuildSplashZeroBreakup(); s.FluidInteractions[0].ImpactorPartId = "";
            Reject("H18/Validate", () => s.Validate());
        });
        Group("H18_FluidMissingImpactorAndSlowEntry/render", () =>
        {
            var s = BuildSplashZeroBreakup(); s.FluidInteractions[0].ImpactorPartId = "";
            Reject("H18/RenderInverse", () => PhysSEEngine.RenderInverse(s));
        });
        Group("H18_FluidMissingImpactorAndSlowEntry/slow", () =>
        {
            var waves = new[] { 0.001f, 0.05f, 0.30f }.Select(v =>
            {
                var s = BuildSplashZeroBreakup(); s.Export.AutoNormalize = false;
                s.FluidInteractions[0].SurfaceBreakupRatio = 0.3f;
                s.FluidInteractions[0].ImpactSpeedMs = v; return Direct(s);
            }).ToArray();
            Increasing("H18/slow entry RMS", waves);
            Check("H18/distinct waveforms", MaxAbsDiff(waves[0], waves[1]) > 0 &&
                MaxAbsDiff(waves[1], waves[2]) > 0 && MaxAbsDiff(waves[0], waves[2]) > 0,
                "At least two entry waveforms are identical.");
        });
        Group("H19_AirflowDirectionAndLowSpeed/direction", () =>
        {
            var a = Airflow(8f); var b = a.Clone();
            b.Airflows[0].FlowDirection = new Vec3(0f, 1f, 0f);
            Different("H19/direction", a, b);
        });
        Group("H19_AirflowDirectionAndLowSpeed/slow", () =>
        {
            var waves = new[] { 0.001f, 0.1f, 0.4f }.Select(v =>
            {
                var s = Airflow(v); s.Airflows[0].TurbulenceIntensity = 0f;
                s.Airflows[0].GustIntensity = 0f; return Direct(s);
            }).ToArray();
            Increasing("H19/low speed RMS", waves);
        });
        Group("H20_CombustionLowPowerAndOverpressure/heat", () =>
            Increasing("H20/low power RMS", new[] { 0.01f, 1f, 100f }
                .Select(w => Direct(Combustion(w, 0f))).ToArray()));
        Group("H20_CombustionLowPowerAndOverpressure/burst", () =>
        {
            double low = ComputeTotalRmsDb(Direct(Combustion(0f, 1f)));
            double high = ComputeTotalRmsDb(Direct(Combustion(0f, 200f)));
            Check("H20/pressure RMS", high > low + 1, $"RMS 1/200 Pa={low}/{high}");
        });
        Group("H20_CombustionLowPowerAndOverpressure/combined", () =>
            Different("H20/combined", Combustion(1f, 50f), Combustion(1f, 0f)));
        Group("M06_PourShortDurationAndHighJet/duration", () =>
        {
            var s = BuildPour(9e-5f, Vec3.Zero, true); s.FluidInteractions[0].DurationSec = 0.01f;
            var pours = PhysSEEngine.CompileInverse(s).FluidPours;
            Check("M06/pour exists", pours.Count > 0, "No compiled pour.");
            if (pours.Count > 0)
                Check("M06/short duration", pours[0].DurationSec <= 0.02f, $"Duration={pours[0].DurationSec}");
        });
        Group("M06_PourShortDurationAndHighJet/jet", () =>
        {
            var a = BuildPour(9e-5f, Vec3.Zero, true);
            a.FluidInteractions[0].JetDiameterM = 0.004f; a.FluidInteractions[0].JetDropHeightM = 6f;
            var b = a.Clone(); b.FluidInteractions[0].JetDropHeightM = 10f;
            var x = PhysSEEngine.CompileInverse(a).FluidPours;
            var y = PhysSEEngine.CompileInverse(b).FluidPours;
            Check("M06/jets exist", x.Count > 0 && y.Count > 0, "Missing compiled pour.");
            if (x.Count > 0 && y.Count > 0)
                Check("M06/jet speeds differ", x[0].JetSpeedMs != y[0].JetSpeedMs,
                    $"JetSpeed={x[0].JetSpeedMs}/{y[0].JetSpeedMs}");
        });
        Group("M10_SheetBendingModulusOverride", () =>
        {
            var a = Sheet(); a.SheetDeformations[0].BucklingSnapCount = 3;
            a.SheetDeformations[0].BendingModulusGpa = 0.5f;
            var b = a.Clone(); b.SheetDeformations[0].BendingModulusGpa = 50f;
            Different("M10/modulus", a, b);
        });
        if (failures.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, failures));
    }

    private static float[] Direct(InverseSceneSpec s) => PhysSEEngine.RenderInverse(s).Samples;
    private static double CompanionRms(InverseSceneSpec s)
        => ComputeTotalRmsDb(PhysSEEngine.RenderRecipe(
            PhysSEEngine.CompileInverse(s).BuildCompanionAtomicRecipe()).Samples);
    private static InverseSceneSpec Sheet()
    {
        var s = CreateBaseScene("order6_sheet"); s.Export.AutoNormalize = false;
        s.SheetDeformations.Add(new InverseSheetDeformationSpec { SheetPartId = "b",
            BendAngleRad = 0f, BendingAngularSpeedRadSec = 0f, CurvatureChangePerM = 0f,
            SlidingSpeedMs = 0f, TearingSpeedMs = 0f, InPlaneTensionNPerM = 0f });
        return s;
    }
    private static InverseSceneSpec Airflow(float speed)
    {
        var s = CreateBaseScene("order6_airflow"); s.Export.AutoNormalize = false;
        s.Airflows.Add(new InverseAirflowSpec { ObstaclePartId = "b", ApertureDiameterM = 0f,
            FlowSpeedStartMs = speed, FlowSpeedEndMs = speed, FlowDirection = new Vec3(1f, 0f, 0f) });
        return s;
    }
    private static InverseSceneSpec Combustion(float heat, float pressure)
    {
        var s = CreateBaseScene("order6_combustion"); s.Export.AutoNormalize = false;
        s.Combustion.Add(new InverseCombustionSpec { DurationSec = 0.8f,
            HeatReleaseRateW = heat, OverpressurePa = pressure });
        return s;
    }
}
