using System;

namespace PhysSE.Core
{
    internal static class InverseMechanismCompiler
    {
        internal static void AddCavity(CompiledInversePlan plan, DerivedPartPhysics p, float start, float end,
            float openStart, float openEnd, float lenStart, float lenEnd)
        {
            var track = new DynamicCavityTrack { EnclosurePart = p };
            track.Keyframes.Add(new CavityApertureKeyframe
                { TimeSec = start, OpenRatio = openStart, EffectiveLengthM = lenStart });
            track.Keyframes.Add(new CavityApertureKeyframe
                { TimeSec = end, OpenRatio = openEnd, EffectiveLengthM = lenEnd });
            plan.DynamicCavities.Add(track);
        }
        internal static void CompileHingedClosures(InverseSceneSpec spec, CompiledInversePlan plan)
        {
            foreach (var h in spec.HingedClosures)
            {
                var moving = plan.PartsById[h.MovingPartId];
                var basePart = plan.PartsById[h.BasePartId];
                if (h.InitialAngleRad <= 1e-4f && h.InitialAngularSpeedRadSec <= 1e-4f) continue;
                float r = h.HingeRadiusM > 0.002f ? h.HingeRadiusM
                    : Math.Max(0.015f, Math.Min(moving.Spec.DimensionsM.X, moving.Spec.DimensionsM.Z));
                float mass = moving.MassKg;
                float inertia = Math.Max(1e-7f, (1f / 3f) * mass * r * r);
                float theta = h.InitialAngleRad, omega = h.InitialAngularSpeedRadSec, t = 0f;
                const float dt = 0.0005f;
                float tauFric = 0.22f * h.HingeFrictionPreloadN * Math.Max(0.0005f, h.HingePinRadiusM);
                float area = moving.PanelAreaXzM2;
                float perimeter = 2f * (moving.Spec.DimensionsM.X + moving.Spec.DimensionsM.Z);
                bool stalled = false;
                while (t < 4.5f && theta > 0f)
                {
                    float drive = mass * h.GravityMps2 * 0.5f * r * (float)Math.Cos(Math.Min(1.52f, theta))
                        + h.AppliedClosingTorqueNm;
                    if (omega <= 1e-5f && drive <= tauFric) { stalled = true; break; }
                    float gap = Math.Max(0.0008f, r * (float)Math.Sin(Math.Max(0.001f, theta)));
                    float tip = r * omega;
                    float drag = theta < 0.10f ? 0.5f * 1.20f * area
                        * (area / Math.Max(0.02f, perimeter * gap)) * tip * tip * 0.012f * r : 0f;
                    float alpha = (drive - tauFric - drag) / inertia;
                    omega = Math.Max(0f, omega + alpha * dt);
                    theta -= omega * dt;
                    t += dt;
                }
                if (stalled || theta > 1e-3f || omega <= 1e-4f)
                {
                    InverseImpactCompiler.AddDiagnosticOnce(plan, $"Hinged closure stalled for {h.MovingPartId} at {theta:F4} rad.");
                    continue;
                }
                float tHit = h.StartTimeSec + t;
                float vRim = r * omega;
                float eRot = 0.5f * inertia * omega * omega, mRim = inertia / (r * r);
                float mLip = 0.08f * mRim, vLip = MathEx.Clamp(vRim * 0.90f, 0.05f, 4.8f);
                if (h.HingeFrictionPreloadN > 0.15f && t > 0.035f)
                    plan.Slides.Add(new InverseContinuousSlideEvent
                    {
                        StartTimeSec = h.StartTimeSec, DurationSec = t, MovingPart = moving, GuidePart = basePart,
                        InitialSpeedMs = Math.Max(0.03f, h.InitialAngularSpeedRadSec * Math.Max(0.002f, h.HingePinRadiusM) * 4f),
                        PeakSpeedMs = Math.Max(0.05f, vRim * 0.12f), TerminalSpeedMs = Math.Max(0.05f, vRim * 0.16f),
                        NormalForceN = h.HingeFrictionPreloadN * 0.35f, RailClearanceM = 0f,
                        OpenRatioStart = 0.8f, OpenRatioEnd = 0.1f,
                        StartPositionM = moving.Spec.PositionM, EndPositionM = basePart.Spec.PositionM
                    });
                plan.AirEvents.Add(new InverseAirDisplacementEvent
                {
                    PeakTimeSec = tHit - Math.Min(0.012f, t * 0.2f),
                    DurationSec = MathEx.Clamp(0.035f + 0.18f * (float)Math.Sqrt(area), 0.035f, 0.16f),
                    DisplacedFlowM3PerSec = area * vRim,
                    GapCharacteristicHz = MathEx.Clamp(58f + 22f / Math.Max(0.08f, (float)Math.Sqrt(area)) + 18f * vRim, 60f, 260f),
                    PositionM = basePart.Spec.PositionM
                });
                if (basePart.IsHollow && basePart.CavityCharacteristicLengthM > 0.005f)
                    AddCavity(plan, basePart, h.StartTimeSec, tHit, MathEx.Clamp01(h.InitialAngleRad / 0.55f),
                        h.FinalOpenApertureRatio, basePart.CavityCharacteristicLengthM, basePart.CavityCharacteristicLengthM);
                if (h.RimInterferenceDepthM > 1e-5f)
                {
                    float lipH = Math.Max(0.002f, h.RimInterferenceHeightM);
                    float dtLip = MathEx.Clamp(lipH / Math.Max(0.08f, vRim * 0.85f),
                        0.002f, Math.Max(0.004f, Math.Min(0.18f, t * 0.45f)));
                    InverseImpactCompiler.AddImpact(plan, Math.Max(h.StartTimeSec, tHit - dtLip), moving, basePart,
                        mLip, vLip, 0.35f, 0.72f, 0.08f, true);
                }
                float eUsedLip = h.RimInterferenceDepthM > 1e-5f ? 0.5f * mLip * vLip * vLip : 0f;
                float eRem = Math.Max(0.15f * eRot, eRot - eUsedLip);
                float vClose = (float)Math.Sqrt(2.0 * eRem / Math.Max(1e-7, mRim));
                float tol = moving.Spec.GeometricToleranceM + basePart.Spec.GeometricToleranceM;
                float span = Math.Max(basePart.Spec.DimensionsM.X, basePart.Spec.DimensionsM.Z);
                float ePair = InverseImpactCompiler.PairRestitution(moving, basePart);
                InverseImpactCompiler.AddImpact(plan, tHit, moving, basePart, 0.24f * mRim,
                    vClose * 0.92f, 0.65f,
                    h.RimInterferenceDepthM > 1e-5f ? 0.42f : 0.45f,
                    h.RimInterferenceDepthM > 1e-5f ? 0.30f : 0.35f);
                float skew = MathEx.Clamp((tol + 0.0035f * span) / Math.Max(0.18f, vRim), 0.005f, 0.044f);
                float tSeat = tHit + skew;
                InverseImpactCompiler.AddImpact(plan, tSeat, moving, basePart, 0.70f * mRim,
                    vClose, 1f - h.FinalOpenApertureRatio,
                    h.RimInterferenceDepthM > 1e-5f ? 0.86f : 0.62f, 1f);
                float eEff = ePair * (h.RimInterferenceDepthM > 1e-5f ? 0.28f : 0.60f);
                float rebound = vClose * eEff;
                for (int k = 1; k <= 3 && rebound > 0.09f; k++)
                {
                    tSeat += MathEx.Clamp(2f * rebound / (h.GravityMps2 + 16f), 0.012f, 0.052f);
                    InverseImpactCompiler.AddImpact(plan, tSeat, moving, basePart,
                        0.25f * mRim * (float)Math.Pow(eEff, 2 * (k - 1)),
                        rebound, 1f - h.FinalOpenApertureRatio, 0.78f,
                        h.RimInterferenceDepthM > 1e-5f ? 0.35f : 0.38f);
                    rebound *= eEff * 0.72f;
                }
            }
        }
        internal static void CompileLinearSlides(InverseSceneSpec spec, CompiledInversePlan plan, InverseEventSeedTracker seedTracker)
        {
            foreach (var s in spec.LinearSlides)
            {
                var moving = plan.PartsById[s.MovingPartId];
                var guide = plan.PartsById[s.GuidePartId];
                float dist = s.TravelDistanceM < 0f ? s.StrokeLengthM : Math.Min(s.TravelDistanceM, s.StrokeLengthM);
                if (s.StrokeLengthM <= 1e-5f || dist <= 1e-5f
                    || (s.PeakSpeedMs <= 1e-4f && s.InitialSpeedMs <= 1e-4f && s.TerminalSpeedMs <= 1e-4f)) continue;
                float vShapeMean = Math.Max(0.01f, 0.2f * s.InitialSpeedMs + 0.5f * s.PeakSpeedMs + 0.3f * s.TerminalSpeedMs);
                float dur, vInit, vPeak, vTerm;
                if (s.SlideDurationSec > 0.01f)
                {
                    dur = s.SlideDurationSec;
                    float speedScale = MathEx.Clamp(dist / Math.Max(1e-5f, vShapeMean * dur), 0.05f, 6.0f);
                    vInit = s.InitialSpeedMs * speedScale; vPeak = s.PeakSpeedMs * speedScale; vTerm = s.TerminalSpeedMs * speedScale;
                }
                else
                {
                    dur = MathEx.Clamp(dist / Math.Max(0.04f, vShapeMean), 0.04f, 10f);
                    vInit = s.InitialSpeedMs; vPeak = s.PeakSpeedMs; vTerm = s.TerminalSpeedMs;
                }
                Vec3 dir = guide.Spec.PositionM - moving.Spec.PositionM;
                dir = dir.Length > 1e-4f ? dir.Normalized : new Vec3(0f, 0f, 1f);
                Vec3 endPos = moving.Spec.PositionM + dir * dist;
                plan.Slides.Add(new InverseContinuousSlideEvent
                {
                    StartTimeSec = s.StartTimeSec, DurationSec = dur, MovingPart = moving, GuidePart = guide,
                    InitialSpeedMs = vInit, PeakSpeedMs = vPeak, TerminalSpeedMs = vTerm,
                    TravelDistanceM = dist, HostEnclosure = guide.IsHollow ? guide : (moving.IsHollow ? moving : null),
                    NormalForceN = moving.MassKg * 9.81f + s.ExternalNormalLoadN, RailClearanceM = s.RailClearanceM,
                    OpenRatioStart = s.CavityOpenStartRatio, OpenRatioEnd = s.CavityOpenEndRatio,
                    StartPositionM = moving.Spec.PositionM, EndPositionM = endPos
                });
                if (guide.IsHollow || moving.IsHollow)
                {
                    var p = !moving.IsHollow || (guide.IsHollow && guide.CavityVolumeM3 >= moving.CavityVolumeM3) ? guide : moving;
                    float len = p.CavityCharacteristicLengthM;
                    AddCavity(plan, p, s.StartTimeSec, s.StartTimeSec + dur, s.CavityOpenStartRatio,
                        s.CavityOpenEndRatio, len, Math.Max(0.03f, len * 0.38f));
                }
                if (s.RailClearanceM > 0.0002f && dur >= 0.14f)
                {
                    var rng = new DeterministicRng(seedTracker.NextSeed(InverseEventSeed.ForLinearSlideSpec(spec.Seed, s)));
                    float[] fractions = { 0.22f, 0.51f, 0.79f };
                    foreach (float fraction in fractions)
                    {
                        float u = fraction + (rng.NextFloat() - 0.5f) * 0.025f;
                        float speed = MathEx.Clamp(0.07f + 55f * s.RailClearanceM * vPeak, 0.06f, 0.28f);
                        InverseImpactCompiler.AddImpact(plan, s.StartTimeSec + dur * u, moving, guide, 0.12f * moving.MassKg, speed,
                            1f - MathEx.Lerp(s.CavityOpenStartRatio, s.CavityOpenEndRatio, u), 0.75f, 0.15f);
                    }
                }
                bool reachesStop = !string.IsNullOrEmpty(s.StopTargetPartId)
                    && (s.TravelDistanceM < 0f || s.TravelDistanceM >= s.StrokeLengthM - 1e-5f) && s.TerminalSpeedMs >= 0.04f;
                if (!reachesStop) continue;
                var stop = plan.PartsById[s.StopTargetPartId];
                float tStop = s.StartTimeSec + dur;
                float vStop = Math.Min(vTerm, s.TerminalSpeedMs > 0f ? s.TerminalSpeedMs : vTerm);
                InverseImpactCompiler.AddImpact(plan, tStop, moving, stop, 0.22f * moving.MassKg, vStop * 0.90f,
                    1f - s.CavityOpenEndRatio, 0.72f);
                float skew = MathEx.Clamp((moving.Spec.GeometricToleranceM + stop.Spec.GeometricToleranceM
                    + 0.0025f * Math.Max(moving.Spec.DimensionsM.X, moving.Spec.DimensionsM.Y))
                    / Math.Max(0.15f, vStop), 0.004f, 0.024f);
                InverseImpactCompiler.AddImpact(plan, tStop + skew, moving, stop, 0.70f * moving.MassKg, vStop,
                    1f - s.CavityOpenEndRatio, 0.86f, 0.16f);
                plan.AirEvents.Add(new InverseAirDisplacementEvent
                {
                    PeakTimeSec = tStop, DurationSec = 0.06f,
                    DisplacedFlowM3PerSec = moving.PanelAreaXyM2 * vStop,
                    GapCharacteristicHz = 95f, PositionM = stop.Spec.PositionM
                });
            }
        }
        internal static void CompileCamSnaps(InverseSceneSpec spec, CompiledInversePlan plan)
        {
            foreach (var c in spec.CamSnaps)
            {
                var act = plan.PartsById[c.ActuatorPartId];
                var cat = plan.PartsById[c.CatchPartId];
                var host = InverseImpactCompiler.ResolveHost(plan, c.HostEnclosurePartId, cat, act);
                if (c.ActuationSpeedMs <= 1e-4f || c.CamTravelM <= 1e-5f) continue;
                float climb = MathEx.Clamp(c.CamTravelM / c.ActuationSpeedMs, 0.012f, 0.45f);
                float t0 = c.StartTimeSec, tSnap = t0 + climb;
                float sealedAtSnap = InverseImpactCompiler.QuerySealedRatio(plan, host, tSnap);
                float support = host != null ? (host.Spec.Support.Kind == InverseSupportKind.RestingOnSurface ? 0.22f : 0.15f) : 0f;
                InverseImpactCompiler.AddImpact(plan, t0, act, cat, 0.35f * act.MassKg,
                    MathEx.Clamp(c.ActuationSpeedMs * 3.2f, 0.25f, 2.2f), sealedAtSnap * 0.5f, 0.65f, host: host);
                plan.Slides.Add(new InverseContinuousSlideEvent
                {
                    StartTimeSec = t0, DurationSec = climb, MovingPart = act, GuidePart = cat,
                    NormalForceN = Math.Max(1f, c.PreloadForceN), InitialSpeedMs = c.ActuationSpeedMs * 0.7f,
                    PeakSpeedMs = c.ActuationSpeedMs * 1.2f, TerminalSpeedMs = c.ActuationSpeedMs * 1.5f,
                    StartPositionM = act.Spec.PositionM, EndPositionM = cat.Spec.PositionM
                });
                float stiffness = c.SpringStiffnessNPerM;
                if (stiffness <= 0f)
                {
                    float length = Math.Max(0.012f, act.Spec.DimensionsM.X);
                    float width = act.Spec.DimensionsM.Z;
                    float thickness = act.IsHollow ? act.EffectiveWallM : Math.Min(act.Spec.DimensionsM.Y, 0.004f);
                    stiffness = MathEx.Clamp((float)(3.0 * act.MaterialDef.YoungsModulusGpa * 1e9
                        * width * thickness * thickness * thickness / (12.0 * length * length * length)), 400f, 180000f);
                }
                float energy = c.InterferenceHeightM > 1e-6f ? (0.5f * stiffness * c.InterferenceHeightM * c.InterferenceHeightM
                    + c.PreloadForceN * c.InterferenceHeightM) : 0f;
                if (energy <= 1e-8f) continue;
                float speed = MathEx.Clamp((float)Math.Sqrt(2.0 * 0.68 * energy / Math.Max(1e-5, act.MassKg)), 0.02f, 14f);
                InverseImpactCompiler.AddImpact(plan, tSnap, act, cat, 0.85f * act.MassKg, speed, sealedAtSnap, 0.90f,
                    support, true, host);
                InverseImpactCompiler.AddImpact(plan, tSnap + 0.0042f, act, cat, 0.40f * act.MassKg, speed * 0.48f, sealedAtSnap, 0.94f, support, true, host);
            }
        }
    }
}
