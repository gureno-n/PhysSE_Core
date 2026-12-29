using PhysSE.Core;
using static InverseAuditFixtures;

internal static class InverseOrder5Checks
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
            double diff = MaxAbsDiff(PhysSEEngine.RenderInverse(a).Samples, PhysSEEngine.RenderInverse(b).Samples);
            Check(name, diff > 1e-4, $"MaxAbsDiff={diff}");
        }
        void Silent(string name, float[] samples, int channels, int rate)
        {
            double peak = samples.Select(x => Math.Abs((double)x)).DefaultIfEmpty(0).Max();
            Check(name + "/samples", peak == 0, $"peak={peak}, RMS={ComputeTotalRmsDb(samples)} dBFS");
            Check(name + "/WAV", WavPeak(samples, channels, rate) == 0, "Nonzero PCM samples.");
        }
        void SilentScene(string name, InverseSceneSpec s)
        {
            var r = PhysSEEngine.RenderInverse(s);
            Silent(name, r.Samples, r.Channels, r.SampleRate);
        }

        Group("H10_ClosureAndSlideEnergyBudget/closure", () =>
        {
            var plan = PhysSEEngine.CompileInverse(InverseAcousticsChecks.BuildSteelHingedBoxClose());
            var moving = plan.PartsById["cover"];
            float r = 0.28f, inertia = (1f / 3f) * moving.MassKg * r * r;
            double max = moving.MassKg * 9.81f * 0.5f * r * Math.Sin(0.42f);
            // This fixture emits rim contact, seat contact, then rebounds; no rebound flag exists.
            var ordered = plan.Impacts.OrderBy(e => e.TimeSec).ToArray();
            Check("H10/primary contacts exist", ordered.Length >= 2, $"Impacts={ordered.Length}");
            double first = ordered.Length == 0 ? 0 : ordered[0].TimeSec;
            double energy = ordered.Take(2).Where(e => e.TimeSec <= first + 0.08).Sum(KineticEnergy);
            Check("H10/closure budget", energy <= max * 1.05f, $"E={energy}, E_max={max}, I={inertia}");
        });
        Group("H10_ClosureAndSlideEnergyBudget/slide", () =>
        {
            var plan = PhysSEEngine.CompileInverse(InverseAcousticsChecks.BuildWoodGuidedBoxSlideClose());
            var moving = plan.PartsById["slider"];
            float vTerm = 0.58f;
            double max = 0.5f * moving.MassKg * vTerm * vTerm;
            var stops = plan.Impacts.Where(e => e.TimeSec >= 0.80f).ToArray();
            double energy = stops.Sum(KineticEnergy);
            Check("H10/terminal contacts exist", stops.Length > 0, "No terminal impacts.");
            Check("H10/slide budget", energy <= max * 1.02f, $"E={energy}, E_trans={max}");
        });
        Group("H11_SlideDistanceWithExplicitDuration", () =>
        {
            var a = CreateBaseScene("order5_slide");
            a.LinearSlides.Add(new InverseLinearSlideSpec { MovingPartId = "a", GuidePartId = "b",
                SlideDurationSec = 0.5f, StrokeLengthM = 0.30f, TravelDistanceM = 0.05f,
                InitialSpeedMs = 0.2f, PeakSpeedMs = 0.5f, TerminalSpeedMs = 0.2f, StopTargetPartId = "" });
            var b = a.Clone(); b.LinearSlides[0].TravelDistanceM = 0.25f;
            Different("H11/audio", a, b);
            var pa = PhysSEEngine.CompileInverse(a); var pb = PhysSEEngine.CompileInverse(b);
            Check("H11/slides exist", pa.Slides.Count > 0 && pb.Slides.Count > 0, "Missing compiled slide.");
            if (pa.Slides.Count == 0 || pb.Slides.Count == 0) return;
            var x = pa.Slides[0]; var y = pb.Slides[0];
            double meanX = (x.InitialSpeedMs + 2 * x.PeakSpeedMs + x.TerminalSpeedMs) / 4.0;
            double meanY = (y.InitialSpeedMs + 2 * y.PeakSpeedMs + y.TerminalSpeedMs) / 4.0;
            Check("H11/peak scales", Math.Abs(y.PeakSpeedMs - 5 * x.PeakSpeedMs) < 1e-4 && x.PeakSpeedMs > 0,
                $"Peak={x.PeakSpeedMs}/{y.PeakSpeedMs}");
            Check("H11/mean scales", Math.Abs(meanY - 5 * meanX) < 1e-4 && meanX > 0,
                $"Mean={meanX}/{meanY}");
        });
        Group("H12_ZeroStoredWorkMechanisms/cam", () =>
        {
            var s = InverseAcousticsChecks.BuildMetalCamFastenerSnap();
            s.CamSnaps[0].InterferenceHeightM = 0f;
            s.CamSnaps[0].ActuationSpeedMs = 0.15f; s.CamSnaps[0].CamTravelM = 0.012f;
            var p = PhysSEEngine.CompileInverse(s);
            Check("H12/cam/no snap", !p.Impacts.Any(e => e.IsElasticSnapRelease), "Zero interference emitted snap impact.");
        });
        Group("H12_ZeroStoredWorkMechanisms/elastic", () =>
        {
            var s = InverseAcousticsChecks.BuildMetalToggleElasticRelease();
            s.Export.AutoNormalize = false;
            var e = s.ElasticReleases[0]; e.DeflectionM = 0f; e.PreloadForceN = 2f; e.LoadDurationSec = 0f;
            var p = PhysSEEngine.CompileInverse(s);
            Check("H12/elastic/no impacts", p.Impacts.Count == 0, $"Impacts={p.Impacts.Count}");
            Check("H12/elastic/no rings", p.ElasticRings.Count == 0, $"Rings={p.ElasticRings.Count}");
            SilentScene("H12/elastic", s);
        });
        Group("H12_ZeroStoredWorkMechanisms/ratchet", () =>
        {
            var s = Ratchet(); var e = s.RotaryRatchets[0];
            e.DetentDepthM = 0f; e.DriveTorqueNm = 0f; e.ShaftFrictionPreloadN = 0f;
            var p = PhysSEEngine.CompileInverse(s);
            Check("H12/ratchet/no clicks", Clicks(p) == 0,
                $"Clicks={Clicks(p)}");
            SilentScene("H12/ratchet", s);
        });
        Group("H14_ThreadedHostEnclosureAndClearance/host", () =>
        {
            var a = Threaded(); var b = a.Clone(); b.ThreadedRotations[0].HostEnclosurePartId = "c";
            Different("H14/host", a, b);
        });
        Group("H14_ThreadedHostEnclosureAndClearance/clearance", () =>
        {
            var a = Threaded(); a.ThreadedRotations[0].ThreadClearanceM = 0f;
            var b = a.Clone(); b.ThreadedRotations[0].ThreadClearanceM = 0.0008f;
            Different("H14/clearance", a, b);
        });
        Group("H15_RatchetHighCountAndZeroClicks/dense", () =>
        {
            var a = Ratchet(); a.DurationSec = 2f;
            var e = a.RotaryRatchets[0]; e.DetentCountPerRev = 360; e.TotalRotationRad = 12f;
            e.InitialAngularSpeedRadSec = 10f; e.EndAngularSpeedRadSec = 10f;
            var b = a.Clone(); b.RotaryRatchets[0].DetentCountPerRev = 180;
            int high = Clicks(PhysSEEngine.CompileInverse(a)), low = Clicks(PhysSEEngine.CompileInverse(b));
            double diff = MaxAbsDiff(PhysSEEngine.RenderInverse(a).Samples, PhysSEEngine.RenderInverse(b).Samples);
            Check("H15/density responds", high != low || diff > 1e-4, $"Clicks={high}/{low}, MaxAbsDiff={diff}");
        });
        Group("H15_RatchetHighCountAndZeroClicks/zero", () =>
        {
            var s = Ratchet(); var e = s.RotaryRatchets[0];
            e.TotalRotationRad = 0.01f; e.DetentCountPerRev = 4; e.ShaftFrictionPreloadN = 0f;
            var p = PhysSEEngine.CompileInverse(s);
            Check("H15/zero clicks", Clicks(p) == 0, $"Clicks={Clicks(p)}");
            SilentScene("H15/direct", s);
            var r = PhysSEEngine.RenderRecipe(p.BuildCompanionAtomicRecipe());
            Silent("H15/companion", r.Samples, r.Channels, r.SampleRate);
        });
        Group("M05_HingeRimLipHeight", () =>
        {
            var a = InverseAcousticsChecks.BuildPlasticSnapBoxClose(); a.Export.AutoNormalize = false;
            a.HingedClosures[0].RimInterferenceHeightM = 0.006f;
            var b = a.Clone(); b.HingedClosures[0].RimInterferenceHeightM = 0.030f;
            var x = PhysSEEngine.CompileInverse(a).Impacts.Where(e => e.IsElasticSnapRelease).ToArray();
            var y = PhysSEEngine.CompileInverse(b).Impacts.Where(e => e.IsElasticSnapRelease).ToArray();
            Check("M05/lip exists", x.Length > 0 && y.Length > 0, $"Lip impacts={x.Length}/{y.Length}");
            if (x.Length > 0 && y.Length > 0)
                Check("M05/lip timing", Math.Abs(x[0].TimeSec - y[0].TimeSec) > 0.005f,
                    $"Times={x[0].TimeSec}/{y[0].TimeSec}");
            Different("M05/waveform", a, b);
        });
        if (failures.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, failures));
    }

    private static double KineticEnergy(InverseImpactContactEvent e)
        => 0.5 * e.EffectiveMassKg * e.NormalSpeedMs * e.NormalSpeedMs;
    private static int Clicks(CompiledInversePlan p) => p.RotaryRatchets.Sum(e => e.DetentTimesSec.Count);
    private static InverseSceneSpec Ratchet()
    {
        var s = InverseAcousticsChecks.BuildMetalDetentDialTurn(); s.Export.AutoNormalize = false; return s;
    }
    private static InverseSceneSpec Threaded()
    {
        var s = CreateBaseScene("order5_thread", 2.4f);
        s.ThreadedRotations.Add(new InverseThreadedRotationSpec { RotatingPartId = "a", MatingPartId = "b",
            HostEnclosurePartId = "", TotalRotationRad = 18.85f, MeanAngularSpeedRadSec = 13f,
            ThreadPitchM = 0.0015f, TurnStrokes = 3, AxialPreloadStartN = 1.5f, AxialPreloadEndN = 18f });
        return s;
    }
    private static int WavPeak(float[] samples, int channels, int rate)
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
                int peak = 0;
                for (int i = 0; i < size / 2; i++) peak = Math.Max(peak, Math.Abs((int)reader.ReadInt16()));
                return peak;
            }
            reader.BaseStream.Position = next;
        }
        throw new InvalidOperationException("Encoded WAV has no data chunk.");
    }
}
