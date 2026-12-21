using System;
using PhysSE.Core;

internal static class EnvironmentChecks
{
    internal static void Run()
    {
        CheckFlowingWater();
        CheckWindCanopy();
        CheckWindVortexSweep();
        CheckRealtimeCombustionParity();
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
            Turbulence = 0f, ObstacleSizeMm = 10f, WindSpeedStartMs = 10f, WindSpeedEndMs = 14f
        };
        float[] smoothed = Wind(sweep);
        Require(Rms(smoothed) > 0.0001, "Continuous Strouhal sweep audible");
        float lo = float.PositiveInfinity, hi = 0f;
        for (int i = 4; i < 20; i++)
        {
            float rms = (float)Rms(smoothed, Rate * i / 8, Rate * (i + 1) / 8);
            lo = Math.Min(lo, rms);
            hi = Math.Max(hi, rms);
        }
        Require(lo > 0f && hi / lo < 4f, "Crossing the old 240 Hz threshold stays continuous without silent gaps");
    }

    private static void CheckRealtimeCombustionParity()
    {
        const int sr = 48000;
        var camp = new CombustionParams
        {
            ReleaseEnergyJ = 28f,
            PulseRateStartHz = 5.5f,
            PulseRateEndHz = 6.5f,
            Regularity = 0f,
            ExpansionMs = 14f,
            TurbulenceMix = 0.62f,
            PulseMix = 0.65f,
            CrackleMix = 0.675f
        };

        float[] offline = new float[sr * 4];
        CombustionSynthesizer.Synthesize(offline, sr, PhenomenonId.FlameCombustion, camp, 12345, 0f);
        for (int i = 0; i < offline.Length; i++) offline[i] *= 0.48f;
        var offStats = AnalyzeCombustion(offline, 1, sr);

        var streamer = new RealtimeCombustionStreamer(12345, sr, maxVoices: 48);
        streamer.UpdateParams(camp, 0f, 0.85f, 1.0f, 6.0f);
        float[] streamBuf = new float[sr * 4 * 2];
        streamer.RenderBlock(streamBuf.AsSpan(), 2, sr);
        var strStats = AnalyzeCombustion(streamBuf, 2, sr);

        // Simulate 1.6s linked drag (tempo 1.0->1.84x, force 1.0->1.72x) across 16 seeds
        double dragAvgDiff = 0.0;
        double dragMinDiff = double.PositiveInfinity;
        var dragStatsSample = default(CombustionStats);
        int[] seeds = { 1, 7, 42, 99, 100, 256, 512, 777, 1000, 1234, 1337, 2026, 3141, 4096, 8192, 12345 };
        foreach (int seed in seeds)
        {
            var sd = new RealtimeCombustionStreamer(seed, sr, maxVoices: 48);
            sd.UpdateParams(camp, 0f, 0.85f, 1.0f, 6.0f);
            float[] warm = new float[sr * 2];
            sd.RenderBlock(warm.AsSpan(), 2, sr);

            const int steps = 80;
            int blkFrames = (int)((1.60 * sr) / steps);
            float[] all = new float[steps * blkFrames * 2];
            float[] blk = new float[blkFrames * 2];
            for (int st = 0; st < steps; st++)
            {
                double u = st / (double)(steps - 1);
                float tempo = (float)(1.0 + 0.84 * u);
                float force = (float)(1.0 + 0.72 * u);
                var cp = new CombustionParams
                {
                    ReleaseEnergyJ = 28f * force,
                    PulseRateStartHz = 5.5f * tempo,
                    PulseRateEndHz = 6.5f * tempo,
                    Regularity = 0f,
                    ExpansionMs = 14f,
                    TurbulenceMix = 0.62f,
                    PulseMix = 0.65f,
                    CrackleMix = 0.675f
                };
                sd.UpdateParams(cp, 0f, 0.85f, 1.0f, 6.0f);
                sd.RenderBlock(blk.AsSpan(), 2, sr);
                Array.Copy(blk, 0, all, st * blk.Length, blk.Length);
            }
            int half = all.Length / 2;
            double eDb = ToDb(Rms(all, 0, half));
            double lDb = ToDb(Rms(all, half, all.Length));
            double diff = lDb - eDb;
            dragAvgDiff += diff;
            if (diff < dragMinDiff) dragMinDiff = diff;
            if (seed == 12345) dragStatsSample = AnalyzeCombustion(all, 2, sr);
        }
        dragAvgDiff /= seeds.Length;

        var engine = new CombustionParams
        {
            ReleaseEnergyJ = 68f,
            PulseRateStartHz = 26f,
            PulseRateEndHz = 48f,
            Regularity = 0.88f,
            ExpansionMs = 10f,
            TurbulenceMix = 0.48f,
            PulseMix = 1.0f,
            CrackleMix = 0.27f
        };
        var engStreamer = new RealtimeCombustionStreamer(12345, sr, maxVoices: 48);
        engStreamer.UpdateParams(engine, 0f, 0.85f, 1.0f, 4.5f);
        float[] engBuf = new float[sr * 3 * 2];
        engStreamer.RenderBlock(engBuf.AsSpan(), 2, sr);
        var engStats = AnalyzeCombustion(engBuf, 2, sr);

        Console.WriteLine($"  Combustion Offline(*0.48): Peak={offStats.PeakDb:F2} RMS={offStats.RmsDb:F2} Crest={offStats.CrestDb:F2} P10={offStats.P10Db:F2} P25={offStats.P25Db:F2} P90={offStats.P90Db:F2} Dyn={offStats.P90Db - offStats.P10Db:F2}");
        Console.WriteLine($"  Combustion Streamer 28J  : Peak={strStats.PeakDb:F2} RMS={strStats.RmsDb:F2} Crest={strStats.CrestDb:F2} P10={strStats.P10Db:F2} P25={strStats.P25Db:F2} P90={strStats.P90Db:F2} Dyn={strStats.P90Db - strStats.P10Db:F2} MaxJump={strStats.MaxJump:F4} Large={strStats.LargeJumps}");
        Console.WriteLine($"  Combustion Drag 28->48J  : Peak={dragStatsSample.PeakDb:F2} RMS={dragStatsSample.RmsDb:F2} Crest={dragStatsSample.CrestDb:F2} P25={dragStatsSample.P25Db:F2} Dyn={dragStatsSample.P90Db - dragStatsSample.P10Db:F2} MaxJump={dragStatsSample.MaxJump:F4} Large={dragStatsSample.LargeJumps} AvgRise={dragAvgDiff:+0.00;-0.00}dB MinRise={dragMinDiff:+0.00;-0.00}dB");
        Console.WriteLine($"  Combustion Engine 68J    : Peak={engStats.PeakDb:F2} RMS={engStats.RmsDb:F2} Crest={engStats.CrestDb:F2} P25={engStats.P25Db:F2} MaxJump={engStats.MaxJump:F4} Large={engStats.LargeJumps}");

        Require(Math.Abs(strStats.P25Db - offStats.P25Db) < 5.0,
            $"Realtime combustion floor should match offline parity (stream P25={strStats.P25Db:F2}, offline P25={offStats.P25Db:F2})");
        Require(strStats.CrestDb > 18.0, $"Random combustion must preserve crackle crest factor ({strStats.CrestDb:F2} dB)");
        Require(strStats.PeakDb - strStats.P25Db > 28.0, $"Peak-to-floor ratio must keep noise bed recessed ({strStats.PeakDb - strStats.P25Db:F2} dB)");
        Require(strStats.P90Db - strStats.P10Db > 10.0, $"20ms dynamic range must not flatten into constant noise ({strStats.P90Db - strStats.P10Db:F2} dB)");
        Require(strStats.LargeJumps == 0 && strStats.Clipped == 0, "Realtime combustion idle must have zero large jumps or clips");
        Require(dragStatsSample.LargeJumps == 0 && dragStatsSample.Clipped == 0, "Realtime combustion drag must have zero large jumps or clips");
        Require(engStats.RmsDb > -38.0 && engStats.LargeJumps == 0 && engStats.Clipped == 0, "Periodic combustion engine must be audible and clean");
    }

    private struct CombustionStats
    {
        public double PeakDb, RmsDb, CrestDb, P10Db, P25Db, P50Db, P90Db, MaxJump;
        public int LargeJumps, Clipped;
    }

    private static double ToDb(double x) => 20.0 * Math.Log10(Math.Max(1e-9, x));

    private static CombustionStats AnalyzeCombustion(float[] samples, int ch, int sr)
    {
        int frames = samples.Length / ch;
        var mono = new float[frames];
        double pk = 0.0, sumSq = 0.0, maxJump = 0.0;
        int large = 0, clipped = 0;
        for (int f = 0; f < frames; f++)
        {
            float l = samples[f * ch];
            float r = ch > 1 ? samples[f * ch + 1] : l;
            Require(float.IsFinite(l) && float.IsFinite(r), "Combustion samples must be finite");
            mono[f] = 0.5f * (l + r);
            double al = Math.Abs(l), ar = Math.Abs(r);
            if (al > pk) pk = al;
            if (ar > pk) pk = ar;
            if (al > 0.9999 || ar > 0.9999) clipped++;
            sumSq += 0.5 * (l * l + r * r);
            if (f > 0)
            {
                double jl = Math.Abs(l - samples[(f - 1) * ch]);
                double jr = ch > 1 ? Math.Abs(r - samples[(f - 1) * ch + 1]) : 0.0;
                double j = Math.Max(jl, jr);
                if (j > maxJump) maxJump = j;
                if (j > 0.25) large++;
            }
        }
        int win = Math.Max(1, (int)(0.020 * sr));
        int step = Math.Max(1, win / 2);
        var wrms = new System.Collections.Generic.List<double>();
        for (int i = 0; i <= frames - win; i += step)
        {
            double s = 0.0;
            for (int k = 0; k < win; k++) { double v = mono[i + k]; s += v * v; }
            wrms.Add(Math.Sqrt(s / win));
        }
        wrms.Sort();
        double pkDb = ToDb(pk);
        double rmsDb = ToDb(Math.Sqrt(sumSq / Math.Max(1, frames)));
        return new CombustionStats
        {
            PeakDb = pkDb,
            RmsDb = rmsDb,
            CrestDb = pkDb - rmsDb,
            P10Db = ToDb(wrms[(int)(0.10 * wrms.Count)]),
            P25Db = ToDb(wrms[(int)(0.25 * wrms.Count)]),
            P50Db = ToDb(wrms[(int)(0.50 * wrms.Count)]),
            P90Db = ToDb(wrms[(int)(0.90 * wrms.Count)]),
            MaxJump = maxJump,
            LargeJumps = large,
            Clipped = clipped
        };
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
