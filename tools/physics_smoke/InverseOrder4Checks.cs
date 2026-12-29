using PhysSE.Core;
using static InverseAuditFixtures;

internal static class InverseOrder4Checks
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

        Group("H06_NonClosingAndSpin", () =>
        {
            foreach (var (name, velocity) in new[] {
                ("hitx", new Vec3(1.2f, 0f, 0f)), ("hitup", new Vec3(0f, 1.2f, 0f)) })
            {
                Group($"H06/{name}", () =>
                {
                    var s = BuildHit(dropHeightM: 0f);
                    s.FreeImpacts[0].InitialVelocityMs = velocity;
                    s.FreeImpacts[0].TransitionToRolling = true;
                    var p = PhysSEEngine.CompileInverse(s);
                    Check($"H06/{name}/no normal impact", p.Impacts.Count == 0, $"Impacts={p.Impacts.Count}");
                    if (name == "hitx")
                        Check("H06/hitx/tangential route", p.Rolls.Count + p.Slides.Count > 0,
                            $"Rolls={p.Rolls.Count}, Slides={p.Slides.Count}");
                    else
                        Check("H06/hitup/silent", PhysSEEngine.RenderInverse(s).Samples.All(x => x == 0f),
                            "Upward velocity emitted audio.");
                });
            }
            var levels = new Dictionary<int, double>();
            foreach (int spin in new[] { 0, 10, 50 })
            {
                Group($"H06/spin={spin}", () =>
                {
                    var s = BuildHit(dropHeightM: 0f);
                    s.FreeImpacts[0].InitialVelocityMs = Vec3.Zero;
                    s.FreeImpacts[0].AngularSpeedRadSec = spin;
                    s.FreeImpacts[0].TransitionToRolling = true;
                    var p = PhysSEEngine.CompileInverse(s);
                    Check($"H06/spin={spin}/no impact", p.Impacts.Count == 0, $"Impacts={p.Impacts.Count}");
                    var samples = PhysSEEngine.RenderInverse(s).Samples;
                    levels[spin] = ComputeTotalRmsDb(samples);
                    if (spin == 0) Check("H06/spin=0/silent", samples.All(x => x == 0f), "Nonzero samples.");
                });
            }
            if (levels.ContainsKey(10) && levels.ContainsKey(50))
            {
                Check("H06/spin=10/audible", levels[10] > -140, $"RMS={levels[10]} dBFS");
                Check("H06/spin/monotonic", levels[50] > levels[10],
                    $"RMS50={levels[50]}, RMS10={levels[10]} dBFS");
            }
        });

        foreach (var material in new[] { MaterialId.Water, MaterialId.Steel })
            Group($"H07_LiquidFreeImpact/{material}", () =>
            {
                var s = BuildHit(dropHeightM: 0.25f);
                s.Parts[0].Material = material;
                s.Parts[0].Shape = ShapeKind.Sphere;
                s.Parts[0].DimensionsM = new Vec3(0.02f, 0.02f, 0.02f);
                s.FreeImpacts[0].TargetPartId = "w";
                var p = PhysSEEngine.CompileInverse(s);
                Check($"H07/{material}/no solid impact", p.Impacts.Count == 0, $"Impacts={p.Impacts.Count}");
                Check($"H07/{material}/fluid impact", p.FluidImpacts.Count >= 1, $"FluidImpacts={p.FluidImpacts.Count}");
                var r = PhysSEEngine.RenderInverse(s);
                double db = WavRms(r.Samples, r.Channels, r.SampleRate);
                Check($"H07/{material}/WAV audible", db > -100, $"WAV RMS={db} dBFS");
            });

        Group("H09_PerPartAsymmetry", () =>
        {
            var a = BuildHit();
            a.Parts[0].Material = MaterialId.HardwoodOak;
            a.Parts[1].Material = MaterialId.Steel;
            a.Parts[0].SurfaceRoughness = 0.1f;
            a.Parts[1].SurfaceRoughness = 0.2f;
            var b = a.Clone(); b.Parts[0].SurfaceRoughness = 0.9f;
            var pa = PhysSEEngine.CompileInverse(a).BuildCompanionAtomicRecipe();
            var pb = PhysSEEngine.CompileInverse(b).BuildCompanionAtomicRecipe();
            Check("H09/audio responds to A roughness", MaxAbsDiff(PhysSEEngine.RenderInverse(a).Samples,
                PhysSEEngine.RenderInverse(b).Samples) > 0, "Changing only A produced identical audio.");
            var la = pa.Layers.FirstOrDefault(x => x.Kind == AtomicPrimitiveKind.MaterialImpact);
            var lb = pb.Layers.FirstOrDefault(x => x.Kind == AtomicPrimitiveKind.MaterialImpact);
            Check("H09/companion preserves A roughness", la != null && lb != null && la.Roughness != lb.Roughness,
                $"Companion roughness={la?.Roughness}/{lb?.Roughness}; B remains 0.2.");
        });

        Group("H13_RollingEndSpeedAndLowSpeed/downhill", () =>
        {
            var s = Roll(0.8f, 22f);
            var p = PhysSEEngine.CompileInverse(s);
            Check("H13/downhill/end speed", p.Rolls.Count > 0 && p.Rolls[0].EndSpeedMs > 0.8f * 1.5f,
                $"Rolls={p.Rolls.Count}, EndSpeed={p.Rolls.FirstOrDefault()?.EndSpeedMs}");
            var r = PhysSEEngine.RenderInverse(s);
            double early = WindowRms(r.Samples, r.SampleRate, r.Channels, 0.05, 0.45);
            double late = WindowRms(r.Samples, r.SampleRate, r.Channels, 0.75, 1.15);
            Check("H13/downhill/late RMS", late > early, $"Early={early}, late={late} dBFS");
        });
        Group("H13_RollingEndSpeedAndLowSpeed/low speed", () =>
        {
            double db = ComputeTotalRmsDb(PhysSEEngine.RenderInverse(Roll(0.04f, 0f)).Samples);
            Check("H13/low speed/audible", db > -140, $"RMS={db} dBFS");
        });

        Group("H23_HollowVolumeAndShape", () =>
        {
            var thick = Hollow(ShapeKind.Cylinder, 0.040f, 1);
            var solidScene = CreateBaseScene();
            solidScene.Parts[2].WallThicknessM = 0f; solidScene.Parts[2].OpenFaces = 0;
            float solidCylinderMassKg = PhysSEEngine.CompileInverse(solidScene).PartsById["c"].MassKg;
            Check("H23/thick cylinder/solid bound", thick.MassKg <= solidCylinderMassKg,
                $"Hollow={thick.MassKg}, solid cylinder={solidCylinderMassKg} kg");
            Check("H23/thick cylinder/box bound", thick.MassKg < 3.25f, $"Mass={thick.MassKg} kg");
            var cylinder = Hollow(ShapeKind.Cylinder, 0.003f, 1);
            var box = Hollow(ShapeKind.Box, 0.003f, 1);
            Check("H23/shape/mass", cylinder.MassKg != box.MassKg, $"Both masses={box.MassKg}");
            Check("H23/shape/cavity", cylinder.CavityVolumeM3 != box.CavityVolumeM3,
                $"Both cavities={box.CavityVolumeM3}");
            foreach (var shape in new[] { ShapeKind.Box, ShapeKind.Cylinder })
            {
                var five = Hollow(shape, 0.003f, 5); var six = Hollow(shape, 0.003f, 6);
                Check($"H23/{shape}/six open mass", six.MassKg <= five.MassKg,
                    $"Open6={six.MassKg}, Open5={five.MassKg}");
                float solidMass = shape == ShapeKind.Box ? 3.25f : solidCylinderMassKg;
                Check($"H23/{shape}/six open not solid", six.MassKg < solidMass,
                    $"Open6={six.MassKg}, solid={solidMass}");
            }
        });

        Group("M01_PitchDegDirectivity", () =>
        {
            var a = BuildHit(); a.Export.AutoNormalize = false; a.Microphone.PitchDeg = 0f;
            var b = a.Clone(); b.Microphone.PitchDeg = 85f;
            double diff = MaxAbsDiff(PhysSEEngine.RenderInverse(a).Samples, PhysSEEngine.RenderInverse(b).Samples);
            Check("M01/pitch waveform", diff > 1e-4, $"MaxAbsDiff={diff}");
        });
        Group("M02_EnableFloorReflection", () =>
        {
            var a = BuildHit(); a.Export.AutoNormalize = false;
            a.Room.EnableReverb = true; a.Room.EnableFloor = false;
            var b = a.Clone(); b.Room.EnableFloor = true;
            double diff = MaxAbsDiff(PhysSEEngine.RenderInverse(a).Samples, PhysSEEngine.RenderInverse(b).Samples);
            Check("M02/floor waveform", diff > 1e-4, $"MaxAbsDiff={diff}");
        });
        Group("M07_MicroWallThickness", () =>
        {
            var a = Hollow(ShapeKind.Cylinder, 0.0001f, 1);
            var b = Hollow(ShapeKind.Cylinder, 0.0002f, 1);
            Check("M07/effective wall", a.EffectiveWallM != b.EffectiveWallM, $"Walls={a.EffectiveWallM}/{b.EffectiveWallM}");
            Check("M07/mass", a.MassKg != b.MassKg, $"Masses={a.MassKg}/{b.MassKg}");
        });
        if (failures.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, failures));
    }

    private static InverseSceneSpec Roll(float speed, float slope)
    {
        var s = CreateBaseScene("order4_roll", 1.2f);
        s.Rolling.Add(new InverseRollingSpec { MovingPartId = "a", SurfacePartId = "b",
            InitialSpeedMs = speed, SurfaceSlopeDeg = slope, MaxDurationSec = 1.2f });
        return s;
    }

    private static DerivedPartPhysics Hollow(ShapeKind shape, float wall, int open)
    {
        var s = CreateBaseScene(); var c = s.Parts[2];
        c.Material = MaterialId.Glass; c.Shape = shape;
        c.DimensionsM = new Vec3(0.1f, 0.13f, 0.1f); c.WallThicknessM = wall; c.OpenFaces = open;
        return PhysSEEngine.CompileInverse(s).PartsById["c"];
    }

    private static double WindowRms(float[] samples, int rate, int channels, double start, double end)
    {
        int first = (int)(start * rate) * channels, last = (int)(end * rate) * channels;
        if (first < 0 || last > samples.Length || last <= first)
            throw new InvalidOperationException("Rendered audio does not cover RMS window.");
        return ComputeTotalRmsDb(samples.Skip(first).Take(last - first).ToArray());
    }

    private static double WavRms(float[] samples, int channels, int rate)
    {
        byte[] wav = WavEncoder.EncodeToBytes(samples, channels, rate, WavBitDepth.Pcm16);
        using var reader = new BinaryReader(new MemoryStream(wav));
        reader.BaseStream.Position = 12;
        while (reader.BaseStream.Position + 8 <= wav.Length)
        {
            string tag = new string(reader.ReadChars(4)); int size = reader.ReadInt32();
            long next = reader.BaseStream.Position + size + (size & 1);
            if (tag == "data")
            {
                var pcm = new float[size / 2];
                for (int i = 0; i < pcm.Length; i++) pcm[i] = reader.ReadInt16() / 32768f;
                return ComputeTotalRmsDb(pcm);
            }
            reader.BaseStream.Position = next;
        }
        throw new InvalidOperationException("Encoded WAV has no data chunk.");
    }
}
