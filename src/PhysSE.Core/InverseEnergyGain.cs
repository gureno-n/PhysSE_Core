using System;

namespace PhysSE.Core
{
    public static class InverseEnergyGain
    {
        public const float ReferencePressureScale = 0.045f;
        public const float ReferenceImpactMassKg = 0.0327f;

        public static float NormalizeFrictionLoadRatio(float normalForceN)
        {
            if (normalForceN <= 0f || !IsFinite(normalForceN)) return 0f;
            return Clamp((float)(Math.Log(1.0 + normalForceN / 1.5)
                / Math.Log(1.0 + 100.0 / 1.5)), 0f, 1f);
        }

        public static float ComputeContactDissipatedWorkJ(
            float effectiveMassKg, float normalSpeedMs, float restitution = 0.5f)
        {
            if (effectiveMassKg <= 0f || normalSpeedMs <= 0f
                || !IsFinite(effectiveMassKg) || !IsFinite(normalSpeedMs)) return 0f;
            float e = Clamp(restitution, 0f, 1f);
            return 0.5f * effectiveMassKg * normalSpeedMs * normalSpeedMs * (1f - e * e);
        }

        public static float ComputeFreeImpactAmplitudeScale(
            float effectiveMassKg, float strikerMassKg, float normalSpeedMs)
        {
            if (normalSpeedMs <= 1e-6f || effectiveMassKg <= 0f || !IsFinite(effectiveMassKg)
                || !IsFinite(strikerMassKg) || !IsFinite(normalSpeedMs)) return 0f;
            float massRatio = Clamp(effectiveMassKg / Math.Max(1e-6f, strikerMassKg), 0.05f, 1.2f);
            float radiation = Clamp((float)Math.Pow(effectiveMassKg / ReferenceImpactMassKg, 0.22),
                0.06f, 2.2f);
            float ramp = normalSpeedMs < 0.25f ? normalSpeedMs / 0.25f : 1f;
            return Clamp(0.62f * (float)Math.Pow(massRatio, 0.45) * radiation * ramp, 0f, 1.6f);
        }

        public static float ComputeFrictionPowerW(
            float normalForceN, float speedMs, float frictionCoeff = 0.35f)
        {
            if (normalForceN <= 0f || speedMs <= 0f || !IsFinite(normalForceN)
                || !IsFinite(speedMs) || !IsFinite(frictionCoeff)) return 0f;
            return frictionCoeff * normalForceN * speedMs;
        }

        public static float ComputeFrictionTargetPeak(float normalForceN, float speedMs)
        {
            if (normalForceN <= 0f || speedMs <= 0f
                || !IsFinite(normalForceN) || !IsFinite(speedMs)) return 0f;
            return Clamp(0.036f * (float)Math.Pow(normalForceN / 14f, 0.50)
                * (float)Math.Pow(speedMs / 0.55f, 0.42), 0f, 0.16f);
        }

        public static float ComputeRailSlideGain(float normalForceN, float speedMs)
        {
            if (normalForceN <= 0f || speedMs <= 0f
                || !IsFinite(normalForceN) || !IsFinite(speedMs)) return 0f;
            return Clamp(0.10f * (float)Math.Pow(normalForceN / 25f, 0.48)
                * (float)Math.Pow(speedMs / 0.60f, 0.42), 0f, 0.28f);
        }

        public static float ComputeFluidJetPowerW(
            float volumeFlowM3PerSec, float jetSpeedMs, float fluidDensityKgM3 = 998f)
        {
            if (volumeFlowM3PerSec <= 0f || jetSpeedMs <= 0f || fluidDensityKgM3 <= 0f
                || !IsFinite(volumeFlowM3PerSec) || !IsFinite(jetSpeedMs)
                || !IsFinite(fluidDensityKgM3)) return 0f;
            return 0.5f * fluidDensityKgM3 * volumeFlowM3PerSec * jetSpeedMs * jetSpeedMs;
        }

        public static float ComputeFluidPourGain(float jetPowerW)
        {
            if (jetPowerW <= 0f || !IsFinite(jetPowerW)) return 0f;
            return 0.38f * (float)Math.Sqrt(jetPowerW);
        }

        public static float ComputeAirflowGain(float meanSpeedMs, float referenceSpeedMs = 15f)
        {
            if (meanSpeedMs <= 0f || !IsFinite(meanSpeedMs) || !IsFinite(referenceSpeedMs)) return 0f;
            return 0.14f * Clamp((float)Math.Pow(meanSpeedMs / Math.Max(0.1f, referenceSpeedMs),
                0.85), 0f, 1.8f);
        }

        public static float ComputeElasticRingAmplitude(float springMix, float energyJ)
        {
            if (springMix <= 0f || energyJ <= 0f || !IsFinite(springMix) || !IsFinite(energyJ)) return 0f;
            return Clamp(0.15f * springMix * (float)Math.Pow(energyJ / 0.04f, 0.30), 0f, 0.25f);
        }

        public static float ComputeCombustionGain(
            bool isSingleShot, float releaseEnergyJ, float heatReleaseRateW)
        {
            if ((releaseEnergyJ <= 0f && heatReleaseRateW <= 0f)
                || !IsFinite(releaseEnergyJ) || !IsFinite(heatReleaseRateW)) return 0f;
            if (isSingleShot)
            {
                float e = Math.Max(0f, releaseEnergyJ) + Math.Max(0f, heatReleaseRateW) * 0.01f;
                if (e <= 0f) return 0f;
                float ramp = Clamp((float)Math.Pow(e / (e + 0.05f), 0.35), 0f, 1f);
                return 0.55f * ramp;
            }
            else
            {
                float p = Math.Max(0f, heatReleaseRateW) + Math.Max(0f, releaseEnergyJ) * 100f;
                if (p <= 0f) return 0f;
                float ramp = Clamp((float)Math.Pow(p / (p + 10f), 0.35), 0f, 1f);
                return 0.36f * ramp;
            }
        }

        public static int ComputeBoundedLocalSampleCount(
            float startTimeSec, float eventDurationSec, float tailSec, float sceneDurationSec,
            int sampleRate)
        {
            if (startTimeSec >= sceneDurationSec) return 0;
            if (!IsFinite(startTimeSec) || !IsFinite(eventDurationSec)
                || !IsFinite(tailSec) || !IsFinite(sceneDurationSec))
                throw new ArgumentException("Sample timing must be finite.");
            if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));

            double remaining = Math.Max(0.0, (double)sceneDurationSec - Math.Max(0f, startTimeSec));
            double duration = (double)Math.Max(0f, eventDurationSec) + Math.Max(0f, tailSec);
            double frames = Math.Floor(Math.Min(remaining, duration) * sampleRate);
            // Validate before narrowing so oversized requests cannot wrap or truncate to an int.
            long count = frames >= long.MaxValue ? long.MaxValue : (long)frames;
            AudioProcessor.ValidatePcmBufferBudget(count, 1);
            return checked((int)count);
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        private static float Clamp(float value, float min, float max)
        {
            return Math.Max(min, Math.Min(max, value));
        }
    }
}
