using System;
using System.Linq;
using PhysSE.Core;

internal static class MechanismChecks
{
    private const int SampleRate = 24000;

    public static void Run()
    {
        var stop = Slider((0f, 0f), (0.2f, 0f), (0.75f, 0.15f), (0.95f, 0.15f), (1.5f, 0.3f), (1.9f, 0.3f));
        var stopOnly = stop.Clone();
        stopOnly.SliderMotion.Friction.Gain = 0;
        var contact = Render(stopOnly);
        Check(Peak(contact, 0, 1.5f) == 0f, "stop transient must not precede endpoint");
        Check(Peak(contact, 1.5f, 1.62f) > 1e-4f, "moving slider should excite its endpoint contact");
        Check(Peak(contact, 1.84f, 1.9f) < 1e-4f, "holding a stop must not retrigger contact");

        var stoppedEarly = Slider((0f, 0f), (0.2f, 0f), (0.75f, 0.15f), (0.95f, 0.15f), (1.5f, 0.25f), (1.9f, 0.25f));
        var earlyStopOnly = stoppedEarly.Clone();
        earlyStopOnly.SliderMotion.Friction.Gain = 0;
        Check(Render(earlyStopOnly).All(x => x == 0f), "stopping before limit must emit zero contact audio");
        var slide = Render(stoppedEarly);
        Check(Peak(slide, 0, 0.2f) == 0f, "stationary prefix should be silent");
        Check(Peak(slide, 0.61f, 0.7f) > 1e-4f, "sliding must continue beyond the legacy 450 ms cap");
        Check(Peak(slide, 0.86f, 0.92f) < 1e-5f, "settled pause must not excite friction");
        Check(Peak(slide, 1.27f, 1.45f) > 1e-4f, "sliding must resume after pause");
        Check(Peak(slide, 1.82f, 1.9f) < 1e-5f, "settled interior stop must not excite friction");
        Check(slide.SequenceEqual(Render(stoppedEarly)), "same slider state and seed must be deterministic");

        var slowFriction = Render(Slider((0f, 0.015625f), (1f, 0.046875f)));
        var fastFriction = Render(Slider((0f, 0.02f), (1f, 0.27f)));
        Check(Peak(fastFriction, 0.2f, 0.8f) > 1.3f * Peak(slowFriction, 0.2f, 0.8f),
            "faster sliding must increase excitation");
        var otherRailPosition = Render(Slider((0f, 0.15625f), (1f, 0.1875f)));
        Check(!slowFriction.SequenceEqual(otherRailPosition),
            "absolute guide position must affect the moving contact's modal coupling");

        var returning = Slider((0f, 0.3f), (0.2f, 0.3f), (0.7f, 0f), (1.1f, 0f), (1.5f, 0.3f));
        returning.SliderMotion.Friction.Gain = 0;
        var backAndForth = Render(returning);
        Check(Peak(backAndForth, 0, 0.7f) == 0f, "departing an initial bound is not an impact");
        Check(Peak(backAndForth, 0.7f, 0.8f) > 1e-4f && Peak(backAndForth, 1.5f, 1.6f) > 1e-4f,
            "arrival can excite either endpoint");
        returning.TempoScale = 2f;
        var faster = Render(returning);
        Check(Peak(faster, 0f, 0.35f) == 0f && Peak(faster, 0.35f, 0.42f) > 1e-4f,
            "tempo scales endpoint arrival time");

        var grazing = Slider((0f, 0.29f), (1f, 0.3f));
        grazing.SliderMotion.Friction.Gain = 0;
        Check(Render(grazing).All(x => x == 0f), "slow arrival below threshold must not excite contact");

        var motionClone = stoppedEarly.Clone();
        motionClone.SliderMotion.Keyframes[4] = new SliderKeyframe(1.5f, 0.3f);
        motionClone.SliderMotion.Friction.Gain = 0f;
        Check(stoppedEarly.SliderMotion.Keyframes[4].PositionM == 0.25f && stoppedEarly.SliderMotion.Friction.Gain > 0f,
            "clone must preserve independent slider state and templates");
        var cache = new AtomicRecipeCache();
        cache.RegisterRecipe("slider", stoppedEarly);
        var cached = cache.GetOrSynthesize("slider", PhysicsModulation.CreateDefault());
        var repeat = cache.GetOrSynthesize("slider", PhysicsModulation.CreateDefault());
        Check(!cached.WasCacheHit && repeat.WasCacheHit && cached.Samples.SequenceEqual(repeat.Samples),
            "runtime cache must preserve slider recipes");

        var invalid = Slider((0f, 0f), (0.4f, 0.31f));
        bool rejected = false;
        try { Render(invalid); } catch (ArgumentException) { rejected = true; }
        Check(rejected, "out-of-travel keyframe must be rejected");

        var modal = new AtomicLayer { Kind = AtomicPrimitiveKind.ModalBody, FreqStartHz = 700f, DecayMs = 45f };
        float[] baseline = RenderLayer(modal);
        modal.Q = 1.4f;
        Check(baseline.SequenceEqual(RenderLayer(modal)), "ModalBody unity Q should retain default output");
        modal.Q = 0.5f;
        var lowQ = RenderLayer(modal);
        modal.Q = 16f;
        var highQ = RenderLayer(modal);
        Check(Peak(highQ, 0.22f, 0.27f) > 5f * Peak(lowQ, 0.22f, 0.27f), "ModalBody high Q should ring longer");

        var click = new AtomicLayer { Kind = AtomicPrimitiveKind.HardClick, AttackMs = 0.5f, DecayMs = 0.6f };
        var clickWithAttack = RenderLayer(click);
        click.DecayMs = 4f;
        Check(clickWithAttack.SequenceEqual(RenderLayer(click)), "HardClick AttackMs must take precedence");
        click.AttackMs = -1f;
        var inferredAttack = RenderLayer(click);
        click.DecayMs = 1f;
        Check(!inferredAttack.SequenceEqual(RenderLayer(click)), "HardClick DecayMs should affect fallback contact time");

        var impact = new AtomicLayer
        {
            Kind = AtomicPrimitiveKind.MaterialImpact, ShapeA = ShapeKind.Box, ShapeB = ShapeKind.Box,
            SizeAMm = 120f, SizeBMm = 400f, MaterialA = MaterialId.HardwoodOak, MaterialB = MaterialId.Steel
        };
        var solid = RenderLayer(impact);
        impact.WallThicknessAMm = 2f;
        var thinA = RenderLayer(impact);
        impact.WallThicknessAMm = -1f;
        impact.WallThicknessBMm = 2f;
        var thinB = RenderLayer(impact);
        impact.WallThicknessAMm = 2f;
        var thinBoth = RenderLayer(impact);
        Check(!solid.SequenceEqual(thinA) && !solid.SequenceEqual(thinB) &&
            !thinBoth.SequenceEqual(thinA) && !thinBoth.SequenceEqual(thinB),
            "independent explicit A and B thickness must both affect impact");
        impact.WallThicknessAMm = -1f;
        impact.WallThicknessMm = 20f;
        Check(thinB.SequenceEqual(RenderLayer(impact)), "explicit B must override legacy wall field without inferring A");

        var shellLatch = new AtomicLayer
        {
            Kind = AtomicPrimitiveKind.MechLatch, ShapeA = ShapeKind.Box, ShapeB = ShapeKind.Box,
            MaterialA = MaterialId.Steel, MaterialB = MaterialId.Steel,
            SizeAMm = 40f, SizeBMm = 190f, WallThicknessBMm = 4f,
            SpeedMs = 8f, Hardness = 0.9f, Resonance = 0.85f, NormalLoad = 0.25f
        };
        var latchFree = RenderLayer(shellLatch);
        shellLatch.SupportDecayMs = 20f;
        var latchDamped = RenderLayer(shellLatch);
        float latchFreeTail = Peak(latchFree, 0.16f, 0.35f);
        float latchDampedTail = Peak(latchDamped, 0.16f, 0.35f);
        Check(latchDampedTail < 0.08f * latchFreeTail,
            $"MechLatch SupportDecayMs must damp thin-shell and striker modal tails by T60 (free={latchFreeTail:F6}, damped={latchDampedTail:F6})");
        Check(Peak(latchDamped, 0f, 0.005f) <= 1.05f * Peak(latchFree, 0f, 0.005f),
            $"MechLatch SupportDecayMs must not inflate initial attack peak (free={Peak(latchFree, 0f, 0.005f):F6}, damped={Peak(latchDamped, 0f, 0.005f):F6})");

        var largeShellImpact = new AtomicLayer
        {
            Kind = AtomicPrimitiveKind.MaterialImpact, ShapeA = ShapeKind.Box, ShapeB = ShapeKind.Box,
            MaterialA = MaterialId.Steel, MaterialB = MaterialId.Steel,
            SizeAMm = 120f, SizeBMm = 400f, WallThicknessAMm = 4f, WallThicknessBMm = 2f,
            SpeedMs = 6f, Hardness = 0.9f, Resonance = 0.85f, NormalLoad = 0.25f
        };
        var largeFree = RenderLayer(largeShellImpact);
        largeShellImpact.SupportDecayMs = 15f;
        var largeDamped = RenderLayer(largeShellImpact);
        float largeFreeTail = Peak(largeFree, 0.16f, 0.35f);
        float largeDampedTail = Peak(largeDamped, 0.16f, 0.35f);
        Check(largeDampedTail < 0.08f * largeFreeTail,
            $"MaterialImpact SupportDecayMs must damp large thin-shell FDN and modal tails (free={largeFreeTail:F6}, damped={largeDampedTail:F6})");
        Check(Peak(largeDamped, 0f, 0.005f) <= 1.05f * Peak(largeFree, 0f, 0.005f),
            $"MaterialImpact SupportDecayMs must not inflate initial attack peak (free={Peak(largeFree, 0f, 0.005f):F6}, damped={Peak(largeDamped, 0f, 0.005f):F6})");
        Console.WriteLine("Mechanism checks passed.");
    }

    private static AtomicRecipe Slider(params (float t, float x)[] points)
    {
        var profile = new MechanismMotionRecipe();
        foreach (var point in points) profile.Keyframes.Add(new SliderKeyframe(point.t, point.x));
        profile.Friction.MaterialA = MaterialId.HardwoodOak;
        profile.Friction.MaterialB = MaterialId.HollowWoodBox;
        profile.EndContact.MaterialA = MaterialId.HardwoodOak;
        profile.EndContact.MaterialB = MaterialId.HollowWoodBox;
        return new AtomicRecipe { SampleRate = SampleRate, Channels = 1, ListenerDistanceM = 0f, SliderMotion = profile };
    }

    private static float[] Render(AtomicRecipe recipe)
    {
        var result = new float[(int)Math.Ceiling(AtomicRecipeSynthesizer.EstimateDurationSec(recipe) * SampleRate)];
        AtomicRecipeSynthesizer.Synthesize(result, 1, SampleRate, recipe);
        Check(result.All(float.IsFinite), "audio must be finite");
        return result;
    }

    private static float[] RenderLayer(AtomicLayer layer)
    {
        var recipe = new AtomicRecipe { DurationSec = 1f, ListenerDistanceM = 0f };
        recipe.Layers.Add(layer);
        return Render(recipe);
    }

    private static float Peak(float[] samples, float startSec, float endSec)
    {
        float max = 0f;
        int end = Math.Min(samples.Length, (int)(endSec * SampleRate));
        for (int i = (int)(startSec * SampleRate); i < end; i++) max = Math.Max(max, Math.Abs(samples[i]));
        return max;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
