using System;

namespace PhysSE.Core
{
    internal static class InverseEnclosureSynthesizer
    {
        private const float Pi = (float)Math.PI;
        private const float PressureScale = InverseEnergyGain.ReferencePressureScale;
        internal static void Synthesize3DHollowEnclosure(float[] dst, int sr, InverseImpactContactEvent ev, DerivedPartPhysics part, float tau, float gain, int seed) {
            var d = part.Spec.DimensionsM;
            float loss = MathEx.Clamp01(part.MaterialDef.BaseDamping / 58f * 0.72f + part.MaterialDef.ViscoelasticLoss * 0.90f);
            float support = ModalSynthesizer.ComputeSupportSigma(part.DerivedSupportDecayMs);
            float stiff = MathEx.Clamp01(((float)Math.Log10(Math.Max(0.05, part.MaterialDef.YoungsModulusGpa)) + 1f) / 3.65f);
            AddBroadbandHollowBody(dst, sr, ev, part, tau, gain, loss, stiff, support, seed);
            float maxDim = Math.Max(d.X, Math.Max(d.Y, d.Z));
            if (maxDim >= 0.22f && part.EffectiveWallM / maxDim < 0.014f && loss < 0.22f)
                AddDiffuseCloud(dst, sr, ev, part, gain, loss, support, seed);
        }
        internal static void AddBroadbandHollowBody(float[] dst, int sr, InverseImpactContactEvent ev, DerivedPartPhysics part, float tau, float gain, float loss, float stiff, float support, int seed) {
            var d = part.Spec.DimensionsM;
            float dx = Math.Max(0.001f, d.X), dy = Math.Max(0.001f, d.Y), dz = Math.Max(0.001f, d.Z);
            bool isPointHostExc = ev.IsElasticSnapRelease && part == ev.HostEnclosure;
            float tauSeat = isPointHostExc ? MathEx.Clamp(tau * 1.6f, 0.00020f, 0.0014f) : MathEx.Clamp(tau + 0.0014f * Math.Max(dx, dz) / Math.Max(0.25f, ev.NormalSpeedMs), 0.0008f, 0.0055f);
            float excDur = tauSeat * 3.2f;
            float fExc = MathEx.Clamp((1.65f / tauSeat) * (0.42f + 0.88f * stiff) * (1f - 0.25f * loss), 520f, 3600f);
            float alpha = DspPrimitives.ComputeOnePoleAlpha(fExc, sr);
            var modes = new SvfFilter[10]; Span<float> weights = stackalloc float[10];
            weights.Clear(); float minSigma = float.MaxValue;
            float wallSupMul = part.Spec.Support.Kind == InverseSupportKind.RestingOnSurface ? 0.30f : 0.62f;
            var rng = new DeterministicRng(seed);
            for (int k = 0; k < 10; k++) {
                float f, q, weight;
                if (k < 6) {
                    int face = k / 2; bool second = (k & 1) != 0;
                    float a = face == 2 ? dz : dx, b = face == 0 ? dz : dy;
                    float area = face == 0 ? part.PanelAreaXzM2 : face == 1 ? part.PanelAreaXyM2 : part.PanelAreaYzM2;
                    float plate = face == 0 ? part.PanelFreqXzHz : face == 1 ? part.PanelFreqXyHz : part.PanelFreqYzHz;
                    float f11 = (float)Math.Sqrt(plate * plate + ev.SealedRatioAtImpact * part.EnclosedAirSpringFreqHz * part.EnclosedAirSpringFreqHz);
                    float f21 = plate * (4f / (a * a) + 1f / (b * b)) / (1f / (a * a) + 1f / (b * b));
                    f = second ? f21 : f11;
                    float eta = 0.016f + loss * 0.14f + ev.PreloadRatio * 0.032f + (second ? 0.012f : 0f);
                    float sigma = Pi * f * eta + support * wallSupMul * (second ? 0.95f : 0.72f);
                    q = MathEx.Clamp(Pi * f / Math.Max(6.5f, sigma), 1.8f, 12.5f);
                    float ka = Pi * f * (float)Math.Sqrt(Math.Max(0f, area)) / 343f;
                    float rad = second ? ka * ka / (0.48f + ka * ka) : ka * ka / (0.35f + ka * ka);
                    float hertz = 1f / (1f + f * f / (fExc * fExc));
                    float localArea = isPointHostExc ? Math.Min(area, 0.030f) : area;
                    float modalMass = Math.Max(1e-4f, part.SurfaceMassDensityKgM2 * localArea * 0.25f);
                    weight = (ev.ImpulseNs / modalMass) * area * rad * hertz * (second ? 0.52f : 1f) * (rng.NextFloat() < 0.5f ? -1f : 1f);
                }
                else {
                    if (part.CavityVolumeM3 <= 1e-6f) continue;
                    float lx = Math.Max(0.02f, dx - 2f * part.EffectiveWallM);
                    float ly = Math.Max(0.02f, dy - part.EffectiveBottomWallM);
                    float lz = Math.Max(0.02f, dz - 2f * part.EffectiveWallM);
                    f = k == 6 ? 343f / (2f * lx) : k == 7 ? 343f / (2f * lz) : k == 8 ? 343f / (2f * ly) : 171.5f * (float)Math.Sqrt(1f / (lx * lx) + 1f / (lz * lz));
                    f *= MathEx.Lerp(1f, 0.86f, ev.SealedRatioAtImpact);
                    q = MathEx.Clamp(MathEx.Lerp(8.5f, 2.6f, loss) * MathEx.Lerp(0.62f, 1.15f, ev.SealedRatioAtImpact), 1.8f, 10.5f);
                    float area = 2f * (dx * dz + dx * dy + dy * dz);
                    float ka = Pi * f * (float)Math.Sqrt(area) / 343f;
                    float effBodyMass = isPointHostExc ? Math.Min(part.MassKg, Math.Max(0.035f, part.SurfaceMassDensityKgM2 * 0.035f)) : part.MassKg;
                    weight = area * ev.ImpulseNs / Math.Max(0.04f, effBodyMass) * ka * ka / (0.35f + ka * ka) * (0.30f + 0.70f * ev.SealedRatioAtImpact) * (rng.NextFloat() < 0.5f ? -1f : 1f);
                }
                if (isPointHostExc && k >= 6) weight *= 2.2f;
                if (!MathEx.IsFinite(f) || f < 20f || f >= sr * 0.42f) continue;
                modes[k].SetCoefficients(f, q, sr); weights[k] = MathEx.Sanitize(weight);
                minSigma = Math.Min(minSigma, Pi * f / q);
            }
            if (minSigma == float.MaxValue) minSigma = 4.5f;
            int start = Start(ev.TimeSec, sr, dst.Length);
            int count = Math.Min(dst.Length - start, (int)(sr * MathEx.Clamp(7.5f / minSigma, 0.14f, 1.25f)));
            float weightSum = 0f;
            for (int k = 0; k < 10; k++) weightSum += Math.Abs(weights[k]);
            float bodyAmp = PressureScale * 1.65f * gain * MathEx.Clamp((float)Math.Pow(Math.Max(0f, weightSum), 0.72), 0f, 2.2f);
            float invWeightSum = weightSum > 1e-7f ? 1f / weightSum : 0f;
            var scatterHp = new SvfFilter(); scatterHp.SetCoefficients(180f, 0.707f, sr);
            float drive = 0f;
            for (int i = 0; i < count; i++) {
                float t = i / (float)sr, force = 0f;
                if (t < excDur) {
                    float u = t / excDur, v = t / tauSeat;
                    float sn = (float)Math.Sin(Pi * u), cs = (float)Math.Cos(Pi * u);
                    float envelope = (float)Math.Exp(-v / 1.35f);
                    float pulse = (1.5f * Pi / 3.2f * (float)Math.Sqrt(Math.Max(0f, sn)) * cs - (float)Math.Pow(Math.Max(0f, sn), 1.5f) / 1.35f) * envelope;
                    force = pulse + rng.NextGaussian() * sn * envelope;
                }
                drive = MathEx.Sanitize(drive + alpha * (force - drive)); float sum = 0f;
                for (int k = 0; k < 10; k++)
                    if (weights[k] != 0f) sum += MathEx.Sanitize(modes[k].ProcessBandPassNoiseNorm(drive)) * weights[k] * invWeightSum;
                sum += MathEx.Sanitize(scatterHp.ProcessHighPass(drive * 0.26f * (0.35f + 0.65f * loss)));
                dst[start + i] = MathEx.Sanitize(dst[start + i] + bodyAmp * MathEx.Sanitize(sum));
            }
        }
        internal static void SynthesizeSupportSurfaceRecoil(float[] dst, int sr, InverseImpactContactEvent ev, float tau, float scale = 1f) {
            float impulse = ev.VerticalSupportImpulseNs * ev.Receiver.SupportMomentumTransferRatio;
            float f = ev.Receiver.SupportFundamentalHz;
            if (ev.Receiver.Spec.Support.Kind == InverseSupportKind.FastenedToParent && ev.HostEnclosure != null && ev.HostEnclosure.SupportMomentumTransferRatio > 1e-4f) {
                impulse = ev.VerticalSupportImpulseNs * ev.HostEnclosure.SupportMomentumTransferRatio * 0.40f;
                f = ev.HostEnclosure.SupportFundamentalHz;
            }
            if (impulse <= 1e-4f) return; var modes = new SvfFilter[3];
            modes[0].SetCoefficients(f, 4.6f, sr);
            modes[1].SetCoefficients(f * 1.48f, 3.4f, sr);
            modes[2].SetCoefficients(f * 2.15f, 2.4f, sr);
            float alpha = DspPrimitives.ComputeOnePoleAlpha(f * 2.1f, sr), lp = 0f;
            int start = Start(ev.TimeSec, sr, dst.Length);
            float width = Math.Max(0.001f, tau);
            for (int i = 0; i < Math.Min(dst.Length - start, (int)(0.4f * sr)); i++) {
                float u = i / (sr * width);
                float drive = u < 12f ? (1f - u) * (float)Math.Exp(-u) : 0f;
                float value = 0f;
                for (int k = 0; k < 3; k++) value += modes[k].ProcessBandPassNoiseNorm(drive) / (k + 1f);
                value *= (float)Math.Exp(-(i / (float)sr) / 0.135f);
                lp = MathEx.Sanitize(lp + alpha * (value - lp));
                dst[start + i] = MathEx.Sanitize(dst[start + i] + PressureScale * impulse * lp * 36.0f * scale);
            }
        }
        internal static void AddDiffuseCloud(float[] dst, int sr, InverseImpactContactEvent ev, DerivedPartPhysics p, float gain, float loss, float support, int seed) {
            var rng = new DeterministicRng(seed);
            float span = Math.Max(p.Spec.DimensionsM.X, Math.Max(p.Spec.DimensionsM.Y, p.Spec.DimensionsM.Z));
            var lines = new float[4][]; var pos = new int[4]; var state = new float[4];
            var taps = new float[4]; var feedback = new float[4];
            float sigma = Math.Max(6.2f, support * 0.32f + loss * 85f);
            for (int k = 0; k < 4; k++) {
                int len = Math.Max(7, (int)(sr * span / 343f * (2.1f + k * 0.73f)));
                lines[k] = new float[len];
                feedback[k] = (float)Math.Exp(-sigma * len / sr);
            }
            var hp = new SvfFilter(); hp.SetCoefficients(105f, 0.71f, sr);
            float alpha = DspPrimitives.ComputeOnePoleAlpha(3400f, sr);
            int start = Start(ev.TimeSec, sr, dst.Length);
            int count = Math.Min(dst.Length - start, (int)(sr * 10f / sigma));
            for (int i = 0; i < count; i++) {
                float sum = 0;
                for (int k = 0; k < 4; k++) { state[k] = MathEx.Sanitize(state[k] + alpha * (lines[k][pos[k]] - state[k])); taps[k] = state[k]; sum += taps[k]; }
                float input = i < sr * 0.004f ? (rng.NextFloat() * 2f - 1f) * (1f - i / (sr * 0.004f)) : 0f;
                for (int k = 0; k < 4; k++) {
                    float h = k == 0 ? sum : k == 1 ? taps[0] - taps[1] + taps[2] - taps[3] : k == 2 ? taps[0] + taps[1] - taps[2] - taps[3] : taps[0] - taps[1] - taps[2] + taps[3];
                    lines[k][pos[k]] = MathEx.Sanitize(input * 0.25f + h * 0.5f * feedback[k]);
                    pos[k] = (pos[k] + 1) % lines[k].Length;
                }
                dst[start + i] = MathEx.Sanitize(dst[start + i] + hp.ProcessHighPass(sum) * PressureScale * gain * Math.Min(2.4f, ev.ImpulseNs) * 0.088f);
            }
        }
        internal static void AddContactAndShell(float[] target, int sr, InverseImpactContactEvent ev, int seed) {
            var a = ev.Striker.EquivalentBody; var b = ev.Receiver.EquivalentBody;
            bool isDistributedRim = !ev.IsElasticSnapRelease && (ev.Striker.IsHollow || ev.Receiver.IsHollow) && Math.Min(a.Size, b.Size) >= 0.09f;
            bool isHollowSnapLip = ev.IsElasticSnapRelease && (ev.Striker.IsHollow || ev.Receiver.IsHollow) && Math.Min(a.Size, b.Size) >= 0.09f;
            float tauRim = 0f, pairStiff = 0f, pairLoss = 0f;
            if (isDistributedRim) {
                float tol = ev.Striker.Spec.GeometricToleranceM + ev.Receiver.Spec.GeometricToleranceM;
                float span = Math.Max(ev.Receiver.Spec.DimensionsM.X, ev.Receiver.Spec.DimensionsM.Z);
                tauRim = MathEx.Clamp((tol + 0.0016f * span) / Math.Max(0.20f, ev.NormalSpeedMs), 0.0009f, 0.0050f);
                double eA = Math.Max(0.05, ev.Striker.MaterialDef.YoungsModulusGpa);
                double eB = Math.Max(0.05, ev.Receiver.MaterialDef.YoungsModulusGpa);
                float eEq = (float)(2.0 * eA * eB / (eA + eB));
                pairStiff = MathEx.Clamp01(((float)Math.Log10(Math.Max(0.05, eEq)) + 1.0f) / 3.65f);
                pairLoss = MathEx.Clamp01(0.5f * ((ev.Striker.MaterialDef.BaseDamping + ev.Receiver.MaterialDef.BaseDamping) / 58f * 0.72f + (ev.Striker.MaterialDef.ViscoelasticLoss + ev.Receiver.MaterialDef.ViscoelasticLoss) * 0.90f));
            }
            float localScaleM = ev.Striker.IsHollow && ev.Receiver.IsHollow ? Math.Min(ev.Striker.LocalRimContactScaleM, ev.Receiver.LocalRimContactScaleM) : ev.Striker.LocalRimContactScaleM;
            float clipSec = MathEx.Clamp(0.18f + Math.Max(0.05f, ev.Receiver.DerivedSupportDecayMs * 0.0010f), 0.22f, 1.10f);
            float massPart = (float)Math.Pow(MathEx.Clamp(ev.EffectiveMassKg / Math.Max(1e-5f, ev.Striker.MassKg), 0.04f, 1.2f), 0.42);
            float lowVelScale = ev.NormalSpeedMs < 0.30f ? ev.NormalSpeedMs / 0.30f : 1f;
            float radScale = MathEx.Clamp((float)Math.Pow(Math.Max(0.008f, localScaleM) / 0.028f, 0.45), 0.48f, 1.10f);
            var recipe = new AtomicRecipe { Seed = seed, DurationSec = clipSec, Channels = 1, SampleRate = sr, ListenerDistanceM = 0f, ReverbMix = 0f, AutoNormalize = false, TrimSilence = false };
            recipe.Layers.Add(new AtomicLayer {
                Kind = ev.IsElasticSnapRelease || ev.Striker.IsHollow || ev.Receiver.IsHollow || Math.Min(a.Size, b.Size) < 0.09f ? AtomicPrimitiveKind.MechLatch : AtomicPrimitiveKind.MaterialImpact, TimeSec = 0f, DurationSec = 0.06f, MaterialA = ev.Striker.Spec.Material, MaterialB = ev.Receiver.Spec.Material, ShapeA = ev.Striker.Spec.Shape, ShapeB = ev.Receiver.Spec.Shape, SizeAMm = MathEx.Clamp(localScaleM * 1000f, 4f, 180f), SizeBMm = MathEx.Clamp(b.Size * 1000f, 6f, 2000f), WallThicknessAMm = ev.Striker.IsHollow ? ev.Striker.EffectiveWallM * 1000f : -1f, WallThicknessBMm = ev.Receiver.IsHollow ? ev.Receiver.EffectiveWallM * 1000f : -1f, SpeedMs = ev.IsElasticSnapRelease && !isHollowSnapLip ? MathEx.Clamp(ev.NormalSpeedMs * 1.12f, 0.10f, 11.5f) : MathEx.Clamp(ev.NormalSpeedMs * (ev.IsElasticSnapRelease ? 1.45f : 1.35f), 0.10f, 18f), NormalLoad = MathEx.Clamp01(ev.PreloadRatio), SupportDecayMs = ev.Receiver.DerivedSupportDecayMs, Hardness = a.Hardness, Resonance = a.Resonance, Roughness = a.Roughness, HardnessB = b.Hardness, ResonanceB = b.Resonance, RoughnessB = b.Roughness, Unevenness = Math.Max(a.Unevenness, b.Unevenness), AttackMs = isDistributedRim ? MathEx.Clamp(tauRim * 1000f * MathEx.Lerp(0.95f, 0.45f, pairStiff), 0.55f, 3.2f) : isHollowSnapLip ? MathEx.Clamp(ContactTime(ev) * 1000f * 0.65f, 0.30f, 1.5f) : -1f, Gain = isDistributedRim ? MathEx.Clamp(0.24f * massPart * lowVelScale, 0.004f, 0.42f) : isHollowSnapLip ? MathEx.Clamp(0.36f * massPart * lowVelScale, 0.01f, 0.54f) : ev.IsElasticSnapRelease ? MathEx.Clamp(0.16f * massPart * lowVelScale * radScale, 0.005f, 0.28f) : MathEx.Clamp(0.46f * massPart * lowVelScale, 0.006f, 1.15f)
            }); var local = new float[(int)Math.Ceiling(clipSec * sr)];
            AtomicRecipeSynthesizer.Synthesize(local, 1, sr, recipe);
            var d = ev.Receiver.Spec.DimensionsM;
            float maxDimB = Math.Max(d.X, Math.Max(d.Y, d.Z));
            if (ev.HostEnclosure != null && ev.Receiver.Spec.Support.Kind == InverseSupportKind.FastenedToParent) {
                float hostMax = Math.Max(ev.HostEnclosure.Spec.DimensionsM.X, Math.Max(ev.HostEnclosure.Spec.DimensionsM.Y, ev.HostEnclosure.Spec.DimensionsM.Z));
                maxDimB = Math.Max(maxDimB, Math.Min(hostMax, 0.26f) * 0.55f);
            }
            float fBaffle = MathEx.Clamp(343f / (2f * Pi * 1.15f * Math.Max(0.01f, maxDimB)), 82f, 1400f);
            var hp = new SvfFilter(); hp.SetCoefficients(fBaffle, 0.707f, sr);
            float lpAlpha = isDistributedRim ? DspPrimitives.ComputeOnePoleAlpha(MathEx.Clamp( (1.85f / tauRim) * (0.42f + 1.25f * pairStiff * pairStiff) * (1f - 0.22f * pairLoss), 750f, 3800f), sr) : 0f;
            float lp = 0f; int start = Start(ev.TimeSec, sr, target.Length);
            for (int i = 0; i < local.Length && start + i < target.Length; i++) {
                float value = MathEx.Sanitize(hp.ProcessHighPass(MathEx.Sanitize(local[i])));
                if (isDistributedRim) { lp = MathEx.Sanitize(lp + lpAlpha * (value - lp)); value = lp; }
                target[start + i] = MathEx.Sanitize(target[start + i] + value);
            }
        }
        internal static float ContactTime(InverseImpactContactEvent ev) {
            double mass = ev.EffectiveMassKg * ev.Receiver.MassKg / Math.Max(1e-7f, ev.EffectiveMassKg + ev.Receiver.MassKg);
            double ea = Math.Max(0.01, ev.Striker.MaterialDef.YoungsModulusGpa) * 1e9;
            double eb = Math.Max(0.01, ev.Receiver.MaterialDef.YoungsModulusGpa) * 1e9;
            double modulus = 1.0 / (0.91 / ea + 0.91 / eb);
            double radius = Math.Max(0.0001, Math.Min(ev.Striker.EquivalentBody.Size, ev.Receiver.EquivalentBody.Size) * 0.25);
            return MathEx.Clamp((float)(2.87 * Math.Pow(mass * mass / Math.Max(1e-12, radius * modulus * modulus * ev.NormalSpeedMs), 0.2)), 0.000018f, 0.018f);
        }
        internal static int Start(float time, int sr, int length) => MathEx.Clamp((int)(time * sr), 0, length);
        internal static void Sanitize(float[] samples, int startSample = 0) {
            for (int i = startSample; i < samples.Length; i++) samples[i] = MathEx.Sanitize(samples[i]);
        }
        internal static float EventFade(int i, int count, int sr, float attack, float release) {
            float a = MathEx.Clamp01(i / (attack * sr));
            float b = MathEx.Clamp01((count - 1 - i) / (release * sr));
            return a * a * (3f - 2f * a) * b * b * (3f - 2f * b);
        }
        internal static void AddPhysicalLocal(float[] target, float[] local, int sr, float time) {
            double sum = 0, windowSum = 0;
            for (int i = 0; i < local.Length; i++) {
                local[i] = MathEx.Sanitize(local[i]); sum += local[i];
                windowSum += Math.Sin(Math.PI * i / Math.Max(1, local.Length - 1));
            }
            int start = Start(time, sr, target.Length);
            for (int i = 0; i < local.Length && start + i < target.Length; i++) {
                float dc = windowSum > 0 ? (float)(sum / windowSum * Math.Sin(Math.PI * i / Math.Max(1, local.Length - 1))) : 0f;
                target[start + i] = MathEx.Sanitize(target[start + i] + local[i] - dc);
            }
        }
        internal struct PourResonator {
            private float g, k, dg, dk, s1, s2;
            public void Ramp(float fromHz, float toHz, float fromQ, float toQ, int count, int sr) {
                g = (float)Math.Tan(Pi * MathEx.Clamp(MathEx.Sanitize(fromHz), 20f, sr * 0.4f) / sr);
                float end = (float)Math.Tan(Pi * MathEx.Clamp(MathEx.Sanitize(toHz), 20f, sr * 0.4f) / sr);
                k = 1f / fromQ; dg = (end - g) / count; dk = (1f / toQ - k) / count;
            }
            public float Process(float x) {
                float a = 1f / (1f + g * (g + k));
                float v1 = a * (s1 + g * (x - s2)); float v2 = s2 + g * v1;
                s1 = MathEx.Sanitize(2f * v1 - s1); s2 = MathEx.Sanitize(2f * v2 - s2);
                float result = MathEx.Sanitize(k * v1); g += dg; k += dk; return result;
            }
        }
    }
}
