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
    /// Room response, spatialization and level normalization remain outside this source.
    /// </summary>
    public static class FlowingWaterSynthesizer
    {
        private const float Gravity = 9.80665f;
        private const float WaterDensity = 998f;
        private const float AtmospherePa = 101325f;
        private const float AirPolytropicIndex = 1.4f;
        private const int MaxBubbleVoices = 80;

        private struct Bubble
        {
            public float X, Y, Cos, Sin;
            public float PitchSweep, PitchRelax, SweepCos, SweepSin;
            public float AgeRamp, AttackCoefficient;
            public float Breakup, BreakupDecay;
            public int SamplesRemaining;

            public float Tick()
            {
                // The stable rotation is set by the relaxed bubble radius. Blend the
                // early, distorted-cavity rotation into it as the new bubble rounds off.
                float a = Cos + PitchSweep * SweepCos;
                float b = Sin + PitchSweep * SweepSin;
                PitchSweep *= PitchRelax;
                float x = a * X - b * Y;
                Y = b * X + a * Y;
                X = x;
                AgeRamp += (1f - AgeRamp) * AttackCoefficient;
                Breakup *= BreakupDecay;
                SamplesRemaining--;
                return Y * AgeRamp;
            }
        }

        public static void Synthesize(float[] monoBuffer, int sampleRate, FlowingWaterParams parameters,
            int seed, float resonanceSuppression = 0f)
        {
            if (monoBuffer == null || monoBuffer.Length == 0) return;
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
            // Eddy advection (~U/L), with a bounded audible-scale shoulder for tiny surface folds.
            // The fixed 170/1450 Hz shoulders are radiation/timbre approximations, not hydraulics.
            float turnover = v / bedScale;
            float lowHz = MathEx.Clamp(170f + 2.8f * turnover, 170f, 1150f);
            float highHz = MathEx.Clamp(1450f + 6.8f * turnover, 1450f, sr * 0.36f);
            float level = v / (0.85f + v);
            float surfaceGain = 0.35f * level * agitation;
            float eventRate = aeration * MathEx.Lerp(140f, 850f, agitation) * level * 2f;
            // Net effect of shallow confinement and turbulent breakup on median bubble
            // radius (empirical). We sample a wide log-radius distribution around it.
            float medianRadius = MathEx.Clamp((0.00085f + 0.028f * Math.Min(h, 0.24f))
                * MathEx.Lerp(1.31f, 0.64f, agitation), 0.00065f, 0.009f);
            // Hydrostatic pressure correction for a near-surface bubble in water.
            float pressurePa = AtmospherePa + WaterDensity * Gravity * Math.Min(0.35f * h, 0.30f);
            float minnaertScale = (float)Math.Sqrt(3f * AirPolytropicIndex * pressurePa / WaterDensity) / (2f * (float)Math.PI);
            float minRadius = minnaertScale / (sr * 0.37f);
            float maxRadius = 0.016f;
            float bubbleGain = 0.18f * level * MathEx.Lerp(0.55f, 1.15f, agitation);

            var turbulenceRng = new DeterministicRng(seed ^ 0x127AB484);
            var bubbleRng = new DeterministicRng(seed ^ 0x41DE78B5);
            // Additional acoustic draws must not perturb the arrival/radius stream.
            var bubbleShapeRng = new DeterministicRng(seed ^ 0x27AA59E2);
            var surfaceRng = new DeterministicRng(seed ^ 0x4B78219E);
            var breakupRng = new DeterministicRng(seed ^ 0x13543E81);
            var breakupBand = new SvfFilter();
            breakupBand.SetCoefficients(MathEx.Clamp(1320f + 3.2f * turnover, 1320f, sr * 0.35f), 0.65f, sr);
            var breakupRadiation = new SvfFilter();
            breakupRadiation.SetCoefficients(MathEx.Clamp(3150f + 7.0f * turnover, 3150f, 10000f), 0.70f, sr);
            var surfaceLow = new SvfFilter();
            var surfaceHigh = new SvfFilter();
            surfaceLow.SetCoefficients(lowHz, 0.65f, sr);
            surfaceHigh.SetCoefficients(highHz, 0.63f, sr);
            var bubbles = new Bubble[MaxBubbleVoices];
            int count = 0;
            int n = monoBuffer.Length;
            int fades = Math.Min(n / 12, sr / 38);
            float invSr = 1f / sr;
            float packetRate = MathEx.Clamp(0.9f + 0.23f * v / Math.Max(h, 0.015f), 1.5f, 34f);
            float packetAlpha = DspPrimitives.ComputeOnePoleAlpha(packetRate * 0.8f, sr);
            float packetHold = 1f, packetTarget = 1f;
            int packetRemain = 0;
            float eventClock = NextUnitArrival(bubbleRng);
            float dc = 0f, dcAlpha = DspPrimitives.ComputeOnePoleAlpha(36f, sr);

            for (int i = 0; i < n; i++)
            {
                if (packetRemain-- <= 0)
                {
                    packetRemain = Math.Max(1, (int)(NextUnitArrival(turbulenceRng) * sr / packetRate));
                    packetTarget = turbulenceRng.Range(0.58f, 1.42f);
                }
                packetHold += (packetTarget - packetHold) * packetAlpha;
                float packet = 1f + (packetHold - 1f) * (0.60f + 0.65f * agitation);

                if (eventRate > 0f)
                {
                    // Inhomogeneous Poisson process: integrate a changing intensity in time,
                    // then trigger as the integrated hazard passes each exp(1) arrival.
                    eventClock -= eventRate * packet * invSr;
                    while (eventClock <= 0f)
                    {
                        if (count < bubbles.Length)
                            bubbles[count++] = CreateBubble(bubbleRng, bubbleShapeRng, sr, medianRadius,
                                minRadius, maxRadius, minnaertScale, bubbleGain, suppression);
                        eventClock += NextUnitArrival(bubbleRng);
                    }
                }

                float bubbleSum = 0f;
                float breakupEnergy = 0f;
                for (int j = 0; j < count;)
                {
                    bubbleSum += bubbles[j].Tick();
                    breakupEnergy += bubbles[j].Breakup;
                    if (bubbles[j].SamplesRemaining <= 0)
                        bubbles[j] = bubbles[--count];
                    else
                        j++;
                }

                float noise = surfaceRng.Range(-1.7320508f, 1.7320508f);
                float bedNoise = surfaceLow.ProcessBandPassNoiseNorm(noise);
                float spray = surfaceHigh.ProcessBandPassNoiseNorm(noise);
                // Air entrainment also disturbs the free surface at pinch-off. Sum the
                // independent events' powers before that short turbulent sound is radiated.
                float breakup = 0f;
                if (eventRate > 0f)
                {
                    float microFlow = breakupBand.ProcessBandPassNoiseNorm(
                        breakupRng.Range(-1.7320508f, 1.7320508f));
                    breakup = (float)Math.Sqrt(breakupEnergy)
                        * breakupRadiation.ProcessLowPass(microFlow);
                }
                float sample = surfaceGain * packet * (0.61f * bedNoise
                    + (0.21f + 0.30f * agitation) * spray) + bubbleSum + breakup;
                dc += dcAlpha * (sample - dc);
                sample -= dc;
                if (i < fades) sample *= (float)i / fades;
                else if (i >= n - fades) sample *= (float)(n - 1 - i) / fades;
                if (MathEx.IsFinite(sample)) monoBuffer[i] += sample;
            }
        }

        private static Bubble CreateBubble(DeterministicRng rng, DeterministicRng shapeRng, int sr, float medianRadius,
            float minRadius, float maxRadius, float minnaertScale, float gain, float suppression)
        {
            // Minnaert gives the frequency of a relaxed, roughly spherical bubble.
            // Newly pinched-off cavities can be stretched, connected to the interface,
            // and rapidly damped. A fixed long sine for every bubble makes these dense
            // foreground events sound like a bank of small, stationary oscillators.
            float size = (float)Math.Exp(rng.Range(-1.05f, 0.75f));
            bool coherentGurgle = rng.NextFloat() < 0.13f;
            if (coherentGurgle) size *= rng.Range(1.3f, 2.15f);
            float radius = MathEx.Clamp(medianRadius * size, minRadius, maxRadius);
            float f = minnaertScale / radius;
            float cycles = coherentGurgle ? shapeRng.Range(5.0f, 13f) : shapeRng.Range(1.35f, 5.0f);
            float decaySec = MathEx.Clamp(cycles / f, 0.0007f, 0.034f)
                * MathEx.Lerp(1f, 0.38f, suppression);
            float initialRatio = coherentGurgle ? shapeRng.Range(0.82f, 1.23f) : shapeRng.Range(0.70f, 1.54f);
            float initialHz = MathEx.Clamp(f * initialRatio, 70f, sr * 0.42f);
            float angular = (2f * (float)Math.PI * f) / sr;
            float earlyAngle = (2f * (float)Math.PI * initialHz) / sr;
            float damping = (float)Math.Exp(-1.0 / (decaySec * sr));
            float amp = gain * (coherentGurgle ? 1.18f : 1.36f) * MathEx.Lerp(1f, 0.58f, suppression)
                * MathEx.Clamp((float)Math.Sqrt(radius / medianRadius), 0.44f, 1.8f)
                * rng.Range(0.37f, 1.15f);
            float c = (float)Math.Cos(angular) * damping;
            float s = (float)Math.Sin(angular) * damping;
            float disturbance = amp * (coherentGurgle ? 0.25f : shapeRng.Range(0.48f, 0.79f));
            float disturbanceTimeSec = MathEx.Clamp(0.0015f + 1.25f * radius, 0.0018f, 0.019f);
            return new Bubble
            {
                X = rng.NextFloat() < 0.5f ? -amp : amp,
                Cos = c,
                Sin = s,
                PitchSweep = 1f,
                PitchRelax = (float)Math.Exp(-1.0 / (sr * decaySec * shapeRng.Range(0.37f, 1.27f))),
                SweepCos = (float)Math.Cos(earlyAngle) * damping - c,
                SweepSin = (float)Math.Sin(earlyAngle) * damping - s,
                AttackCoefficient = DspPrimitives.ComputeOnePoleAlpha(
                    MathEx.Clamp(0.34f * f, 210f, 2300f), sr),
                Breakup = disturbance * disturbance,
                BreakupDecay = (float)Math.Exp(-2.0 / (disturbanceTimeSec * sr)),
                SamplesRemaining = Math.Max(1, (int)(6.5f * Math.Max(decaySec, disturbanceTimeSec) * sr))
            };
        }

        private static float NextUnitArrival(DeterministicRng rng)
        {
            return (float)-Math.Log(Math.Max(1e-7f, 1f - rng.NextFloat()));
        }
    }
}
