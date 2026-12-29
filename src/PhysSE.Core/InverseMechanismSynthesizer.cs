using System;
using static PhysSE.Core.InverseEnclosureSynthesizer;
namespace PhysSE.Core
{
    internal static class InverseMechanismSynthesizer {
        private const float Pi = (float)Math.PI;
        private const float PressureScale = InverseEnergyGain.ReferencePressureScale;
        internal static void SynthesizeSlideEvent(float[] target, int sr, InverseContinuousSlideEvent sl, float durationSec, int seed) {
            float fricTargetPeak = InverseEnergyGain.ComputeFrictionTargetPeak(sl.NormalForceN, sl.PeakSpeedMs);
            if (fricTargetPeak <= 0f) return;
            var a = sl.MovingPart.EquivalentBody.Clone();
            var b = sl.GuidePart.EquivalentBody.Clone();
            b.IsStatic = true;
            if (sl.DurationSec >= 0.025f) AddSlideMotion(target, sr, sl, durationSec, seed);
            int count = InverseEnergyGain.ComputeBoundedLocalSampleCount(sl.StartTimeSec, sl.DurationSec, 0.05f, durationSec, sr);
            if (count <= 0) return;
            var local = new float[count];
            var friction = new FrictionEvent(0f, sl.DurationSec, sl.StartPositionM, sl.EndPositionM,
                Math.Max(0.05f, sl.PeakSpeedMs), Math.Max(0.05f, sl.PeakSpeedMs),
                MathEx.Clamp(sl.NormalForceN / 12f, 0.15f, 2.4f));
            FrictionSynthesizer.SynthesizeFriction(local, sr, friction, a, b, seed, 0f, 0.58f);
            float localPeak = 0f;
            for (int i = 0; i < local.Length; i++) localPeak = Math.Max(localPeak, Math.Abs(local[i]));
            float norm = localPeak > 1e-5f ? Math.Min(fricTargetPeak / localPeak, 1.5f) : 1f;
            int start = Start(sl.StartTimeSec, sr, target.Length);
            for (int i = 0; i < count && start + i < target.Length; i++) {
                float u = i / Math.Max(1f, sl.DurationSec * sr);
                float speed = SlideSpeed(sl, u);
                local[i] *= norm * (float)Math.Sqrt(speed / Math.Max(0.05f, sl.PeakSpeedMs));
                target[start + i] += local[i];
            }
            DerivedPartPhysics hostBoard = (sl.HostEnclosure != null && sl.HostEnclosure.IsHollow) ? sl.HostEnclosure : (sl.MovingPart.IsHollow ? sl.MovingPart : (sl.GuidePart.IsHollow ? sl.GuidePart : null));
            if (hostBoard != null && sl.NormalForceN >= (sl.HostEnclosure != null ? 0.1f : 2f))
                AddSoundboard(target, sr, sl, hostBoard, seed);
        }
        internal static void AddSlideMotion(float[] dst, int sr, InverseContinuousSlideEvent sl, float durationSec, int seed) {
            float railGain = InverseEnergyGain.ComputeRailSlideGain(sl.NormalForceN, sl.PeakSpeedMs);
            if (railGain <= 0f) return;
            int localCount = InverseEnergyGain.ComputeBoundedLocalSampleCount(sl.StartTimeSec, sl.DurationSec, 0.05f, durationSec, sr);
            if (localCount <= 0) return;
            var a = sl.MovingPart.EquivalentBody;
            var b = sl.GuidePart.EquivalentBody;
            var keys = new System.Collections.Generic.List<SliderKeyframe> { new SliderKeyframe(0f, 0f) };
            float integratedDist = 0f;
            for (int k = 1; k <= 12; k++) {
                integratedDist += (SlideSpeed(sl, (k - 1) / 12f) + SlideSpeed(sl, k / 12f))
                    * 0.5f * sl.DurationSec / 12f;
                keys.Add(new SliderKeyframe(sl.DurationSec * k / 12f, integratedDist));
            }
            float totalTravelM = sl.TravelDistanceM > 1e-5f ? sl.TravelDistanceM : Math.Max(0.005f, integratedDist);
            if (integratedDist > 0f)
                for (int k = 1; k < keys.Count; k++)
                    keys[k] = new SliderKeyframe(keys[k].TimeSec, k == 12 ? totalTravelM
                        : Math.Min(totalTravelM, keys[k].PositionM / integratedDist * totalTravelM));
            var motion = new MechanismMotionRecipe {
                MinPositionM = 0f, MaxPositionM = totalTravelM, Keyframes = keys, EndContact = null,
                Friction = new AtomicLayer {
                    Kind = AtomicPrimitiveKind.RailSlide,
                    MaterialA = sl.MovingPart.Spec.Material, MaterialB = sl.GuidePart.Spec.Material,
                    ShapeA = sl.MovingPart.Spec.Shape, ShapeB = sl.GuidePart.Spec.Shape,
                    SizeAMm = MathEx.Clamp(sl.MovingPart.LocalRimContactScaleM * 1800f, 18f, 110f),
                    SizeBMm = MathEx.Clamp(b.Size * 1000f, 24f, 1800f),
                    WallThicknessBMm = sl.GuidePart.IsHollow ? sl.GuidePart.EffectiveWallM * 1000f : -1f,
                    NormalLoad = MathEx.Clamp01(0.22f + 0.42f * (float)Math.Log10(1.0 + sl.NormalForceN * 0.18)),
                    Roughness = a.Roughness, Unevenness = Math.Max(a.Unevenness, b.Unevenness),
                    SupportDecayMs = sl.GuidePart.DerivedSupportDecayMs,
                    Gain = railGain
                }
            };
            var recipe = new AtomicRecipe { Seed = seed, DurationSec = sl.DurationSec, Channels = 1,
                SampleRate = sr, ListenerDistanceM = 0f, ReverbMix = 0f, AutoNormalize = false,
                TrimSilence = false, SliderMotion = motion };
            var local = new float[localCount];
            AtomicRecipeSynthesizer.Synthesize(local, 1, sr, recipe);
            int start = Start(sl.StartTimeSec, sr, dst.Length);
            for (int i = 0; i < local.Length && start + i < dst.Length; i++) dst[start + i] += local[i];
        }
        internal static float SlideSpeed(InverseContinuousSlideEvent sl, float u) {
            float t = MathEx.Clamp01(u < 0.4f ? u / 0.4f : (u - 0.4f) / 0.6f);
            t = t * t * (3f - 2f * t);
            return Math.Max(0f, u < 0.4f ? MathEx.Lerp(sl.InitialSpeedMs, sl.PeakSpeedMs, t)
                : MathEx.Lerp(sl.PeakSpeedMs, sl.TerminalSpeedMs, t));
        }
        internal static void AddSoundboard(float[] dst, int sr, InverseContinuousSlideEvent sl, DerivedPartPhysics hostBoard, int seed) {
            var rng = new DeterministicRng(seed);
            var pink = new PinkNoiseFilter();
            var modes = new SvfFilter[6];
            var p = hostBoard;
            float transmissionGain = 1f;
            if (sl.HostEnclosure != null && sl.HostEnclosure.IsHollow
                && sl.HostEnclosure != sl.MovingPart && sl.HostEnclosure != sl.GuidePart) {
                float z1 = sl.GuidePart.DrivingPointImpedanceNsPerM;
                float z2 = sl.HostEnclosure.DrivingPointImpedanceNsPerM;
                float transmission = 2f * (float)Math.Sqrt(z1 * z2) / Math.Max(1e-5f, z1 + z2);
                transmissionGain += 0.5f * transmission;
            }
            for (int k = 0; k < modes.Length; k++) {
                float fundamental = k < 3 ? p.PanelFreqXzHz : p.PanelFreqXyHz;
                modes[k].SetCoefficients(MathEx.Clamp(fundamental * (1.15f + (k % 3) * 0.95f), 190f, 1450f), 1.45f + k * 0.18f, sr);
            }
            int start = Start(sl.StartTimeSec, sr, dst.Length);
            int count = Math.Min(dst.Length - start, (int)(sl.DurationSec * sr));
            float travel = 0f, pulse = 0f;
            float meanSpeed = Math.Max(0.001f, 0.2f * sl.InitialSpeedMs + 0.5f * sl.PeakSpeedMs + 0.3f * sl.TerminalSpeedMs);
            for (int i = 0; i < count; i++) {
                float u = i / Math.Max(1f, sl.DurationSec * sr), speed = SlideSpeed(sl, u);
                travel += speed / sr;
                float uPos = MathEx.Clamp01(travel / (meanSpeed * sl.DurationSec));
                float rough = pink.Process(rng.NextFloat() * 2f - 1f);
                float rate = speed / Math.Max(0.0003f, sl.RailClearanceM + 0.0005f);
                pulse *= 0.82f;
                if (rng.NextFloat() < Math.Min(0.25f, rate / sr)) pulse += rng.NextFloat() * 2f - 1f;
                float force = (float)Math.Sqrt(Math.Max(0.1f, sl.NormalForceN) / 12.0f)
                    * (float)Math.Sqrt(speed) * (0.12f * rough + pulse);
                float sum = 0;
                for (int k = 0; k < modes.Length; k++) {
                    float phi = (float)Math.Sin(Pi * (k % 3 + 1) * (0.08f + 0.84f * uPos));
                    sum += modes[k].ProcessBandPassUnity(force * phi) * phi / (k + 1f);
                }
                float envelope = MathEx.Clamp01(i / (0.015f * sr)) * MathEx.Clamp01((count - 1 - i) / (0.02f * sr));
                dst[start + i] += PressureScale * sum * envelope * 0.012f * transmissionGain;
            }
        }
        internal static void SynthesizeRotaryRatchetEvent(float[] target, int sr, InverseRotaryRatchetEvent rr, int seed) {
            if (rr.DetentTimesSec == null || rr.DetentTimesSec.Count == 0) return;
            var pawl = rr.StatorPart.EquivalentBody.Clone();
            pawl.Hardness = MathEx.Clamp(pawl.Hardness * 0.78f, 0.35f, 0.74f);
            pawl.Size = MathEx.Clamp(rr.StatorPart.EquivalentBody.Size * 0.90f, 0.012f, 0.08f);
            var rotor = rr.RotorPart.EquivalentBody.Clone();
            rotor.Hardness = MathEx.Clamp(rotor.Hardness * 0.80f, 0.35f, 0.76f);
            rotor.IsStatic = true;
            float effSup = MathEx.Clamp(0.48f - 0.12f * pawl.Resonance, 0.28f, 0.58f);
            float jointDamp = 0.55f * rr.TorqueLoadRatio;
            float stiff = MathEx.Clamp01(((float)Math.Log10(Math.Max(0.05, rr.StatorPart.MaterialDef.YoungsModulusGpa)) + 1f) / 3.65f);
            float pitchScale = MathEx.Clamp(0.022f / Math.Max(0.014f, pawl.Size), 0.65f, 1.25f);
            float hostTrans = 0f;
            if (rr.HostEnclosure != null && rr.HostEnclosure.IsHollow && rr.HostEnclosure != rr.RotorPart && rr.HostEnclosure != rr.StatorPart) {
                float z1 = rr.StatorPart.DrivingPointImpedanceNsPerM;
                float z2 = rr.HostEnclosure.DrivingPointImpedanceNsPerM;
                hostTrans = 2f * (float)Math.Sqrt(z1 * z2) / Math.Max(1e-5f, z1 + z2);
            }
            for (int c = 0; c < rr.DetentTimesSec.Count; c++) {
                float tClick = rr.DetentTimesSec[c];
                float vClick = rr.DetentSpeedsMs[c];
                float vEff = MathEx.Clamp(vClick, 0.02f, 6.0f);
                float lowScale = vEff < 0.25f ? vEff / 0.25f : 1f;
                ModalSynthesizer.SynthesizeImpactPair(target, sr, new ImpactEvent(tClick, rr.ContactPositionM, Vec3.UnitY, vEff, 0.3f,
                    0.42f * (0.65f + 0.55f * rr.TorqueLoadRatio) * lowScale, usesStrictContact: true, bodyCenterA: null, bodyCenterB: null), pawl, rotor, seed + c * 97, effSup, jointDamp);
                MechanismSynthesizer.SynthesizeLatchMechanism(target, sr, tClick,
                    MathEx.Clamp(0.028f * (vEff / 2.2f) * (0.45f + 0.55f * stiff), 0.008f, 0.075f) * lowScale, pitchScale, effSup, seed + c * 151 + 19);
                if (hostTrans > 1e-4f) {
                    var clickEv = new InverseImpactContactEvent {
                        TimeSec = tClick, Striker = rr.RotorPart, Receiver = rr.StatorPart, HostEnclosure = rr.HostEnclosure,
                        NormalSpeedMs = vClick, EffectiveMassKg = Math.Min(rr.StatorPart.MassKg, rr.RotorPart.MassKg) * 0.55f,
                        ImpulseNs = Math.Min(rr.StatorPart.MassKg, rr.RotorPart.MassKg) * 0.55f * vClick * 1.4f,
                        SealedRatioAtImpact = rr.SealedRatio, PreloadRatio = rr.TorqueLoadRatio,
                        IsElasticSnapRelease = true, ContactPositionM = rr.ContactPositionM
                    };
                    Synthesize3DHollowEnclosure(target, sr, clickEv, rr.HostEnclosure, ContactTime(clickEv), 1.15f * hostTrans, seed + c * 53 + 7);
                }
            }
        }
        internal static void SynthesizeElasticRingEvent(float[] target, int sr, InverseElasticRingEvent er, float durationSec, int seed) {
            bool fastened = er.ElasticPart.Spec.Support.Kind == InverseSupportKind.FastenedToParent;
            float minD = Math.Min(er.ElasticPart.Spec.DimensionsM.X, Math.Min(er.ElasticPart.Spec.DimensionsM.Y, er.ElasticPart.Spec.DimensionsM.Z));
            float maxD = Math.Max(er.ElasticPart.Spec.DimensionsM.X, Math.Max(er.ElasticPart.Spec.DimensionsM.Y, er.ElasticPart.Spec.DimensionsM.Z));
            float slend = 1f - MathEx.Clamp01((minD / Math.Max(0.002f, maxD)) / 0.25f);
            float maxDecay = fastened ? MathEx.Lerp(26f, 88f, slend) : MathEx.Lerp(45f, 150f, slend);
            float decayMs = MathEx.Clamp(er.SupportDecayMs * 0.55f, 14f, maxDecay);
            float clipSec = MathEx.Clamp(decayMs * 0.0045f + 0.06f, 0.08f, 0.65f);
            float amp = InverseEnergyGain.ComputeElasticRingAmplitude(er.SpringMix, er.EnergyJ);
            if (amp <= 0f) return;
            int start = Start(er.TimeSec, sr, target.Length);
            int localCount = InverseEnergyGain.ComputeBoundedLocalSampleCount(er.TimeSec, clipSec, 0.02f, durationSec, sr);
            if (localCount <= 0) return;
            var local = new float[localCount];
            var recipe = new AtomicRecipe {
                DurationSec = clipSec, Channels = 1, SampleRate = sr, AutoNormalize = false, TrimSilence = false,
                ListenerDistanceM = 0f, ReverbMix = 0f, Seed = seed
            };
            recipe.Layers.Add(new AtomicLayer {
                Kind = AtomicPrimitiveKind.CoilSpring, MaterialA = er.ElasticPart.Spec.Material,
                SpeedMs = er.ReleaseSpeedMs > 0f ? er.ReleaseSpeedMs : MathEx.Clamp((float)Math.Sqrt(2.0 * Math.Max(0f, er.EnergyJ) / Math.Max(1e-5, 0.33f * er.ElasticPart.MassKg)), 0.05f, 20f),
                SizeAMm = er.CoilSizeMm, FreqStartHz = er.NaturalFreqHz, NormalLoad = er.Tension,
                DecayMs = decayMs, Resonance = MathEx.Clamp(er.ElasticPart.EquivalentBody.Resonance * 0.65f, 0.08f, 0.45f),
                AttackMs = 1.0f, Gain = amp, DurationSec = clipSec
            });
            AtomicRecipeSynthesizer.Synthesize(local, 1, sr, recipe);
            for (int i = 0; i < local.Length && start + i < target.Length; i++) target[start + i] += local[i];
        }
        internal static void AddAir(float[] dst, int sr, InverseAirDisplacementEvent ev, int seed) {
            if (ev.DurationSec <= 0f) return;
            var rng = new DeterministicRng(seed);
            float gapHz = Math.Max(85f, ev.GapCharacteristicHz);
            var bp = new SvfFilter(); bp.SetCoefficients(gapHz, 0.75f, sr);
            var lp = new SvfFilter(); lp.SetCoefficients(gapHz * 2f, 0.75f, sr);
            float onset = ev.PeakTimeSec - ev.DurationSec * 0.5f;
            int first = Math.Max(0, (int)(onset * sr));
            int end = Math.Min(dst.Length, (int)((onset + ev.DurationSec) * sr));
            for (int i = first; i < end; i++) {
                float phase = MathEx.Clamp01((i / (float)sr - onset) / ev.DurationSec);
                float env = (float)Math.Sin(Pi * phase); env *= env;
                float x = env * (1f + 0.25f * (rng.NextFloat() * 2f - 1f));
                dst[i] += PressureScale * 0.42f * ev.DisplacedFlowM3PerSec * lp.ProcessLowPass(bp.ProcessBandPassUnity(x));
            }
        }
        internal static float RatchetWork(InverseRotaryRatchetEvent ev) {
            float work = 0f;
            foreach (float speed in ev.DetentSpeedsMs)
                work += InverseEnergyGain.ComputeContactDissipatedWorkJ(Math.Min(ev.RotorPart.MassKg, ev.StatorPart.MassKg) * 0.55f, speed);
            return work;
        }
        internal static float AirDisplacementWork(InverseAirDisplacementEvent ev) {
            float length = 343f / Math.Max(85f, ev.GapCharacteristicHz);
            float flow = Math.Max(0f, ev.DisplacedFlowM3PerSec);
            return 1.225f * 343f * flow * flow / (length * length) * Math.Max(0f, ev.DurationSec);
        }
    }
}
