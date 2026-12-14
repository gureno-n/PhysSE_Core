using System;
using PhysSE.Core;

internal static class EnvironmentChecks
{
    internal static void Run()
    {
        CheckFlowingWater();
        CheckWindCanopy();
        CheckWindVortexSweep();
    }

    private const int Rate = 24000;
    private const int Samples = Rate * 3;

    private static float[] Water(FlowingWaterParams p, int seed = 841, int rate = Rate)
    {
        var b = new float[Samples];
        FlowingWaterSynthesizer.Synthesize(b, rate, p, seed);
        return b;
    }

    private static float[] Wind(AirWindParams p)
    {
        var b = new float[Samples];
        AirWindSynthesizer.Synthesize(b, Rate, p, 7982);
        return b;
    }

    private static void CheckFlowingWater()
    {
        var nominal = new FlowingWaterParams();
        float[] brook = Water(nominal);
        Require(Rms(brook) > 0.012, "Flow is audible at default parameters");
        Require(Equal(brook, Water(nominal.Clone())), "Flow is deterministic across clones");
        Require(!Equal(brook, Water(nominal, 842)), "Flow responds to the seed");
        Require(ExactlyZero(Water(new FlowingWaterParams { FlowSpeedMs = 0f })), "Still water is silent");
        Require(Rms(brook) > 1.5 * Rms(Water(new FlowingWaterParams { FlowSpeedMs = 0.2f })),
            "Faster water has more acoustic energy before mastering");
        var noAir = nominal.Clone();
        noAir.Aeration = 0f;
        float[] bedOnly = Water(noAir);
        Require(Rms(bedOnly) > 0.005, "Rough-bed fluctuation remains without bubbles");
        Require(Rms(Subtract(brook, bedOnly)) > 0.008, "Aeration controls a distinct bubble source");
        var deeper = nominal.Clone();
        deeper.WaterDepthM = 0.38f;
        var deeperBed = deeper.Clone();
        deeperBed.Aeration = 0f;
        var shallower = nominal.Clone();
        shallower.WaterDepthM = 0.055f;
        var shallowerBed = shallower.Clone();
        shallowerBed.Aeration = 0f;
        Require(Brightness(Subtract(Water(shallower), Water(shallowerBed))) >
                1.14 * Brightness(Subtract(Water(deeper), Water(deeperBed))),
            "Deep-flow bubble resonances shift toward lower frequencies");
        var polished = noAir.Clone();
        polished.BedRoughnessM = 0;
        var rough = noAir.Clone();
        rough.BedRoughnessM = 0.16f;
        Require(Rms(Water(rough)) > 1.25 * Rms(Water(polished)), "Bed roughness changes agitation");
        var steeper = noAir.Clone();
        steeper.SlopeDeg = 22f;
        var flat = noAir.Clone();
        flat.SlopeDeg = 0f;
        Require(Rms(Water(steeper)) > 1.25 * Rms(Water(flat)), "Bed slope independently changes agitation");
        var extreme = new FlowingWaterParams
        {
            FlowSpeedMs = 8f, WaterDepthM = .002f, SlopeDeg = 45f, BedRoughnessM = .5f, Aeration = 1f
        };
        Require(Rms(Water(extreme, rate: 8000)) > 0.01, "Extreme flow is finite and not silent at low sample rate");
        var bad = new FlowingWaterParams
        {
            FlowSpeedMs = float.NaN, WaterDepthM = float.NegativeInfinity, SlopeDeg = float.NaN,
            BedRoughnessM = float.NegativeInfinity, Aeration = float.PositiveInfinity
        };
        Require(Equal(brook, Water(bad)), "Invalid hydraulic controls fall back to defaults");
    }

    private static void CheckWindCanopy()
    {
        var legacy = new AirWindParams();
        var off = legacy.Clone();
        off.LeafRustleMix = 1f;
        off.LeafDensity = 0f;
        Require(Equal(Wind(legacy), Wind(off)), "Zero canopy density leaves legacy wind sample-identical");
        var leaf = new AirWindParams
        {
            GustBodyMix = 0f, VortexMix = 0f, BuffetingMix = 0f, LeafRustleMix = 1f,
            GustIntensity = 0f, WindSpeedStartMs = 17.5f, WindSpeedEndMs = 17.5f
        };
        float[] strong = Wind(leaf);
        Require(Rms(strong) > 0.02, "Canopy renders as standalone layer");
        Require(Equal(strong, Wind(leaf.Clone())), "Canopy is deterministic across clones");
        var lowerWind = leaf.Clone();
        lowerWind.WindSpeedStartMs = lowerWind.WindSpeedEndMs = 4.8f;
        Require(Rms(strong) > 2 * Rms(Wind(lowerWind)), "Wind drives leaf contacts and friction");
        var smaller = leaf.Clone();
        smaller.LeafSizeMm = 18f;
        var larger = leaf.Clone();
        larger.LeafSizeMm = 140f;
        Require(Brightness(Wind(smaller)) > 1.12 * Brightness(Wind(larger)),
            "Smaller leaves excite brighter components");
        var ramp = leaf.Clone();
        ramp.WindSpeedStartMs = 2f;
        ramp.WindSpeedEndMs = 20f;
        float[] renderedRamp = Wind(ramp);
        Require(Rms(renderedRamp, Samples - Rate, Samples - Rate / 8) > 1.45 * Rms(renderedRamp, Rate / 8, Rate),
            "Leaf render follows the actual within-file wind-speed ramp");
        var leafDisabled = leaf.Clone();
        leafDisabled.LeafRustleMix = 0;
        Require(ExactlyZero(Wind(leafDisabled)), "Opt-in off and all original mix controls off means silence");
    }

    private static void CheckWindVortexSweep()
    {
        var sweep = new AirWindParams
        {
            GustBodyMix = 0f, VortexMix = 1f, BuffetingMix = 0f, GustIntensity = 0f,
            Turbulence = 0f, ObstacleSizeMm = 10f, WindSpeedStartMs = 10f, WindSpeedEndMs = 14f,
            SmoothVortex = true
        };
        float[] smoothed = Wind(sweep);
        Require(Rms(smoothed) > 0.0001, "Smoothed Strouhal sweep audible");
        float lo = float.PositiveInfinity, hi = 0f;
        for (int i = 4; i < 20; i++)
        {
            float rms = (float)Rms(smoothed, Rate * i / 8, Rate * (i + 1) / 8);
            lo = Math.Min(lo, rms);
            hi = Math.Max(hi, rms);
        }
        Require(lo > 0f && hi / lo < 4f, "Crossing the old 240 Hz switch does not open silent gaps");
        sweep.SmoothVortex = false;
        Require(!Equal(smoothed, Wind(sweep)), "Old profile is retained unless smooth mode is enabled");
    }

    private static bool Equal(float[] a, float[] b)
    {
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }

    private static bool ExactlyZero(float[] a)
    {
        foreach (float x in a) if (x != 0f) return false;
        return true;
    }

    private static double Rms(float[] a, int start = 0, int end = -1)
    {
        double sum = 0;
        if (end < 0) end = a.Length;
        for (int i = start; i < end; i++)
        {
            float x = a[i];
            Require(float.IsFinite(x), "Source must be finite");
            sum += x * x;
        }
        return Math.Sqrt(sum / (end - start));
    }

    // Differentiated RMS over signal RMS is a cheap monotone proxy for frequency
    // on narrow bands (not a substitute for spectral analysis of full mixes).
    private static double Brightness(float[] a)
    {
        double diff = 0;
        double power = 0;
        for (int i = 1; i < a.Length; i++)
        {
            double d = a[i] - a[i - 1];
            diff += d * d;
            power += a[i] * a[i];
        }
        return Math.Sqrt(diff / power);
    }

    private static float[] Subtract(float[] a, float[] b)
    {
        var diff = new float[a.Length];
        for (int i = 0; i < diff.Length; i++) diff[i] = a[i] - b[i];
        return diff;
    }

    private static void Require(bool ok, string note)
    {
        if (!ok) throw new InvalidOperationException(note);
    }
}
