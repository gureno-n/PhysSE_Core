using PhysSE.Core;
using static InverseAuditFixtures;

internal static class InverseSeedStabilityChecks
{
    private enum Family { Impact, Slide, Ratchet, Thread, Sheet, Pour, Air, Fire, Shatter }

    public static void Run()
    {
        var failures = new List<string>();
        foreach (var family in Enum.GetValues<Family>())
        {
            Check(failures, $"{family}/outside Insert(0)", () =>
            {
                var scene = Scene(family, 1f);
                Equal(Render(scene), Render(WithEvent(scene, family, 2.5f, true)));
            });
            Check(failures, $"{family}/repeat", () =>
            {
                var scene = Scene(family, 1f);
                Equal(Render(scene), Render(scene));
            });
            Check(failures, $"{family}/Seed 2026 -> 2027", () =>
            {
                var scene = Scene(family, 1f);
                var changed = scene.Clone(); changed.Seed = 2027;
                double diff = MaxAbsDiff(Render(scene), Render(changed));
                Require(double.IsFinite(diff) && diff > 0, $"MaxAbsDiff={diff:R}, expected > 0");
            });
        }
        foreach (var family in new[] { Family.Impact, Family.Ratchet, Family.Sheet, Family.Pour })
            Check(failures, $"{family}/inside Insert(0) vs Add", () =>
            {
                var scene = Scene(family, 1.2f);
                Equal(Render(WithEvent(scene, family, 0.70f, true)),
                    Render(WithEvent(scene, family, 0.70f, false)));
            });
        foreach (var family in new[] { Family.Impact, Family.Slide, Family.Sheet, Family.Air, Family.Fire })
            foreach (float end in new[] { 0.45f, 0.65f })
                Check(failures, $"{family}/existing window [0,{end:F2})", () =>
                {
                    var scene = Scene(family, 1.2f);
                    Equal(Prefix(scene, end), Prefix(WithEvent(scene, family, 0.70f, true), end));
                });
        Check(failures, "Shatter/fracture and debris exercised", () =>
        {
            var plan = PhysSEEngine.CompileInverse(Scene(Family.Shatter, 1f));
            Require(plan.Fractures.Count > 0, "No brittle fracture was compiled.");
            Require(plan.Fractures.Any(f => f.DebrisDrops.Count > 0 || f.DebrisRolls.Count > 0),
                "PopulateFractureDebris produced no debris.");
        });
        if (failures.Count > 0)
            throw new InvalidOperationException("L02 seed stability failures:\n" + string.Join("\n", failures));
    }

    private static void Check(List<string> failures, string name, Action action)
    {
        try { action(); }
        catch (Exception e) { failures.Add($"{name}: {e.GetType().Name}: {e.Message}"); }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Equal(float[] a, float[] b)
    {
        double diff = MaxAbsDiff(a, b);
        Require(diff == 0, $"MaxAbsDiff={diff:R}, expected 0");
    }

    private static float[] Render(InverseSceneSpec scene)
    {
        var samples = PhysSEEngine.RenderInverse(scene).Samples;
        Require(samples.Length > 0 && samples.All(float.IsFinite), "Empty or non-finite PCM.");
        Require(samples.Any(x => x != 0f), "Silent fixture cannot exercise seed stability.");
        return samples;
    }

    private static float[] Prefix(InverseSceneSpec scene, float end)
    {
        var result = PhysSEEngine.RenderInverse(scene);
        int count = (int)Math.Round(end * result.SampleRate) * result.Channels;
        Require(count > 0 && count <= result.Samples.Length, "Invalid PCM window.");
        var samples = result.Samples.Take(count).ToArray();
        Require(samples.All(float.IsFinite) && samples.Any(x => x != 0f), "Invalid or silent window.");
        return samples;
    }

    private static InverseSceneSpec Scene(Family family, float duration)
    {
        var scene = family switch
        {
            Family.Impact => BuildHit(),
            Family.Pour => BuildPour(9e-5f, new Vec3(0.1f, 0.8f, 0f), true),
            Family.Shatter => InverseAcousticsChecks.BuildGlassVesselDropShatter(),
            _ => CreateBaseScene("seed_stability")
        };
        scene.Seed = 2026; scene.DurationSec = duration;
        scene.Export.AutoNormalize = false; scene.Export.TrimSilence = false;
        scene.Room.EnableReverb = false;
        ConfigureEvent(scene, family, 0.05f);
        return scene;
    }

    // Keep the same physical parts; the different start time identifies the unrelated event.
    // Continuous drives end at 0.25s. The 0.65s window also permits impact decay tails.
    private static void ConfigureEvent(InverseSceneSpec s, Family family, float start)
    {
        switch (family)
        {
            case Family.Impact:
                s.FreeImpacts[0].StartTimeSec = start;
                s.FreeImpacts[0].MaxBounces = 3;
                break;
            case Family.Shatter:
                s.FreeImpacts[0].StartTimeSec = start;
                break;
            case Family.Pour:
                s.FluidInteractions[0].StartTimeSec = start;
                s.FluidInteractions[0].DurationSec = 0.20f;
                break;
            case Family.Slide:
                s.LinearSlides.Add(new InverseLinearSlideSpec { MovingPartId = "a", GuidePartId = "b",
                    StartTimeSec = start, SlideDurationSec = 0.20f, StrokeLengthM = 0.06f,
                    RailClearanceM = 0.0012f });
                break;
            case Family.Ratchet:
                s.RotaryRatchets.Add(new InverseRotaryRatchetSpec { RotorPartId = "a", PawlOrStatorPartId = "b",
                    StartTimeSec = start, DetentCountPerRev = 24, TotalRotationRad = 1.5708f,
                    InitialAngularSpeedRadSec = 10f, EndAngularSpeedRadSec = 10f, Regularity = 0.8f });
                break;
            case Family.Thread:
                s.ThreadedRotations.Add(new InverseThreadedRotationSpec { RotatingPartId = "a", MatingPartId = "b",
                    StartTimeSec = start, TurnStrokes = 3, TotalRotationRad = 6.2832f,
                    MeanAngularSpeedRadSec = 32f });
                break;
            case Family.Sheet:
                s.SheetDeformations.Add(new InverseSheetDeformationSpec { SheetPartId = "b",
                    StartTimeSec = start, DurationSec = 0.20f, BucklingSnapCount = 4 });
                break;
            case Family.Air:
                s.Airflows.Add(new InverseAirflowSpec { ObstaclePartId = "b", StartTimeSec = start,
                    DurationSec = 0.20f, FlowSpeedStartMs = 8f, FlowSpeedEndMs = 10f });
                break;
            case Family.Fire:
                s.Combustion.Add(new InverseCombustionSpec { StartTimeSec = start,
                    DurationSec = 0.20f, HeatReleaseRateW = 800f });
                break;
        }
    }

    private static InverseSceneSpec WithEvent(InverseSceneSpec scene, Family family, float start, bool first)
    {
        var copy = scene.Clone();
        var donor = Scene(family, scene.DurationSec);
        // Set time on a fresh fixture, avoiding any mutation of the original scene.
        switch (family)
        {
            case Family.Impact: case Family.Shatter:
                donor.FreeImpacts[0].StartTimeSec = start;
                Insert(copy.FreeImpacts, donor.FreeImpacts[0], first); break;
            case Family.Slide:
                donor.LinearSlides[0].StartTimeSec = start;
                Insert(copy.LinearSlides, donor.LinearSlides[0], first); break;
            case Family.Ratchet:
                donor.RotaryRatchets[0].StartTimeSec = start;
                Insert(copy.RotaryRatchets, donor.RotaryRatchets[0], first); break;
            case Family.Thread:
                donor.ThreadedRotations[0].StartTimeSec = start;
                Insert(copy.ThreadedRotations, donor.ThreadedRotations[0], first); break;
            case Family.Sheet:
                donor.SheetDeformations[0].StartTimeSec = start;
                Insert(copy.SheetDeformations, donor.SheetDeformations[0], first); break;
            case Family.Pour:
                donor.FluidInteractions[0].StartTimeSec = start;
                Insert(copy.FluidInteractions, donor.FluidInteractions[0], first); break;
            case Family.Air:
                donor.Airflows[0].StartTimeSec = start;
                Insert(copy.Airflows, donor.Airflows[0], first); break;
            case Family.Fire:
                donor.Combustion[0].StartTimeSec = start;
                Insert(copy.Combustion, donor.Combustion[0], first); break;
        }
        return copy;
    }

    private static void Insert<T>(List<T> events, T item, bool first)
    {
        if (first) events.Insert(0, item);
        else events.Add(item);
    }
}
