using System.Collections;
using System.Globalization;
using System.Reflection;
using PhysSE.Core;

internal enum RegressionExpectation { AudioDiff, HeaderOrMetaDiff, DiagnosticNote, Silent, Reject }
internal sealed record RegressionPair(string Id, string Group, Func<InverseSceneSpec> BaseScene,
    Action<InverseSceneSpec> Mutate, RegressionExpectation Expectation, string? ExpectedNoteKeyword = null);

internal static class InverseRegressionCases
{
    public static readonly string[] AllGroups = ["scene", "parts", "support", "linearSlides", "hingedClosures", "camSnaps",
        "freeImpacts", "rolling", "rotaryRatchets", "threadedRotations", "elasticReleases", "sheetDeformations",
        "fluidInteractions", "airflows", "combustion", "microphone", "room", "export"];

    // Each table cell is an independent sensitivity probe. Triplets share a representative;
    // Expand also exposes each probe so one responsive field cannot mask another inert field.
    private static readonly (string Group, string Changes)[] AudioTable =
    [
        ("scene", "Seed=2027"),
        ("parts", "Material=BrassBell|Shape=Box|DimensionsM=.08,.09,.07|WallThicknessM=.0002|BottomWallThicknessM=.0003|OpenFaces=0|PositionM=.7,.8,.2|SurfaceRoughness=.9|MacroUnevenness=.8|GeometricToleranceM=.003"),
        ("support", "Kind=Free|SupportMaterial=Steel|SupportThicknessM=.005|ParentPartId=c|JointPreloadN=60|ContactAreaRatio=.1"),
        ("linearSlides", "MovingPartId=c|GuidePartId=c|StopTargetPartId=c|StartTimeSec=.15|TravelDistanceM=.08|SlideDurationSec=.25|PeakSpeedMs=1.2|ExternalNormalLoadN=20|RailClearanceM=.004"),
        ("hingedClosures", "InitialAngleRad=.7|AppliedClosingTorqueNm=.6|HingeFrictionPreloadN=8|RimInterferenceDepthM=0|RimInterferenceHeightM=.030|FinalOpenApertureRatio=.4"),
        ("camSnaps", "HostEnclosurePartId=b|CamTravelM=.025|InterferenceHeightM=.004|SpringStiffnessNPerM=800|ActuationSpeedMs=.35|PreloadForceN=12"),
        ("freeImpacts", "DropHeightM=.12|InitialVelocityMs=.7,0,0|InitialVelocityMs=0,-.7,0|GravityMps2=4|AngularSpeedRadSec=30|AllowBrittleFracture=true|MaxBounces=3"),
        ("rolling", "InitialSpeedMs=1.2|TravelDirection=0,0,1|SurfaceSlopeDeg=10|SpinTiltRad=.4"),
        ("rotaryRatchets", "HostEnclosurePartId=b|DetentCountPerRev=12|TotalRotationRad=3|InitialAngularSpeedRadSec=7|DriveTorqueNm=.3|DetentDepthM=.003|ShaftFrictionPreloadN=5|Regularity=.3"),
        ("threadedRotations", "HostEnclosurePartId=b|ThreadPitchM=.003|MeanAngularSpeedRadSec=25|TurnStrokes=4|AxialPreloadEndN=40|ThreadClearanceM=.0006|SeatAtEnd=false"),
        ("elasticReleases", "HostEnclosurePartId=b|DeflectionM=.012|StiffnessNPerM=900|PreloadForceN=8|LoadDurationSec=.12|SpringRingRatio=.8"),
        ("sheetDeformations", "ContactPartId=c|ThicknessM=.0002|BendingModulusGpa=1|InPlaneTensionNPerM=50|BendAngleRad=2|BucklingSnapCount=5|SlidingSpeedMs=.7|TearingSpeedMs=.8|CycleCount=3"),
        ("fluidInteractions", "ContainerPartId=b|VolumeFlowRateM3PerSec=.0003|JetDiameterM=.014|JetDropHeightM=.4|InitialFillRatio=.6|DropHeightM=.12|ImpactSpeedMs=.25|SurfaceBreakupRatio=.8|EntryPositionM=.3,.8,.1"),
        ("airflows", "ObstaclePartId=b|CavityPartId=b|FlowSpeedStartMs=18|ApertureDiameterM=.03|TurbulenceIntensity=.9|GustIntensity=.9|PorousElementDensity=.8|FlowDirection=0,1,0|StartPositionM=.5,1,.2"),
        ("combustion", "SourcePartId=b|EnclosurePartId=b|HeatReleaseRateW=1500|ReleaseEnergyJ=3|OverpressurePa=200|ExpansionSpeedMs=120|PulseRateStartHz=30|Regularity=.9|TurbulenceIntensity=.9|PositionM=.5,.8,.1"),
        ("microphone", "Position=.6,1,-.2|YawDeg=60|PitchDeg=45|StereoWidth=.2"),
        ("room", "Dimensions=7,4,6|Absorption=.8|EnableReverb=false|EnableFloor=false|FloorMaterial=Steel|FloorHardness=.1|FloorRoughness=.9"),
        ("export", "AutoNormalize=true|TargetPeakDb=-12|OutputGainDb=-9")
    ];

    public static RegressionPair[] BuildPairs()
    {
        var probes = BuildProbes(); var result = new List<RegressionPair>();
        foreach (var group in probes.GroupBy(p => (p.Group, p.Expectation)))
        foreach (var chunk in group.Chunk(group.Key.Expectation == RegressionExpectation.AudioDiff ? 3 : 1))
        {
            var first = chunk[0];
            // Bases may differ (normalization and splash probes). The first probe is the
            // representative; Expand runs every remaining probe with its own baseline.
            result.Add(first with { Id = string.Join(";", chunk.Select(p => p.Id)),
                Mutate = first.Mutate });
        }
        return result.ToArray();
    }

    public static IEnumerable<RegressionPair> Expand(RegressionPair pair)
    {
        var ids = pair.Id.Split(';').ToHashSet(StringComparer.Ordinal);
        return BuildProbes().Where(p => ids.Contains(p.Id));
    }

    private static RegressionPair[] BuildProbes()
    {
        var list = new List<RegressionPair>();
        void Add(string g, string id, Action<InverseSceneSpec> change, RegressionExpectation e,
            string? note = null, Func<InverseSceneSpec>? basis = null)
            => list.Add(new(g + "/" + id, g, basis ?? (() => Scene(g)), change, e, note));
        foreach (var (g, changes) in AudioTable)
        {
            int i = 0;
            foreach (string cell in changes.Split('|'))
            {
                string[] kv = cell.Split('='); string field = kv[0]; string value = kv[1];
                Func<InverseSceneSpec> basis = () => Scene(g);
                // Match each probe to the contact or excitation that uses the field.
                if (g == "parts" && field == "MacroUnevenness") basis = () => Scene("rolling");
                if (g == "parts" && field == "GeometricToleranceM") basis = () => Scene("hingedClosures");
                if (g == "support" && field is "ParentPartId" or "JointPreloadN")
                    basis = () => { var s = Scene(g); var x = s.Parts[1].Support; x.Kind = InverseSupportKind.FastenedToParent; x.ParentPartId = ""; x.JointPreloadN = 2; return s; };
                if (g == "freeImpacts" && field == "AllowBrittleFracture")
                    basis = () => { var s = Scene(g); s.FreeImpacts[0].DropHeightM = 1f; return s; };
                if (g == "combustion" && field == "ExpansionSpeedMs")
                    basis = () => { var s = Scene(g); var x = s.Combustion[0]; x.OverpressurePa = 500; x.HeatReleaseRateW = 0; x.ExpansionSpeedMs = 15; return s; };
                if (g == "room" && field is "FloorMaterial" or "FloorHardness")
                    basis = () => { var s = Scene(g); s.FreeImpacts[0].TargetPartId = ""; return s; };
                if (g == "room" && field == "FloorRoughness")
                    basis = () => { var s = Scene("rolling"); s.Rolling[0].SurfacePartId = ""; s.Room.EnableFloor = true; return s; };
                if (g == "export" && field == "TargetPeakDb") basis = () => { var s = Scene(g); s.Export.AutoNormalize = true; return s; };
                if (g == "fluidInteractions" && field is "DropHeightM" or "ImpactSpeedMs" or "SurfaceBreakupRatio")
                    basis = () => Splash();
                if (g == "fluidInteractions" && field == "DropHeightM")
                    basis = () => { var s = Splash(); s.FluidInteractions[0].ImpactSpeedMs = 0; s.FluidInteractions[0].DropHeightM = .02f; return s; };
                Add(g, $"{i++}:{field}", s => Set(Target(s, g), field, value), RegressionExpectation.AudioDiff, basis: basis);
            }
        }
        foreach (var (g, field, value) in new[] { ("scene", "Name", "renamed"), ("scene", "DurationSec", ".65"),
            ("export", "SampleRate", "44100"), ("export", "BitDepth", "Pcm24"),
            ("export", "UsagePreset", "VRChatSpatialMonoDry"), ("export", "TrimSilence", "true") })
            Add(g, field, s => Set(Target(s, g), field, value), RegressionExpectation.HeaderOrMetaDiff);
        Add("linearSlides", "static", s => { var x = s.LinearSlides[0]; x.PeakSpeedMs = x.InitialSpeedMs = x.TerminalSpeedMs = 0; }, RegressionExpectation.Silent);
        Add("hingedClosures", "stall", s => { var x = s.HingedClosures[0]; x.GravityMps2 = x.AppliedClosingTorqueNm = x.InitialAngularSpeedRadSec = 0; }, RegressionExpectation.DiagnosticNote, "stall");
        Add("freeImpacts", "separating", s => { var x = s.FreeImpacts[0]; x.DropHeightM = 0; x.InitialVelocityMs = new Vec3(0, 5, 0); }, RegressionExpectation.Silent);
        Add("rolling", "liquid", s => s.Parts[0].Material = MaterialId.Water, RegressionExpectation.DiagnosticNote, "liquid");
        Add("rotaryRatchets", "zero", s => { var x = s.RotaryRatchets[0]; x.TotalRotationRad = x.InitialAngularSpeedRadSec = x.EndAngularSpeedRadSec = x.DriveTorqueNm = 0; }, RegressionExpectation.Silent);
        Add("elasticReleases", "zero", s => s.ElasticReleases[0].DeflectionM = 0, RegressionExpectation.Silent);
        Add("sheetDeformations", "zero", s => { var x = s.SheetDeformations[0]; x.BendAngleRad = x.BendingAngularSpeedRadSec = x.CurvatureChangePerM = x.SlidingSpeedMs = x.TearingSpeedMs = x.TensileStressMpa = 0; x.BucklingSnapCount = 0; }, RegressionExpectation.Silent);
        Add("fluidInteractions", "overflow", s => s.FluidInteractions[0].VolumeFlowRateM3PerSec = .1f, RegressionExpectation.DiagnosticNote, "exceeded");
        Add("fluidInteractions", "nonwater", s => { s.FluidInteractions[0].FluidPartId = "w"; s.Parts[3].Material = MaterialId.Steel; }, RegressionExpectation.DiagnosticNote, "water");
        Add("fluidInteractions", "missingImpactor", s => s.FluidInteractions[0].ImpactorPartId = "", RegressionExpectation.Reject, basis: Splash);
        Add("airflows", "zero", s => { s.Airflows[0].FlowSpeedStartMs = s.Airflows[0].FlowSpeedEndMs = 0; }, RegressionExpectation.Silent);
        Add("combustion", "zero", s => { var x = s.Combustion[0]; x.HeatReleaseRateW = x.ReleaseEnergyJ = x.OverpressurePa = x.ExpansionSpeedMs = 0; }, RegressionExpectation.Silent);
        Add("room", "implicit", s => { s.Room.EnableFloor = false; s.FreeImpacts[0].TargetPartId = ""; }, RegressionExpectation.DiagnosticNote, "implicit");
        return list.ToArray();
    }

    private static object Target(InverseSceneSpec s, string group) => group switch
    {
        "scene" => s, "parts" => s.Parts[0], "support" => s.Parts[1].Support,
        "microphone" => s.Microphone, "room" => s.Room, "export" => s.Export,
        _ => ((IList)typeof(InverseSceneSpec).GetField(char.ToUpperInvariant(group[0]) + group[1..])!.GetValue(s)!)[0]!
    };

    private static void Set(object target, string name, string value)
    {
        FieldInfo f = target.GetType().GetField(name) ?? throw new ArgumentException(name);
        Type t = Nullable.GetUnderlyingType(f.FieldType) ?? f.FieldType;
        object v = t == typeof(Vec3) ? Vector(value) : t.IsEnum ? Enum.Parse(t, value)
            : Convert.ChangeType(value, t, CultureInfo.InvariantCulture);
        f.SetValue(target, v);
    }
    private static Vec3 Vector(string text)
    { var v = text.Split(',').Select(x => float.Parse(x, CultureInfo.InvariantCulture)).ToArray(); return new(v[0], v[1], v[2]); }

    private static InverseSceneSpec Splash()
    {
        var s = Scene("fluidInteractions"); s.FluidInteractions.Clear();
        s.FluidInteractions.Add(new() { FluidPartId = "w", ImpactorPartId = "a", ImpactSpeedMs = .05f, SurfaceBreakupRatio = .2f }); return s;
    }

    private static InverseSceneSpec Scene(string group)
    {
        if (group == "hingedClosures")
        {
            var hinged = InverseAcousticsChecks.BuildPlasticSnapBoxClose();
            hinged.Export.AutoNormalize = false; hinged.Export.SampleRate = 22050; hinged.Room.EnableReverb = false;
            hinged.HingedClosures[0].RimInterferenceHeightM = .006f; return hinged;
        }
        var s = InverseAuditFixtures.CreateBaseScene("matrix_" + group, 1.2f);
        s.Export.SampleRate = 22050; s.Export.OutputGainDb = -12;
        // A thin glass vessel excites shell, support, fracture and spatial parameters.
        s.Parts[0].Material = MaterialId.Glass; s.Parts[0].Shape = ShapeKind.Cylinder;
        s.Parts[0].DimensionsM = new Vec3(.08f, .10f, .08f); s.Parts[0].WallThicknessM = .0001f; s.Parts[0].OpenFaces = 1;
        s.Parts[0].Support.Kind = InverseSupportKind.RestingOnSurface;
        s.Parts[0].Support.ParentPartId = "b"; s.Parts[0].Support.JointPreloadN = 2;
        s.Parts[1].WallThicknessM = .002f; s.Parts[1].OpenFaces = 1;
        if (group == "support")
        {
            s.Parts[1].WallThicknessM = 0f; s.Parts[1].OpenFaces = 0;
            s.Parts[1].Support.ContactAreaRatio = 0.95f;
        }
        switch (group)
        {
            case "linearSlides": s.LinearSlides.Add(new() { MovingPartId = "a", GuidePartId = "b", StopTargetPartId = "b" }); break;
            case "camSnaps": s.CamSnaps.Add(new() { ActuatorPartId = "a", CatchPartId = "b", HostEnclosurePartId = "c" }); break;
            case "rolling": s.Parts[0].DimensionsM = new Vec3(.06f, .002f, .06f); s.Parts[0].WallThicknessM = 0f; s.Rolling.Add(new() { MovingPartId = "a", SurfacePartId = "b", MaxDurationSec = .8f }); break;
            case "rotaryRatchets": s.RotaryRatchets.Add(new() { RotorPartId = "a", PawlOrStatorPartId = "b", HostEnclosurePartId = "c" }); break;
            case "threadedRotations": s.ThreadedRotations.Add(new() { RotatingPartId = "a", MatingPartId = "b", HostEnclosurePartId = "c", TotalRotationRad = 5 }); break;
            case "elasticReleases": s.ElasticReleases.Add(new() { ElasticPartId = "a", StopPartId = "b", HostEnclosurePartId = "c" }); break;
            case "sheetDeformations": s.SheetDeformations.Add(new() { SheetPartId = "a", ContactPartId = "b", ThicknessM = .0001f, BendAngleRad = 1, BendingAngularSpeedRadSec = 3, NormalContactForceN = 2 }); break;
            case "fluidInteractions": s.FluidInteractions.Add(new() { ContainerPartId = "c", VolumeFlowRateM3PerSec = .0001f, DurationSec = .8f }); break;
            case "airflows": s.Airflows.Add(new() { ObstaclePartId = "a", CavityPartId = "c", FlowSpeedStartMs = 8, FlowSpeedEndMs = 12, ApertureDiameterM = .015f, DurationSec = .8f }); break;
            case "combustion": s.Combustion.Add(new() { SourcePartId = "a", EnclosurePartId = "c", HeatReleaseRateW = 500, OverpressurePa = 1, DurationSec = .8f }); break;
            default: s.FreeImpacts.Add(new() { MovingPartId = "a", TargetPartId = "b", DropHeightM = .05f, MaxBounces = 1, AllowBrittleFracture = false, TransitionToRolling = false }); break;
        }
        if (group == "room") { s.Room.EnableReverb = true; s.Room.EnableFloor = true; }
        return s;
    }

    public static InverseSceneSpec[] BuildReloadScenes()
    {
        var scenes = AllGroups.Where(g => g is not ("scene" or "parts" or "support" or "microphone" or "export")).Select(Scene).ToList();
        var mic = Scene("microphone"); mic.Microphone.YawDeg = 35; mic.Microphone.PitchDeg = -25; scenes.Add(mic);
        var export = Scene("export"); export.DurationSec = .45f; export.Export.BitDepth = WavBitDepth.Pcm24;
        export.Export.UsagePreset = ExportUsagePreset.VRChatSpatialMonoDry; export.Export.OutputGainDb = -6; scenes.Add(export);
        return scenes.ToArray();
    }
}
