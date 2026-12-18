using PhysSE.Core;

internal static class OutputAndSpatialChecks
{
    public static void Run()
    {
        PeakAndManualGain();
        ItdUsesTime();
        MovingFloorReflection();
        PerEmissionContactRender();
    }

    private static void PeakAndManualGain()
    {
        var state = ContactScene();
        state.Export.AutoNormalize = true;
        state.Export.TargetPeakDb = -24f;
        Near(PhysSEEngine.Render(state).PeakDb, -24f, 0.002f, "contact output normalization");

        var recipe = new AtomicRecipe { AutoNormalize = true, TargetPeakDb = -24f, Channels = 1, TrimSilence = false };
        recipe.Layers.Add(new AtomicLayer { Kind = AtomicPrimitiveKind.HardClick, TimeSec = 0.02f, DurationSec = 0.06f });
        Near(PhysSEEngine.RenderRecipe(recipe).PeakDb, -24f, 0.002f, "direct recipe normalization");
        recipe.TargetPeakDb = -0.05f;
        var nearFullScale = PhysSEEngine.RenderRecipe(recipe);
        Near(nearFullScale.PeakDb, -0.05f, 0.002f, "a safe high target should not hit the limiter");
        Check(!nearFullScale.WasSoftLimited, "safe high target should not trigger limiting");

        state.Phenomenon = PhenomenonId.AtomicRecipe;
        state.AtomicRecipe = recipe;
        state.Export.OutputGainDb = -6f;
        Near(PhysSEEngine.Render(state).PeakDb, -30f, 0.002f, "scene recipe honors manual gain");
        state.Export.OutputGainDb = 24f;
        state.Export.TargetPeakDb = -1f;
        var boosted = PhysSEEngine.Render(state);
        Check(boosted.WasSoftLimited && boosted.PeakLinear < 1f, "overload protection after manual boost");

        var fade = new float[4_800];
        fade[1] = 1f; // dominant peak is within the short leading fade
        fade[80] = 0.16f;
        var output = AudioPostProcessor.Process(fade, 1, 48_000,
            new ExportSettings { AutoNormalize = true, TargetPeakDb = -24f, TrimSilence = false },
            out float peak, out _, out _);
        Near(MathEx.LinearToDb(output.Max(Math.Abs)), -24f, 0.002f, "normalization after a fade removes the original peak");
        Near(MathEx.LinearToDb(peak), -24f, 0.002f, "meter matches faded, normalized data");

        var quiet = Impulse(400, 48, 0.1f);
        AudioPostProcessor.Process(quiet, 1, 48_000,
            new ExportSettings { AutoNormalize = false, OutputGainDb = -6f, TrimSilence = false },
            out peak, out _, out _);
        Near(peak, 0.1f * MathEx.DbToLinear(-6f), 0.00001f, "manual-only gain continues to be linear");
    }

    private static void ItdUsesTime()
    {
        foreach (int rate in new[] { 22_050, 48_000, 96_000 })
        {
            int impulseAt = rate / 50;
            float[] dry = Impulse(rate / 10, impulseAt, 1f);
            var room = new RoomParams { EnableReverb = true, Dimensions = new Vec3(12, 8, 12) };
            var mic = new MicrophoneParams { Position = new Vec3(0, 1, 0), StereoWidth = 0.8f };
            var source = new Vec3(1, 1, 0);
            var track = new[] {
                new MicrophoneTrajectorySample(0, mic.Position, 0, 0),
                new MicrophoneTrajectorySample(0.15f, mic.Position, 0, 0)
            };
            float[] stationary = RoomAcousticsProcessor.ProcessToOutputChannels(dry, rate, source, mic, room, false, out int channels);
            Check(channels == 2, "room ITD stereo");
            float[] dynamic = DynamicMicrophoneProcessor.ProcessWithTrajectory(dry, rate, source, track, 0.8f, room, false, out channels);
            Check(channels == 2, "trajectory ITD stereo");
            foreach (float[] samples in new[] { stationary, dynamic })
            {
                int begin = impulseAt - 3;
                int end = impulseAt + rate / 1000;
                int measured = PeakIndex(samples, 2, 0, begin, end) - PeakIndex(samples, 2, 1, begin, end);
                Near(measured, rate * 0.0002f, 1f, $"wet channel delay in samples at {rate} Hz");
            }

            room.EnableReverb = false;
            float[] noRoom = RoomAcousticsProcessor.ProcessToOutputChannels(dry, rate, source, mic, room, false, out _);
            Check(PeakIndex(noRoom, 2, 0, impulseAt - 3, impulseAt + 3) == PeakIndex(noRoom, 2, 1, impulseAt - 3, impulseAt + 3),
                "legacy no-room path should remain pan-only");
        }
    }

    private static void MovingFloorReflection()
    {
        const int rate = 48_000;
        // A close floor must arrive using its actual path; it is not 30 cm farther away.
        VerifyFloor(new Vec3(0.2f, 0.05f, 0), new Vec3(0, 0.04f, 0), new Vec3(0, 0.04f, 0),
            new Vec3(30, 20, 30), 0.11f, 0.04f);
        // At emission time this microphone has moved nearer the floor and source.
        // The reflected path is shorter than the ORIGINAL direct path.
        VerifyFloor(new Vec3(0.2f, 0.05f, 0), new Vec3(0, 2, 0), new Vec3(0, 0.04f, 0),
            new Vec3(30, 20, 30), 0.11f, 0.10f);
        // An early image path is an order, not a time cutoff; tall spaces must not clip it.
        VerifyFloor(new Vec3(0.1f, 30, 0), new Vec3(0, 30, 0), new Vec3(0, 30, 0),
            new Vec3(400, 200, 400), 0.025f, 0.01f);

        static void VerifyFloor(Vec3 source, Vec3 initialMic, Vec3 finalMic, Vec3 size, float eventSec, float finalMicTime)
        {
            int impulseAt = (int)(eventSec * rate);
            float[] input = Impulse(impulseAt + 200, impulseAt, 1f);
            var track = new[] {
                new MicrophoneTrajectorySample(0, initialMic, 0, 0),
                new MicrophoneTrajectorySample(finalMicTime, finalMic, 0, 0)
            };
            var room = new RoomParams { EnableReverb = false, Dimensions = size, Absorption = 0.5f };
            float[] bare = DynamicMicrophoneProcessor.ProcessWithTrajectory(input, rate, source, track, 0, room, false, out int channels);
            room.EnableReverb = true;
            float[] reflected = DynamicMicrophoneProcessor.ProcessWithTrajectory(input, rate, source, track, 0, room, false, out channels);
            Check(channels == 1, "floor timing test is mono");
            for (int i = 0; i < bare.Length; i++)
                reflected[i] -= bare[i];

            float path = (new Vec3(source.X, -source.Y, source.Z) - finalMic).Length;
            float refPath = (source - initialMic).Length;
            float expected = impulseAt + (path - refPath) * rate / 343f;
            int center = (int)expected;
            int peakAt = PeakIndex(reflected, 1, 0, center - 2, center + 4);
            Near(peakAt, expected, 2f, "floor reflection arrival");
            Check(Math.Abs(reflected[peakAt]) > 0.001f, "distinct geometric floor echo should have measurable amplitude");
        }
    }

    private static void PerEmissionContactRender()
    {
        var scene = ContactScene();
        scene.Room.EnableFloor = true;
        scene.Simulation.DurationSec = 2f;
        // Compensate for ~0.186m parabolic drop over 0.195s flight under 9.81 m/s^2 gravity so A strikes B's left face squarely.
        scene.BodyA.Position = new Vec3(-0.7f, 2.186f, 0);
        scene.BodyA.Velocity = new Vec3(5, 0, 0);
        scene.BodyB.Position = new Vec3(0.5f, 2, 0);
        // Strike on the listener’s right; the rebound lands on the left.
        scene.Simulation.StrictContacts = false;
        scene.Simulation.SpatializeEmissions = false;
        var legacy = PhysSEEngine.Render(scene);
        var legacyClone = PhysSEEngine.Render(scene.Clone());
        Check(legacy.Samples.SequenceEqual(legacyClone.Samples), "legacy clone stays deterministic");
        scene.Simulation.SpatializeEmissions = true;
        var localized = PhysSEEngine.Render(scene.Clone());
        Check(localized.Timeline.FloorImpacts.Count > 0, "fixture must hit the floor");
        Check(localized.PeakLinear > 0.001f && localized.Channels == 2, "opt-in spatial files must be non-silent stereo");
        Check(!legacy.Samples.SequenceEqual(localized.Samples), "opt-in emission audio must differ from the single-source render");
        var floor = localized.Timeline.FloorImpacts[0];
        Check(floor.Position.X < -0.1f && localized.Timeline.PredictedImpactPoint.X > 0.1f,
            "test positions must discriminate nominal and floor localization");
        float expectedArrival = floor.TimeSec + (floor.Position - scene.Microphone.Position).Length / 343f;
        int start = (int)(expectedArrival * localized.SampleRate);
        int end = start + localized.SampleRate / 50;
        float powerL = WindowPower(localized, 0, start, end), powerR = WindowPower(localized, 1, start, end);
        Check(powerL > powerR * 1.1f, "left floor event must pan from actual event position");
    }

    private static PhysSESceneState ContactScene()
    {
        var scene = new PhysSESceneState();
        scene.BodyA.Position = new Vec3(2.5f, 1, 0);
        scene.BodyA.Velocity = new Vec3(-4, 0, 0);
        scene.BodyA.Size = 0.2f;
        scene.BodyB.Position = new Vec3(1f, 1, 0);
        scene.BodyB.Size = 0.25f;
        scene.BodyB.Material = MaterialId.Granite;
        scene.BodyB.IsStatic = true;
        scene.Room.EnableReverb = false;
        scene.Room.EnableFloor = false;
        scene.Export.UsagePreset = ExportUsagePreset.Custom;
        scene.Export.TrimSilence = false;
        scene.Microphone.Position = new Vec3(0, 1, 0);
        scene.Microphone.StereoWidth = 0.9f;
        scene.Simulation.Mode = InteractionMode.Impact;
        scene.Simulation.EnableDebrisOrSplash = false;
        return scene;
    }

    private static float WindowPower(RenderResult r, int channel, int begin, int end)
    {
        float sum = 0;
        for (int i = begin; i < Math.Min(end, r.FrameCount); i++)
        {
            float value = r.Samples[i * r.Channels + channel];
            sum += value * value;
        }
        return sum;
    }

    private static float[] Impulse(int frames, int at, float gain)
    {
        var result = new float[frames];
        result[at] = gain;
        return result;
    }

    private static int PeakIndex(float[] samples, int channels, int channel, int begin, int end)
    {
        float peak = -1;
        int index = begin;
        for (int i = begin; i < Math.Min(end, samples.Length / channels); i++)
        {
            float sample = Math.Abs(samples[i * channels + channel]);
            if (sample > peak)
            {
                peak = sample;
                index = i;
            }
        }
        return index;
    }

    private static void Near(float actual, float expected, float tol, string label) =>
        Check(Math.Abs(actual - expected) <= tol, $"{label}: expected {expected}, got {actual}");

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
    }
}
