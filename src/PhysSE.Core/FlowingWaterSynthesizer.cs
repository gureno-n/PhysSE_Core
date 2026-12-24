using System;

namespace PhysSE.Core
{
    [Serializable]
    public sealed class FlowingWaterParams
    {
        /// <summary>Mean downstream velocity [m/s]. Zero velocity produces silence.</summary>
        public float FlowSpeedMs = 0.85f;
        /// <summary>Mean free-surface flow depth [m].</summary>
        public float WaterDepthM = 0.12f;
        /// <summary>Downstream bed grade [degrees]. Controls energy available for agitation, not velocity.</summary>
        public float SlopeDeg = 4f;
        /// <summary>Representative protrusion height of the bed [m], not a surface material.</summary>
        public float BedRoughnessM = 0.025f;
        /// <summary>Fractional bubble production propensity; zero disables bubble events.</summary>
        public float Aeration = 0.35f;

        public FlowingWaterParams Clone()
        {
            return new FlowingWaterParams
            {
                FlowSpeedMs = FlowSpeedMs,
                WaterDepthM = WaterDepthM,
                SlopeDeg = SlopeDeg,
                BedRoughnessM = BedRoughnessM,
                Aeration = Aeration
            };
        }
    }

    /// <summary>
    /// Reduced-order open-channel source model, not a fluid solver or an SPL predictor.
    /// Hydraulic inputs determine agitation and time/color scales; a bounded stochastic
    /// model renders the aerated free surface as overlapping, damped bubble resonances.
    /// Room response, microphone positioning and level normalization remain outside this source.
    /// </summary>
    public static class FlowingWaterSynthesizer
    {
        private const float Gravity = 9.80665f;
        private const float WaterDensity = 998f;
        private const float AtmospherePa = 101325f;
        private const float AirPolytropicIndex = 1.4f;
        private const int MaxBubbleVoices = 144;

        private struct EddyEnvelope
        {
            private readonly DeterministicRng rng;
            private readonly float meanSamples, alpha, depth;
            private float value, target;
            private int remaining;

            public EddyEnvelope(int seed, float rate, float depth, int sr)
            {
                rng = new DeterministicRng(seed);
                meanSamples = sr / rate;
                alpha = DspPrimitives.ComputeOnePoleAlpha(rate * 0.8f, sr);
                this.depth = depth;
                value = target = 1f;
                remaining = 0;
            }

            public float Tick()
            {
                if (remaining <= 0)
                {
                    remaining = Math.Max(1, (int)(NextUnitArrival(rng) * meanSamples));
                    target = 1f + depth * rng.Range(-1f, 1f);
                }
                remaining--;
                value += (target - value) * alpha;
                return value;
            }
        }

        // Constant-peak bandpass, normalized by its white-noise RMS (sqrt(b0)).
        private struct Band
        {
            private readonly float drive, feedback, decay;
            private float x1, x2, y1, y2;

            public Band(float hz, float q, int sr)
            {
                double w = 2 * Math.PI * Math.Min(hz / sr, 0.38f);
                double alpha = Math.Sin(w) / (2 * q);
                drive = (float)Math.Sqrt(alpha / (1 + alpha));
                feedback = (float)(2 * Math.Cos(w) / (1 + alpha));
                decay = (float)((1 - alpha) / (1 + alpha));
                x1 = x2 = y1 = y2 = 0f;
            }

            public float Tick(float x)
            {
                float y = drive * (x - x2) + feedback * y1 - decay * y2;
                x2 = x1;
                x1 = x;
                y2 = y1;
                return y1 = y;
            }
        }

        private sealed class Surface
        {
            private readonly DeterministicRng rng;
            private Band folds, ripples, droplets;
            private readonly float reflection, sprayGain, rippleGain;
            private float image;

            public Surface(int seed, int sr, float drive, float cutoff)
            {
                rng = new DeterministicRng(seed);
                folds = new Band(410f + 410f * drive, 1.55f, sr);
                ripples = new Band(950f + 1250f * drive, 1.15f, sr);
                droplets = new Band(4000f + 6000f * drive, 1.05f, sr);
                reflection = DspPrimitives.ComputeOnePoleAlpha(cutoff, sr);
                // As crests break, more surface radiation comes from fine droplets.
                sprayGain = 0.16f + 1.38f * drive;
                rippleGain = 0.36f + 0.30f * drive;
            }

            public float Tick(float core, float wave, float mist, float gain, float bubbles)
            {
                float fold = folds.Tick(rng.Range(-1.732f, 1.732f) + core);
                float ripple = ripples.Tick(rng.Range(-1.732f, 1.732f));
                float spray = droplets.Tick(rng.Range(-1.732f, 1.732f));
                float pressure = bubbles + gain * (fold + rippleGain * wave * ripple + sprayGain * mist * spray);
                // Opposite-polarity image averaged over a spread of path delays.
                image += reflection * (pressure - image);
                return pressure - image;
            }
        }

        private struct Bubble
        {
            public float Phase, Omega, TargetOmega, Relaxation;
            public float Env, Damping;
            public float AgeRamp, AttackCoefficient;
            public float Left, Right, PhaseOffset;
            public int SamplesRemaining;

            public void Tick(ref float left, ref float right)
            {
                Phase += Omega;
                Omega += (TargetOmega - Omega) * Relaxation;
                Env *= Damping;
                AgeRamp += (1f - AgeRamp) * AttackCoefficient;
                SamplesRemaining--;
                float amplitude = Env * AgeRamp;
                left += Left * amplitude * (float)Math.Sin(Phase);
                right += Right * amplitude * (float)Math.Sin(Phase + PhaseOffset);
            }
        }

        public static void Synthesize(float[] monoBuffer, int sampleRate, FlowingWaterParams parameters,
            int seed, float resonanceSuppression = 0f)
        {
            Render(monoBuffer, null, sampleRate, parameters, seed, resonanceSuppression);
        }

        public static void SynthesizeStereo(float[] leftBuffer, float[] rightBuffer, int sampleRate,
            FlowingWaterParams parameters, int seed, float resonanceSuppression = 0f)
        {
            if (leftBuffer == null || rightBuffer == null) return;
            if (leftBuffer.Length != rightBuffer.Length || ReferenceEquals(leftBuffer, rightBuffer))
                throw new ArgumentException("Stereo requires distinct buffers of equal length.");
            Render(leftBuffer, rightBuffer, sampleRate, parameters, seed, resonanceSuppression);
        }

        private static void Render(float[] left, float[] right, int sampleRate, FlowingWaterParams parameters,
            int seed, float resonanceSuppression)
        {
            if (left == null || left.Length == 0) return;
            int sr = MathEx.Clamp(sampleRate, 8000, 192000);
            FlowingWaterParams p = parameters ?? new FlowingWaterParams();
            float v = MathEx.Clamp(MathEx.Sanitize(p.FlowSpeedMs, 0.85f), 0f, 8f);
            if (v <= 0f) return;
            float h = MathEx.Clamp(MathEx.Sanitize(p.WaterDepthM, 0.12f), 0.002f, 3f);
            float angle = MathEx.Clamp(MathEx.Sanitize(p.SlopeDeg, 4f), 0f, 45f);
            float k = MathEx.Clamp(MathEx.Sanitize(p.BedRoughnessM, 0.025f), 0f, 0.5f);
            float aeration = MathEx.Clamp01(MathEx.Sanitize(p.Aeration, 0.35f));
            float suppression = MathEx.Clamp01(MathEx.Sanitize(resonanceSuppression, 0f));

            // Froude number measures inertia relative to surface-wave speed. Turbulence
            // is also excited by bed protrusions, attenuated when submerged, and by head loss
            // (~g * v * sin(slope) per mass). These independent drives saturate smoothly.
            float froude = v / (float)Math.Sqrt(Gravity * h);
            float relativeRoughness = k / (h + k);
            float specificSlopePower = Gravity * v * (float)Math.Sin(angle * Math.PI / 180.0);
            float froudeDrive = froude / (1f + froude);
            float slopeDrive = specificSlopePower / (1f + specificSlopePower);
            float agitation = MathEx.Clamp01(0.06f + 0.38f * froudeDrive + 0.41f * relativeRoughness + 0.34f * slopeDrive);
            float bedScale = Math.Max(0.002f, Math.Min(h, k + 0.013f * h));
            float turnover = v / bedScale;
            float level = v / (0.85f + v);
            float surfaceGain = 0.16f * level * agitation;
            float eventRate = aeration * (180f + 1100f * agitation) * level * 2.6f;
            // Effective path spread increases with depth and entrainment by faster flow.
            float cutoff = MathEx.Clamp(292.5f * (float)Math.Sqrt(0.12f / h) * 1.85f / (1f + v), 45f, 1600f);
            // Hydrostatic pressure correction for a near-surface bubble in water.
            float pressurePa = AtmospherePa + WaterDensity * Gravity * Math.Min(0.35f * h, 0.30f);
            float minnaertScale = (float)Math.Sqrt(3f * AirPolytropicIndex * pressurePa / WaterDensity) / (2f * (float)Math.PI);
            float minRadius = Math.Max(0.00045f, minnaertScale / Math.Min(6500f, sr * 0.38f));
            // Deeper entrainment favors larger pockets. Anchor the range at creek depth.
            float depthScale = MathEx.Clamp((float)Math.Sqrt(h / 0.12f), 0.55f, 2.5f);
            minRadius *= Math.Max(1f, depthScale);
            float maxRadius = Math.Min(minnaertScale / 500f,
                0.0040f * (1.2f - 0.48f * agitation) * depthScale);
            float bubbleGain = 0.35f * level * (0.6f + 0.45f * agitation);

            var bodyRng = new DeterministicRng(seed ^ 0x33214BCD);
            var bubbleRng = new DeterministicRng(seed ^ 0x41DE78B5);
            var bubbleShapeRng = new DeterministicRng(seed ^ 0x27AA59E2);
            var surfaceL = new Surface(seed ^ 0x50CAB314, sr, agitation, cutoff);
            var surfaceR = new Surface(seed ^ 0x4B78219E, sr, agitation, cutoff);
            var bubbles = new Bubble[MaxBubbleVoices];
            int count = 0;
            int n = left.Length;
            int fades = Math.Min(n / 12, sr / 38);
            float invSr = 1f / sr;
            // Large eddies advect over the depth scale. Smaller folds and droplets
            // decorrelate faster as the bed-scale turnover increases.
            float macroRate = MathEx.Clamp(0.9f + 0.23f * v / h, 1.5f, 34f);
            float waveRate = Math.Min(95f, 2f * macroRate + 0.10f * turnover);
            float sprayRate = Math.Min(360f, 3f * waveRate + 0.28f * turnover);
            var macro = new EddyEnvelope(seed ^ 0x127AB484, macroRate, 0.18f + 0.16f * agitation, sr);
            var wave = new EddyEnvelope(seed ^ 0x612F85BE, waveRate, 0.14f + 0.16f * agitation, sr);
            var mist = new EddyEnvelope(seed ^ 0x14D503BF, sprayRate, 0.18f + 0.20f * agitation, sr);
            float eventClock = NextUnitArrival(bubbleRng);

            for (int i = 0; i < n; i++)
            {
                float bodyEnvelope = macro.Tick();
                float waveEnvelope = wave.Tick();
                float sprayEnvelope = mist.Tick();

                if (eventRate > 0f)
                {
                    // Inhomogeneous Poisson process: integrate a changing intensity in time,
                    // then trigger as the integrated hazard passes each exp(1) arrival.
                    eventClock -= eventRate * waveEnvelope * invSr;
                    while (eventClock <= 0f)
                    {
                        int slot = count;
                        if (count < bubbles.Length)
                            count++;
                        else
                        {
                            slot = 0;
                            for (int j = 1; j < count; j++)
                                if (bubbles[j].SamplesRemaining < bubbles[slot].SamplesRemaining)
                                    slot = j;
                        }
                        bubbles[slot] = CreateBubble(bubbleRng, bubbleShapeRng, sr,
                            minRadius, maxRadius, minnaertScale, bubbleGain, suppression);
                        eventClock += NextUnitArrival(bubbleRng);
                    }
                }

                float l = 0f, r = 0f;
                for (int j = 0; j < count;)
                {
                    bubbles[j].Tick(ref l, ref r);
                    if (bubbles[j].SamplesRemaining <= 0)
                        bubbles[j] = bubbles[--count];
                    else
                        j++;
                }

                float core = bodyRng.Range(-0.2f, 0.2f);
                float gain = surfaceGain * bodyEnvelope;
                l = surfaceL.Tick(core, waveEnvelope, sprayEnvelope, gain, l);
                r = surfaceR.Tick(core, waveEnvelope, sprayEnvelope, gain, r);
                float fade = fades == 0 ? 1f : Math.Min(1f, (float)Math.Min(i, n - 1 - i) / fades);
                // Linked soft limiting preserves the source position on large transients.
                float peak = Math.Max(Math.Abs(l), Math.Abs(r));
                float scale = fade / (float)Math.Sqrt(1f + peak * peak);
                left[i] += scale * (right == null ? 0.5f * (l + r) : l);
                if (right != null) right[i] += scale * r;
            }
        }

        private static Bubble CreateBubble(DeterministicRng rng, DeterministicRng shapeRng, int sr,
            float minRadius, float maxRadius, float minnaertScale, float gain, float suppression)
        {
            // A sparse tail of larger entrained pockets extends down to 500 Hz.
            float upper = rng.NextFloat() < 0.06f ? minnaertScale / 500f : maxRadius;
            float radius = minRadius * (float)Math.Pow(upper / minRadius, rng.NextFloat());
            float f = minnaertScale / radius;
            float medium = MathEx.Clamp01((radius - 0.0009f) / 0.0008f);
            float cycles = shapeRng.Range(2.5f + 2f * medium, 5.5f + 5f * medium);
            float decaySec = (cycles / f)
                * MathEx.Lerp(1f, 0.38f, suppression);
            // Approximate unloading near the free surface as a loss of added mass.
            float initialRatio = shapeRng.Range(0.78f, 0.93f);
            float angular = (2f * (float)Math.PI * f) / sr;
            float damping = (float)Math.Exp(-1.0 / (decaySec * sr));
            float amp = gain * rng.Range(0.38f, 1.12f) * MathEx.Lerp(1f, 0.58f, suppression);
            float pan = shapeRng.Range(-1f, 1f);
            return new Bubble
            {
                Left = (float)Math.Sqrt(0.5f * (1f - pan)),
                Right = (float)Math.Sqrt(0.5f * (1f + pan)),
                PhaseOffset = pan * angular * sr * 0.000032f,
                Env = rng.NextFloat() < 0.5f ? -amp : amp,
                Damping = damping,
                Omega = angular * initialRatio,
                TargetOmega = angular,
                Relaxation = 1f - (float)Math.Exp(-1.0 / (sr * decaySec * shapeRng.Range(0.37f, 1.27f))),
                AttackCoefficient = DspPrimitives.ComputeOnePoleAlpha(
                    MathEx.Clamp(0.34f * f, 210f, 2300f), sr),
                SamplesRemaining = Math.Max(1, (int)(6.5f * decaySec * sr))
            };
        }

        private static float NextUnitArrival(DeterministicRng rng)
        {
            return (float)-Math.Log(MathEx.Clamp(1f - rng.NextFloat(), 1e-7f, 0.9999999f));
        }
    }
}
