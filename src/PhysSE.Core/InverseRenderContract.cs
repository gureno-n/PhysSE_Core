using System;
using System.Collections.Generic;

namespace PhysSE.Core
{
    public static class InversePhysicsContract
    {
        public const string ModelVersion = "inverse-v2";
        public const int DocumentFormatVersion = 1;
        public const int MinSampleRate = 22050;
        public const int MaxSampleRate = 96000;
        public const float MinDurationSec = 0.10f;
        public const float MaxDurationSec = 20.0f;
    }

    public static class InverseSceneDefaults
    {
        public static MicrophoneParams CreateMicrophone()
        {
            return new MicrophoneParams
            {
                Position = new Vec3(0f, 1.05f, -0.55f), YawDeg = 0f,
                PitchDeg = -18f, StereoWidth = 0.75f
            };
        }

        public static RoomParams CreateRoom()
        {
            return new RoomParams
            {
                Dimensions = new Vec3(4.2f, 2.7f, 4.5f), Absorption = 0.38f,
                EnableReverb = true, EnableFloor = false
            };
        }

        public static ExportSettings CreateExport()
        {
            return new ExportSettings
            {
                SampleRate = 48000, BitDepth = WavBitDepth.Pcm16,
                UsagePreset = ExportUsagePreset.StandaloneStereoWet, AutoNormalize = true,
                TargetPeakDb = -3.0f, OutputGainDb = 0f, TrimSilence = false
            };
        }
    }

    [Serializable]
    public sealed class InverseResolvedConfig
    {
        public int SampleRate;
        public bool WasSampleRateClamped;
        public float DurationSec;
        public bool WasDurationClamped;
        public bool HasExplicitDuration;
        public int TotalFrames;
        public int Channels;
        public bool ForceMonoDry;
        public WavBitDepth BitDepth;
        public bool BitDepthOverriddenByTopLevel;
        public bool AutoNormalize;
        public float TargetPeakDb;
        public float OutputGainDb;
        public bool TrimSilence;
        public bool EnableReverb;
        public float StereoWidth;
        public int Seed;

        public InverseResolvedConfig Clone()
        {
            return (InverseResolvedConfig)MemberwiseClone();
        }

        public static InverseResolvedConfig Resolve(InverseSceneSpec spec,
            float estimatedDurationSec, WavBitDepth? topLevelBitDepth = null)
        {
            if (spec == null) throw new ArgumentNullException(nameof(spec));
            if (spec.Export == null || spec.Microphone == null || spec.Room == null)
                throw new ArgumentException("Export, microphone and room are required.", nameof(spec));
            bool explicitDuration = spec.DurationSec > 0f;
            float requestedDuration = explicitDuration ? spec.DurationSec : estimatedDurationSec;
            if (float.IsNaN(spec.DurationSec) || float.IsNaN(requestedDuration))
                throw new ArgumentException("Duration must not be NaN.", nameof(spec));
            int sr = Math.Max(InversePhysicsContract.MinSampleRate,
                Math.Min(InversePhysicsContract.MaxSampleRate, spec.Export.SampleRate));
            float durationSec = Math.Max(InversePhysicsContract.MinDurationSec,
                Math.Min(InversePhysicsContract.MaxDurationSec, requestedDuration));
            int totalFrames = Math.Max(64, (int)Math.Round((double)durationSec * sr, MidpointRounding.AwayFromZero));
            bool forceMonoDry = spec.Export.UsagePreset == ExportUsagePreset.VRChatSpatialMonoDry;
            int channels = (!forceMonoDry && spec.Microphone.StereoWidth > 0.02f) ? 2 : 1;
            AudioProcessor.ValidatePcmBufferBudget(totalFrames, Math.Max(2, channels),
                AudioProcessor.MaxPcmBudgetBytes, "Inverse render output");
            return new InverseResolvedConfig
            {
                SampleRate = sr, WasSampleRateClamped = sr != spec.Export.SampleRate,
                DurationSec = durationSec, WasDurationClamped = durationSec != requestedDuration,
                HasExplicitDuration = explicitDuration, TotalFrames = totalFrames,
                Channels = channels, ForceMonoDry = forceMonoDry,
                BitDepth = topLevelBitDepth ?? spec.Export.BitDepth,
                BitDepthOverriddenByTopLevel = topLevelBitDepth.HasValue &&
                    topLevelBitDepth.Value != spec.Export.BitDepth,
                AutoNormalize = spec.Export.AutoNormalize, TargetPeakDb = spec.Export.TargetPeakDb,
                OutputGainDb = spec.Export.OutputGainDb, TrimSilence = spec.Export.TrimSilence,
                EnableReverb = !forceMonoDry && spec.Room.EnableReverb,
                StereoWidth = forceMonoDry ? 0f : spec.Microphone.StereoWidth, Seed = spec.Seed
            };
        }
    }

    public sealed class InverseBusMetrics
    {
        public string BusName = "";
        public float PeakLinear;
        public double SumSquares;
        public int ActiveCount;
        public int SkippedCount;

        // Counts emissions, not samples. Non-finite samples do not poison metrics.
        public void RecordEmission(float[] buffer, int start, int length)
        {
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));
            if (start < 0 || start > buffer.Length)
                throw new ArgumentOutOfRangeException(nameof(start));
            if (length < 0 || length > buffer.Length - start)
                throw new ArgumentOutOfRangeException(nameof(length));
            for (int i = start; i < start + length; i++)
            {
                float value = buffer[i];
                if (float.IsNaN(value) || float.IsInfinity(value)) continue;
                PeakLinear = Math.Max(PeakLinear, Math.Abs(value));
                SumSquares += (double)value * value;
            }
            ActiveCount++;
        }

        public void RecordSkipped()
        {
            SkippedCount++;
        }
    }

    public sealed class InverseEventAuditEntry
    {
        public string BusName = "";
        public float StartSec;
        public float EndSec;
        public Vec3 PositionM;
        public float WorkOrEnergyJ;
        public bool WasSounding;
    }

    public sealed class InverseRenderDiagnostics
    {
        public InverseResolvedConfig ResolvedConfig;
        public List<string> Notes = new List<string>();
        public List<InverseEventAuditEntry> Events = new List<InverseEventAuditEntry>();
        public Dictionary<string, InverseBusMetrics> Buses =
            new Dictionary<string, InverseBusMetrics>(StringComparer.Ordinal);
        public float PrePostPeakLinear;
        public int PrePostNonFiniteCount;
        public float MaxLimiterAttenuationDb;
        public float FinalPeakLinear;
        public float FinalRmsLinear;
        public int SoundingEventCount;
        public int SkippedEventCount;

        public InverseBusMetrics GetOrCreateBus(string name)
        {
            if (name == null) throw new ArgumentNullException(nameof(name));
            if (!Buses.TryGetValue(name, out InverseBusMetrics bus))
            {
                bus = new InverseBusMetrics { BusName = name };
                Buses.Add(name, bus);
            }
            return bus;
        }

        public void RecordEvent(InverseEventAuditEntry entry)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            Events.Add(entry);
            if (entry.WasSounding) SoundingEventCount++;
            else SkippedEventCount++;
        }
    }
}
