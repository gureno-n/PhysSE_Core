using System;
using System.Collections.Generic;

namespace PhysSE.Core
{
    internal sealed class InverseSpatialBus
    {
        private readonly InverseResolvedConfig _config;
        private readonly InverseRenderDiagnostics _diagnostics;
        private readonly RoomAcousticsProcessor.ContactEmissionMixer _mixer;
        private readonly Dictionary<DerivedPartPhysics, List<CavityApertureKeyframe>> _cavities =
            new Dictionary<DerivedPartPhysics, List<CavityApertureKeyframe>>();

        public float[] Scratch { get; }

        public InverseSpatialBus(CompiledInversePlan plan, InverseResolvedConfig config,
            InverseRenderDiagnostics diagnostics)
        {
            _config = config;
            _diagnostics = diagnostics;
            Scratch = new float[config.TotalFrames];
            _mixer = new RoomAcousticsProcessor.ContactEmissionMixer(config.SampleRate,
                config.TotalFrames, plan.Scene.Microphone, plan.Scene.Room, config.ForceMonoDry,
                cavity: null, resonanceSuppression: 0f);
            if (plan.DynamicCavities == null) return;
            foreach (var track in plan.DynamicCavities)
            {
                if (track == null || track.EnclosurePart == null || track.Keyframes == null) continue;
                if (!_cavities.TryGetValue(track.EnclosurePart, out var keys))
                {
                    keys = new List<CavityApertureKeyframe>();
                    _cavities.Add(track.EnclosurePart, keys);
                }
                keys.AddRange(track.Keyframes);
            }
            foreach (var keys in _cavities.Values)
                keys.Sort((a, b) => a.TimeSec.CompareTo(b.TimeSec));
        }

        public void SubmitStatic(string busName, float startSec, float endSec, Vec3 position,
            DerivedPartPhysics encA, DerivedPartPhysics encB, float workOrEnergyJ)
        {
            SubmitCore(busName, startSec, endSec, position, false, endSec - startSec,
                position, position, encA, encB, workOrEnergyJ);
        }

        public void SubmitMoving(string busName, float startSec, float durationSec,
            Vec3 startPos, Vec3 endPos, DerivedPartPhysics encA, DerivedPartPhysics encB,
            float workOrEnergyJ)
        {
            SubmitCore(busName, startSec, startSec + durationSec, Vec3.Lerp(startPos, endPos, 0.5f),
                true, durationSec, startPos, endPos, encA, encB, workOrEnergyJ);
        }

        private void SubmitCore(string busName, float startSec, float endSec, Vec3 position,
            bool moving, float durationSec, Vec3 startPos, Vec3 endPos,
            DerivedPartPhysics encA, DerivedPartPhysics encB, float workOrEnergyJ)
        {
            if (startSec >= _config.DurationSec || endSec <= 0f)
            {
                Array.Clear(Scratch, 0, Scratch.Length);
                _diagnostics.GetOrCreateBus(busName).RecordSkipped();
                RecordEvent(busName, startSec, endSec, position, workOrEnergyJ, false);
                return;
            }
            int startSample = MathEx.Clamp((int)(Math.Max(0f, startSec) * _config.SampleRate),
                0, Scratch.Length);
            ApplyMatchedCavities(startSample, encA, encB);
            bool sounding = SanitizeAndDetect(startSample);
            var bus = _diagnostics.GetOrCreateBus(busName);
            if (sounding) bus.RecordEmission(Scratch, startSample, Scratch.Length - startSample);
            else bus.RecordSkipped();
            RecordEvent(busName, startSec, endSec, position, workOrEnergyJ, sounding);
            if (moving && Vec3.Distance(startPos, endPos) > 0.005f && durationSec > 0.02f)
                _mixer.MixMovingAndClear(Scratch, Math.Max(0f, startSec), durationSec, startPos, endPos);
            else
                _mixer.MixAndClear(Scratch, Math.Max(0f, startSec), position);
            if (!sounding) Array.Clear(Scratch, startSample, Scratch.Length - startSample);
        }

        private bool SanitizeAndDetect(int startSample)
        {
            bool sounding = false;
            for (int i = startSample; i < Scratch.Length; i++)
            {
                if (float.IsNaN(Scratch[i]) || float.IsInfinity(Scratch[i]))
                {
                    Scratch[i] = 0f;
                    _diagnostics.PrePostNonFiniteCount++;
                }
                if (Scratch[i] != 0f) sounding = true;
            }
            return sounding;
        }

        private void RecordEvent(string busName, float startSec, float endSec, Vec3 position,
            float workOrEnergyJ, bool sounding)
        {
            _diagnostics.RecordEvent(new InverseEventAuditEntry
            {
                BusName = busName, StartSec = startSec, EndSec = endSec, PositionM = position,
                WorkOrEnergyJ = workOrEnergyJ, WasSounding = sounding
            });
        }

        private void ApplyMatchedCavities(int startSample, DerivedPartPhysics encA, DerivedPartPhysics encB)
        {
            ApplyMatchedCavity(startSample, encA);
            if (encB != encA) ApplyMatchedCavity(startSample, encB);
        }

        private void ApplyMatchedCavity(int startSample, DerivedPartPhysics enclosure)
        {
            if (enclosure != null && _cavities.TryGetValue(enclosure, out var keys)
                && keys.Count > 0 && keys[0].TimeSec < _config.DurationSec)
                ApplyDynamicCavity(Scratch, _config.SampleRate, keys, startSample);
        }

        public float[] Finish(out int channels)
        {
            float[] raw = _mixer.Finish(out channels);
            if (!_config.EnableReverb && _config.HasExplicitDuration)
            {
                int expectedLen = _config.TotalFrames * channels;
                if (raw.Length > expectedLen)
                {
                    var trimmed = new float[expectedLen];
                    Array.Copy(raw, trimmed, expectedLen);
                    return trimmed;
                }
            }
            return raw;
        }

        private static void ApplyDynamicCavity(float[] dst, int sr, List<CavityApertureKeyframe> keys, int startSample)
        {
            var line = new float[(int)Math.Ceiling(2f * CavityResonator.MaxActiveLengthM / 343f * sr) + 4];
            int write = 0, key = 0;
            float lp = 0f, dc = 0f, radLp = 0f;
            float smooth = DspPrimitives.ComputeOnePoleAlpha(120f, sr);
            float length = MathEx.Clamp(keys[0].EffectiveLengthM, 0.005f, 5f), open = MathEx.Clamp01(keys[0].OpenRatio);
            for (int i = startSample; i < dst.Length; i++)
            {
                float time = i / (float)sr;
                while (key + 1 < keys.Count && keys[key + 1].TimeSec <= time) key++;
                var a = keys[key]; var b = keys[Math.Min(key + 1, keys.Count - 1)];
                float t = MathEx.Clamp01((time - a.TimeSec) / Math.Max(1e-6f, b.TimeSec - a.TimeSec));
                open += smooth * (MathEx.Clamp01(MathEx.Lerp(a.OpenRatio, b.OpenRatio, t)) - open);
                length += smooth * (MathEx.Clamp(MathEx.Lerp(a.EffectiveLengthM, b.EffectiveLengthM, t), 0.005f, 5f) - length);
                float brightness = MathEx.Lerp(0.10f, 0.72f, open), damping = MathEx.Lerp(0.52f, 0.30f, open);
                float apertureRad = (float)Math.Sqrt(open) * MathEx.Lerp(1.0f, 0.48f, open);
                float wetMix = 0.14f * apertureRad;
                float read = write - Math.Max(1f, 2f * length / 343f * sr);
                if (read < 0f) read += line.Length;
                int index = (int)read; float fraction = read - index;
                float delayed = MathEx.Lerp(line[index], line[(index + 1) % line.Length], fraction);
                float lengthAtten = MathEx.Clamp((float)Math.Pow(0.25 / Math.Max(0.02, length), 0.16), 0.55f, 1.35f);
                float cutoff = MathEx.Clamp(MathEx.Lerp(12500f, 1100f, damping) * lengthAtten * MathEx.Lerp(0.85f, 1.25f, brightness), 120f, sr * 0.42f);
                float alpha = DspPrimitives.ComputeOnePoleAlpha(cutoff, sr);
                lp += alpha * (delayed - lp);
                dc += DspPrimitives.ComputeOnePoleAlpha(20f, sr) * (lp - dc);
                float x = MathEx.Sanitize(dst[i]);
                float feedback = MathEx.Clamp(MathEx.Lerp(0.54f, 0.20f, damping), 0.05f, 0.58f);
                float inputScale = MathEx.Clamp((float)Math.Sqrt(Math.Max(0.08f, 1f - feedback * feedback)) * 0.86f, 0.24f, 0.88f);
                float value = x * inputScale - (lp - dc) * feedback;
                line[write] = MathEx.Sanitize(value); write = (write + 1) % line.Length;
                float apertureScale = MathEx.Clamp((float)Math.Pow(0.25 / Math.Max(0.025, length), 0.35), 0.65f, 1.85f);
                float radHz = MathEx.Clamp(MathEx.Lerp(160f, 1450f, brightness) * apertureScale, 40f, sr * 0.35f);
                radLp += DspPrimitives.ComputeOnePoleAlpha(radHz, sr) * (value - radLp);
                float wet = value * MathEx.Lerp(0.62f, 0.26f, brightness)
                    + (value - radLp) * MathEx.Lerp(0.38f, 0.74f, brightness);
                dst[i] = MathEx.Sanitize(x * (1f - wetMix) + wet * wetMix);
            }
        }
    }
}
