using PhysSE.Core;
using static InverseAuditFixtures;

internal static class InverseStep3UnitChecks
{
    public static void Run()
    {
        var failures = new List<Exception>();
        foreach (var check in new Action[] { Geometry, Validation, SnapArguments, SnapSensitivity,
                     ImplicitFloor, StalledClosure, LiquidRolling })
        {
            try { check(); }
            catch (Exception error) { failures.Add(new InvalidOperationException(check.Method.Name, error)); }
        }
        if (failures.Count > 0) throw new AggregateException(failures);
    }

    private static void Require(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
    }

    private static void Reject<T>(Action action, string label) where T : ArgumentException
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException(label + ": expected " + typeof(T).Name);
    }

    private static void Geometry()
    {
        var mat = MaterialLibrary.Get(MaterialId.Steel);
        foreach (var (shape, factor) in new[] { (ShapeKind.Cylinder, MathF.PI / 4f),
                     (ShapeKind.Sphere, MathF.PI / 6f), (ShapeKind.Box, 1f) })
        {
            var p = new InversePartSpec { Shape = shape, DimensionsM = new Vec3(1f, 1f, 1f) };
            var solid = InversePartGeometry.Compute(p, mat);
            Require(solid.Regime == InverseThicknessRegime.Solid && !solid.IsHollow, shape + "/solid");
            Require(solid.SolidVolumeM3 == factor && solid.MaterialVolumeM3 == factor,
                shape + "/exact volume factor");
            Require(solid.MassKg == mat.DensityKgM3 * factor, shape + "/solid mass");
            float previousWall = 0f, previousMass = 0f;
            foreach (float wall in new[] { 0.00001f, 0.0001f, 0.0002f })
            {
                p.WallThicknessM = wall;
                var thin = InversePartGeometry.Compute(p, mat);
                Require(thin.Regime == InverseThicknessRegime.ThinFilm && !thin.WasThicknessClamped,
                    shape + "/thin film " + wall);
                Require(thin.EffectiveWallM == wall && thin.EffectiveWallM > previousWall
                    && thin.MassKg > previousMass, shape + "/distinct film thickness and mass");
                previousWall = thin.EffectiveWallM; previousMass = thin.MassKg;
            }
            foreach (float wall in new[] { 0.000001f, 0.9f })
            {
                p.WallThicknessM = wall;
                var clamped = InversePartGeometry.Compute(p, mat);
                Require(clamped.WasThicknessClamped && clamped.MaterialVolumeM3 <= clamped.SolidVolumeM3,
                    shape + "/clamped volume " + wall);
            }
            if (shape == ShapeKind.Sphere) continue;
            p.WallThicknessM = 0.01f; p.OpenFaces = 6;
            var empty = InversePartGeometry.Compute(p, mat);
            Require(!empty.IsHollow && empty.CavityVolumeM3 == 0f && empty.ClosedWallAreaM2 == 0f
                && empty.MassKg <= 1e-4f, shape + "/all faces open");
        }
        var thick = InversePartGeometry.Compute(new InversePartSpec { Shape = ShapeKind.Cylinder,
            DimensionsM = new Vec3(0.10f, 0.13f, 0.10f), WallThicknessM = 0.04f, OpenFaces = 1 }, mat);
        Require(thick.IsHollow && thick.MaterialVolumeM3 <= thick.SolidVolumeM3,
            "thick hollow cylinder volume");
    }

    private static void Validation()
    {
        Reject<ArgumentException>(() => InverseSceneValidator.Validate(null!), "null spec");
        var empty = CreateBaseScene(); empty.Parts.Clear();
        Reject<ArgumentException>(() => InverseSceneValidator.Validate(empty), "empty Parts");
        foreach (bool drop in new[] { true, false })
        {
            var s = CreateBaseScene();
            s.FluidInteractions.Add(new InverseFluidInteractionSpec { FluidPartId = "w",
                ImpactorPartId = "", DropHeightM = drop ? 0.1f : 0f, ImpactSpeedMs = drop ? 0f : 1f });
            Reject<ArgumentException>(() => InverseSceneValidator.Validate(s), "H18/missing impactor " + drop);
        }
        var thin = CreateBaseScene(); thin.Parts[0].WallThicknessM = 0.000001f;
        Reject<ArgumentException>(() => InverseSceneValidator.Validate(thin), "below minimum thickness");
        var pour = BuildPour(9e-5f, Vec3.Zero, true);
        pour.FluidInteractions[0].ImpactorPartId = "";
        pour.FluidInteractions[0].DropHeightM = 0f;
        pour.FluidInteractions[0].ImpactSpeedMs = 0f;
        InverseSceneValidator.Validate(pour);
    }

    private static float Snap(float[] args) => WarpDistilledPhysics.ComputeSheetSnapPulseWidthSec(
        args[0], args[1], args[2], args[3], args[4]);

    private static void SnapArguments()
    {
        var failures = new List<Exception>();
        for (int index = 0; index < 5; index++)
        foreach (float invalid in new[] { 0f, -1f, float.NaN })
        {
            var args = new[] { 0.5f, 0.01f, 62500000f, 1000f, 2f };
            args[index] = invalid;
            try { Reject<ArgumentOutOfRangeException>(() => Snap(args), $"snap argument {index}={invalid}"); }
            catch (Exception error) { failures.Add(error); }
        }
        if (failures.Count > 0) throw new AggregateException(failures);
    }

    private static void SnapSensitivity()
    {
        // c = 250 m/s: both omega*L/c values (0.004 and 0.08) are below 0.1.
        float slow = Snap(new[] { 0.5f, 0.01f, 62500000f, 1000f, 2f });
        float fast = Snap(new[] { 0.5f, 0.01f, 62500000f, 1000f, 40f });
        Require(float.IsFinite(slow) && float.IsFinite(fast) && slow > 0f && fast > 0f
            && slow != fast, "M10/angular speed sensitivity below omega*L/c=0.1");
    }

    private static void Note(InverseSceneSpec scene, string label, params string[] words)
    {
        var diagnostics = PhysSEEngine.RenderInverse(scene).InverseDiagnostics;
        Require(diagnostics != null && diagnostics.Notes.Any(note => words.All(word =>
            note.Contains(word, StringComparison.OrdinalIgnoreCase))), label);
    }

    private static void ImplicitFloor()
    {
        var s = BuildHit(); s.FreeImpacts[0].TargetPartId = ""; s.Room.EnableFloor = false;
        Note(s, "M02/M05/implicit floor note", "implicit", "floor");
    }

    private static void StalledClosure()
    {
        var s = BuildFutureCavity(); s.FreeImpacts.Clear();
        var hinge = s.HingedClosures[0]; hinge.StartTimeSec = 0f;
        hinge.AppliedClosingTorqueNm = 0f; hinge.GravityMps2 = 0f;
        hinge.InitialAngularSpeedRadSec = 0f; hinge.InitialAngleRad = 0.4f;
        hinge.HingeFrictionPreloadN = 5f;
        Note(s, "M06/hinged stall note", "stall");
    }

    private static void LiquidRolling()
    {
        var s = CreateBaseScene(); s.Parts.Single(p => p.Id == "a").Material = MaterialId.Water;
        s.Rolling.Add(new InverseRollingSpec { MovingPartId = "a", SurfacePartId = "b" });
        Note(s, "H13/liquid rolling note", "liquid", "rolling");
    }
}
