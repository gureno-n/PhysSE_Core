using System;
using static PhysSE.Core.InverseImpactCompiler;

namespace PhysSE.Core
{
    internal static class InverseAirCombustionCompiler
    {
        internal static void CompileAirflows(InverseSceneSpec spec, CompiledInversePlan plan)
        {
            foreach (var s in spec.Airflows)
            {
                if (s.FlowSpeedStartMs <= 1e-4f && s.FlowSpeedEndMs <= 1e-4f) continue;
                var obstacle = !string.IsNullOrEmpty(s.ObstaclePartId) ? plan.PartsById[s.ObstaclePartId] : null;
                var cavity = !string.IsNullOrEmpty(s.CavityPartId) ? plan.PartsById[s.CavityPartId] : null;
                Vec3 flowDir = s.FlowDirection.Length > 1e-4f ? s.FlowDirection.Normalized : new Vec3(1f, 0f, 0f);
                float apertureM;
                if (s.ApertureDiameterM > 0f) apertureM = s.ApertureDiameterM;
                else if (obstacle != null)
                {
                    var d = obstacle.Spec.DimensionsM;
                    float projArea = Math.Abs(flowDir.X) * (d.Y * d.Z) + Math.Abs(flowDir.Y) * (d.X * d.Z)
                        + Math.Abs(flowDir.Z) * (d.X * d.Y);
                    apertureM = MathEx.Clamp((float)Math.Sqrt(Math.Max(1e-6f, projArea)), 0.003f, 5f);
                }
                else if (cavity != null && cavity.OpenApertureAreaM2 > 1e-6f)
                    apertureM = 2f * (float)Math.Sqrt(cavity.OpenApertureAreaM2 / Math.PI);
                else apertureM = 0.045f;
                float incidence = MathEx.Clamp(0.65f + 0.35f * (1f - Math.Abs(flowDir.Y)), 0.65f, 1.0f);
                Vec3 startPos = s.StartPositionM.HasValue ? s.StartPositionM.Value
                    : (obstacle != null ? obstacle.Spec.PositionM : (cavity != null ? cavity.Spec.PositionM : spec.Parts[0].PositionM));
                Vec3 endPos = s.EndPositionM.HasValue ? s.EndPositionM.Value : startPos;
                float vMean = 0.5f * (s.FlowSpeedStartMs + s.FlowSpeedEndMs);
                float fSt = 0.20f * vMean / Math.Max(0.002f, apertureM);
                float cavHz = 0f, cavLen = 0f, lockIn = 1f, wetMix = 0f;
                if (cavity != null && cavity.IsHollow && cavity.CavityVolumeM3 > 1e-6f)
                {
                    float wallM = cavity.EffectiveWallM;
                    float inR = 0.5f * (float)Math.Sqrt(Math.Max(0.0004f,
                        (cavity.Spec.DimensionsM.X - 2f * wallM) * (cavity.Spec.DimensionsM.Z - 2f * wallM)));
                    float inH = Math.Max(0.02f, cavity.Spec.DimensionsM.Y - cavity.EffectiveBottomWallM);
                    float openR = cavity.OpenApertureAreaM2 > 1e-6f
                        ? Math.Min(inR, (float)Math.Sqrt(cavity.OpenApertureAreaM2 / Math.PI)) : Math.Min(inR, 0.5f * apertureM);
                    cavHz = WarpDistilledPhysics.ComputeVariableCavityFreqHz(inH, inR, openR, wallM);
                    cavLen = MathEx.Clamp(343f / (4f * cavHz), 0.015f, 4.0f);
                    lockIn = 1f + (WarpDistilledPhysics.ComputeAirflowCavityLockInGain(fSt, cavHz) - 1f) * incidence;
                    wetMix = MathEx.Clamp(0.18f + 0.26f * (lockIn - 1f) / 0.44f, 0.14f, 0.44f);
                }
                float leafDensity = s.PorousElementDensity > 1e-4f ? s.PorousElementDensity
                    : (obstacle != null && obstacle.MaterialDef.Porosity > 0.55f && obstacle.MaterialDef.DensityKgM3 < 650f ? 0.55f : 0f);
                float leafSizeMm = MathEx.Clamp(s.PorousElementSizeM * 1000f, 8f, 250f);
                plan.Airflows.Add(new InverseAirflowEvent
                {
                    StartTimeSec = s.StartTimeSec, DurationSec = s.DurationSec, ObstaclePart = obstacle, CavityPart = cavity,
                    StartPositionM = startPos, EndPositionM = endPos, FlowSpeedStartMs = s.FlowSpeedStartMs,
                    FlowSpeedEndMs = s.FlowSpeedEndMs, ApertureDiameterM = apertureM,
                    FlowDirection = flowDir, EffectiveIncidenceFactor = incidence,
                    CavityFreqHz = cavHz, CavityLengthM = cavLen, CavityLockInGain = lockIn, CavityWetMix = wetMix,
                    DerivedAirWindParams = new AirWindParams
                    {
                        WindSpeedStartMs = Math.Max(0.0005f, s.FlowSpeedStartMs), WindSpeedEndMs = Math.Max(0.0005f, s.FlowSpeedEndMs),
                        ObstacleSizeMm = MathEx.Clamp(apertureM * 1000f, 1f, 5000f), Turbulence = s.TurbulenceIntensity,
                        GustIntensity = s.GustIntensity, GustBodyMix = 1.0f,
                        VortexMix = MathEx.Clamp(0.22f + 0.42f * MathEx.Clamp01(0.05f / Math.Max(0.005f, apertureM)), 0.12f, 0.72f),
                        BuffetingMix = MathEx.Clamp(0.20f + 0.65f * s.TurbulenceIntensity * MathEx.Clamp01(vMean / 18f), 0.12f, 0.95f),
                        LeafRustleMix = leafDensity > 1e-4f ? MathEx.Clamp01(0.40f + 0.55f * leafDensity) : 0f,
                        LeafSizeMm = leafSizeMm, LeafDensity = leafDensity
                    }
                });
            }
        }

        internal static void CompileCombustion(InverseSceneSpec spec, CompiledInversePlan plan)
        {
            foreach (var s in spec.Combustion)
            {
                if (s.HeatReleaseRateW <= 1e-4f && s.ReleaseEnergyJ <= 1e-4f && s.OverpressurePa <= 1e-4f) continue;
                var source = !string.IsNullOrEmpty(s.SourcePartId) ? plan.PartsById[s.SourcePartId] : null;
                var enclosure = !string.IsNullOrEmpty(s.EnclosurePartId) ? plan.PartsById[s.EnclosurePartId] : null;
                Vec3 pos = s.PositionM.HasValue ? s.PositionM.Value : (source != null ? source.Spec.PositionM
                    : (enclosure != null ? enclosure.Spec.PositionM : spec.Parts[0].PositionM));
                var radiusPart = source ?? enclosure;
                float r0 = radiusPart != null ? (radiusPart.IsHollow
                    ? (float)Math.Pow(3.0 * radiusPart.CavityVolumeM3 / (4.0 * Math.PI), 1.0 / 3.0)
                    : Math.Max(0.015f, 0.5f * radiusPart.EquivalentBody.Size)) : 0.08f;
                bool isBurst = s.OverpressurePa > 1e-4f && s.HeatReleaseRateW <= 1e-4f
                    && s.PulseRateStartHz <= 0.01f && s.PulseRateEndHz <= 0.01f;
                bool isSingleShot = isBurst || (s.DurationSec <= 0.01f && s.PulseRateStartHz <= 0.01f
                    && s.PulseRateEndHz <= 0.01f && s.ReleaseEnergyJ > 1e-4f);
                float eBurst = 0f;
                if (s.OverpressurePa > 1e-4f)
                {
                    float volume = (float)(4.0 / 3.0 * Math.PI) * r0 * r0 * r0;
                    eBurst = (s.OverpressurePa * volume / 0.4f)
                        * (1f - (float)Math.Pow(101325.0 / (101325.0 + s.OverpressurePa), 0.4 / 1.4));
                }
                float pressureMix = MathEx.Clamp01(s.OverpressurePa / 120f);
                float energyJ, vExp, expMs;
                if (isBurst)
                {
                    energyJ = s.ReleaseEnergyJ > 1e-4f ? s.ReleaseEnergyJ : MathEx.Clamp(eBurst, 1e-6f, 1e6f);
                    vExp = s.ExpansionSpeedMs > 1e-4f ? s.ExpansionSpeedMs
                        : MathEx.Clamp((float)Math.Sqrt(2.0 * s.OverpressurePa / 1.225), 0.25f, 450f);
                    float tPlus = WarpDistilledPhysics.ComputeCombustionPositivePhaseSec(r0, energyJ, vExp);
                    expMs = MathEx.Clamp(tPlus * 1000f / 0.16f, 1.5f, 45f);
                }
                else
                {
                    float overpressureAdd = s.OverpressurePa > 1e-4f ? Math.Max(eBurst, s.OverpressurePa * 0.002f) : 0f;
                    energyJ = s.ReleaseEnergyJ > 1e-4f ? s.ReleaseEnergyJ
                        : MathEx.Clamp(s.HeatReleaseRateW * (isSingleShot ? 0.12f : 0.008f) + overpressureAdd, 1e-6f, 1e6f);
                    float overpressureV = s.OverpressurePa > 1e-4f
                        ? 0.45f * (float)Math.Sqrt(2.0 * s.OverpressurePa / 1.225) : 0f;
                    vExp = s.ExpansionSpeedMs > 1e-4f ? s.ExpansionSpeedMs
                        : MathEx.Clamp(12f + 22f * s.TurbulenceIntensity + overpressureV, 4f, 260f);
                    if (isSingleShot)
                    {
                        float tPlus = WarpDistilledPhysics.ComputeCombustionPositivePhaseSec(r0, energyJ, vExp);
                        expMs = MathEx.Clamp(tPlus * 1000f / 0.85f, 4f, 180f);
                    }
                    else
                    {
                        float rEff = MathEx.Lerp(Math.Min(0.005f, r0 * 0.08f), r0, s.Regularity);
                        float pulseEnergyJ = MathEx.Lerp(MathEx.Clamp(s.HeatReleaseRateW * 0.0032f, 1.5f, 38f), energyJ, s.Regularity);
                        if (s.OverpressurePa > 1e-4f) pulseEnergyJ *= 1f + 3f * pressureMix;
                        float tPlus = WarpDistilledPhysics.ComputeCombustionPositivePhaseSec(rEff, pulseEnergyJ, vExp);
                        expMs = MathEx.Clamp(tPlus * 1000f / 0.85f, 2.2f, MathEx.Lerp(11.0f, 120.0f, s.Regularity));
                    }
                }
                bool isIrregularContinuous = !isSingleShot && s.Regularity < 0.45f;
                float rStart = s.PulseRateStartHz, rEnd = s.PulseRateEndHz;
                if (!isSingleShot)
                {
                    float autoRate = isIrregularContinuous
                        ? MathEx.Clamp(8.0f + 12.0f * (float)Math.Pow(Math.Max(0.005f, s.HeatReleaseRateW) / 5000.0, 0.35), 5f, 32f)
                        : 4.0f + 7.5f * (float)Math.Pow(Math.Max(0.005f, s.HeatReleaseRateW) / 5000.0, 0.35);
                    if (s.OverpressurePa > 1e-4f)
                        autoRate = Math.Min(32f, autoRate + 0.15f * Math.Min(200f, s.OverpressurePa));
                    if (rStart <= 0.01f) rStart = autoRate;
                    if (rEnd <= 0.01f) rEnd = autoRate;
                }
                float fibrous = source != null ? MathEx.Clamp01(source.MaterialDef.Porosity * 0.55f
                    + (source.MaterialDef.Category == MaterialCategory.Wood ? 0.65f : 0f)
                    + source.MaterialDef.Granularity * 0.45f) : 0.35f;
                var combParams = new CombustionParams
                {
                    ReleaseEnergyJ = energyJ, ExpansionMs = expMs, PulseRateStartHz = rStart, PulseRateEndHz = rEnd,
                    Regularity = s.Regularity,
                    TurbulenceMix = isIrregularContinuous
                        ? MathEx.Clamp01(MathEx.Lerp(0.62f, 0.30f, s.Regularity) * (0.65f + 0.55f * s.TurbulenceIntensity))
                        : s.TurbulenceIntensity,
                    CrackleMix = isIrregularContinuous
                        ? MathEx.Clamp01(MathEx.Lerp(0.75f + 0.25f * fibrous, 0.15f, s.Regularity))
                        : MathEx.Clamp01(MathEx.Lerp(0.35f + 0.60f * fibrous, 0.15f, s.Regularity)),
                    PulseMix = isSingleShot ? 1.0f : (isIrregularContinuous
                        ? MathEx.Lerp(0.18f, 0.95f, s.Regularity)
                        : MathEx.Clamp01(MathEx.Lerp(0.55f + 0.25f * fibrous, 1.0f, s.Regularity)))
                };
                if (!isSingleShot && s.OverpressurePa > 1e-4f)
                    combParams.PulseMix = MathEx.Clamp01(combParams.PulseMix + 0.65f * pressureMix);
                float dur = isSingleShot ? CombustionSynthesizer.EstimateSingleShotDurationSec(
                    isBurst ? PhenomenonId.BalloonBurst : PhenomenonId.FlameCombustion, combParams)
                    : (s.DurationSec > 0.05f ? s.DurationSec : 3.0f);
                plan.Combustions.Add(new InverseCombustionEvent
                {
                    StartTimeSec = s.StartTimeSec, DurationSec = dur, SourcePart = source, EnclosurePart = enclosure,
                    PositionM = pos, IsPressureBurst = isBurst, IsSingleShot = isSingleShot,
                    ReleaseEnergyJ = energyJ, HeatReleaseRateW = s.HeatReleaseRateW, OverpressurePa = s.OverpressurePa,
                    ExpansionSpeedMs = vExp, CavityLengthM = enclosure != null && enclosure.IsHollow ? enclosure.CavityCharacteristicLengthM : 0f,
                    EnclosureCouplingGain = enclosure != null && enclosure.IsHollow ? 0.35f : 0f,
                    DerivedCombustionParams = combParams
                });
            }
        }

    }
}
