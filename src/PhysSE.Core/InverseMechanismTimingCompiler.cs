using System;
using static PhysSE.Core.InverseImpactCompiler;

namespace PhysSE.Core
{
    internal static class InverseMechanismTimingCompiler
    {
        internal static void CompileRotaryRatchets(InverseSceneSpec spec, CompiledInversePlan plan, InverseEventSeedTracker seedTracker)
        {
            foreach (var rr in spec.RotaryRatchets)
            {
                if (rr.TotalRotationRad <= 1e-4f || (rr.InitialAngularSpeedRadSec <= 1e-4f && rr.EndAngularSpeedRadSec <= 1e-4f)) continue;
                var rotor = plan.PartsById[rr.RotorPartId];
                var stator = plan.PartsById[rr.PawlOrStatorPartId];
                var host = ResolveHost(plan, rr.HostEnclosurePartId, stator, rotor);
                float meanOmega = Math.Max(0.05f, 0.5f * (rr.InitialAngularSpeedRadSec + rr.EndAngularSpeedRadSec));
                float dur = MathEx.Clamp(rr.TotalRotationRad / meanOmega, 0.02f, 15f);
                float dTheta = (float)(2.0 * Math.PI / Math.Max(1, rr.DetentCountPerRev));
                float rPitch = Math.Max(0.004f, 0.5f * Math.Max(rotor.Spec.DimensionsM.X, rotor.Spec.DimensionsM.Z));
                float kPawl = rr.PawlSpringStiffnessNPerM > 0f ? rr.PawlSpringStiffnessNPerM : MathEx.Clamp(rr.DriveTorqueNm / Math.Max(1e-6f, rPitch * Math.Max(0.0004f, rr.DetentDepthM)), 150f, 12000f);
                float mPawl = Math.Max(1e-5f, Math.Min(rotor.MassKg, stator.MassKg) * 0.35f);
                float detentE = rr.DetentDepthM > 1e-6f ? (0.5f * kPawl * rr.DetentDepthM * rr.DetentDepthM + (rr.DriveTorqueNm / rPitch) * rr.DetentDepthM) : 0f;
                if (rr.ShaftFrictionPreloadN > 0.05f && dur >= 0.025f)
                {
                    plan.Slides.Add(new InverseContinuousSlideEvent
                    {
                        StartTimeSec = rr.StartTimeSec, DurationSec = dur, MovingPart = rotor, GuidePart = stator, HostEnclosure = host,
                        TravelDistanceM = rPitch * rr.TotalRotationRad,
                        InitialSpeedMs = Math.Max(0.02f, rPitch * rr.InitialAngularSpeedRadSec),
                        PeakSpeedMs = Math.Max(0.03f, rPitch * Math.Max(rr.InitialAngularSpeedRadSec, rr.EndAngularSpeedRadSec)),
                        TerminalSpeedMs = Math.Max(0.02f, rPitch * rr.EndAngularSpeedRadSec),
                        NormalForceN = rr.ShaftFrictionPreloadN * 0.40f, RailClearanceM = 0f,
                        StartPositionM = rotor.Spec.PositionM, EndPositionM = stator.Spec.PositionM
                    });
                }
                if (detentE <= 1e-8f) continue;
                float basePawlSpeed = MathEx.Clamp((float)Math.Sqrt(2.0 * 0.65 * detentE / mPawl), 0.02f, 5.2f);
                float rateStart = MathEx.Clamp(rr.InitialAngularSpeedRadSec / dTheta, 0.5f, 160f);
                float rateEnd = MathEx.Clamp(rr.EndAngularSpeedRadSec / dTheta, 0.5f, 160f);
                float torqueLoad = MathEx.Clamp01(0.18f + 0.55f * (float)Math.Log10(1.0 + rr.DriveTorqueNm * 18.0));
                var ev = new InverseRotaryRatchetEvent
                {
                    StartTimeSec = rr.StartTimeSec, DurationSec = dur, RotorPart = rotor, StatorPart = stator, HostEnclosure = host,
                    RateStartHz = rateStart, RateEndHz = rateEnd, PawlImpactSpeedMs = basePawlSpeed, TorqueLoadRatio = torqueLoad,
                    Regularity = rr.Regularity, SealedRatio = QuerySealedRatio(plan, host, rr.StartTimeSec + dur * 0.5f), ContactPositionM = stator.Spec.PositionM
                };
                const int maxDiscrete = 1800;
                const float minDt = 0.0010f;
                // Normalize the linear speed profile to cover the complete rotation in dur.
                double speedScale = rr.TotalRotationRad / (0.5 * (rr.InitialAngularSpeedRadSec + rr.EndAngularSpeedRadSec) * dur);
                double w0 = rr.InitialAngularSpeedRadSec * speedScale;
                double accel = (rr.EndAngularSpeedRadSec - rr.InitialAngularSpeedRadSec) * speedScale / dur;
                var rng = new DeterministicRng(seedTracker.NextSeed(InverseEventSeed.ForRotaryRatchetSpec(spec.Seed, rr)));
                double theta = dTheta;
                float jitter = MathEx.Lerp(0.28f, 0.025f, MathEx.Clamp01(rr.Regularity));
                float lastLocalTime = -0.001f;
                while (theta <= rr.TotalRotationRad && ev.DetentTimesSec.Count < maxDiscrete)
                {
                    double omega = Math.Sqrt(Math.Max(0.0, w0 * w0 + 2.0 * accel * theta));
                    float tLocal = (float)(2.0 * theta / Math.Max(1e-12, w0 + omega));
                    float dt = (float)(dTheta / Math.Max(1e-5, omega));
                    int g = dt < minDt ? Math.Max(1, (int)Math.Ceiling(minDt / Math.Max(1e-5f, dt))) : 1;
                    // Distribute any cap-driven grouping across the remaining rotation.
                    double remaining = Math.Floor((rr.TotalRotationRad - theta) / dTheta) + 1;
                    int slots = maxDiscrete - ev.DetentTimesSec.Count;
                    g = Math.Max(g, (int)Math.Ceiling(remaining / slots));
                    g = (int)Math.Min(g, remaining);
                    float vRim = rPitch * (float)omega;
                    float clickSpeed = MathEx.Clamp(basePawlSpeed * (0.78f + 0.22f * MathEx.Clamp(vRim / 0.4f, 0f, 2f))
                        * rng.Range(0.86f, 1.14f), 0.02f, 16f);
                    clickSpeed *= Math.Min(2.4f, (float)Math.Sqrt(g));
                    float stepSpan = dt * g;
                    float tJittered = MathEx.Clamp(tLocal + stepSpan * rng.Range(-0.45f * jitter, 0.45f * jitter), Math.Max(0f, lastLocalTime + 0.0002f), dur);
                    lastLocalTime = tJittered;
                    ev.DetentTimesSec.Add(rr.StartTimeSec + tJittered);
                    ev.DetentSpeedsMs.Add(clickSpeed);
                    theta += dTheta * (double)g;
                }
                if (ev.DetentTimesSec.Count > 0) plan.RotaryRatchets.Add(ev);
            }
        }

        internal static void CompileThreadedRotations(InverseSceneSpec spec, CompiledInversePlan plan, InverseEventSeedTracker seedTracker)
        {
            foreach (var tr in spec.ThreadedRotations)
            {
                if (tr.TotalRotationRad <= 1e-4f || tr.MeanAngularSpeedRadSec <= 1e-4f) continue;
                var rot = plan.PartsById[tr.RotatingPartId];
                var mat = plan.PartsById[tr.MatingPartId];
                var host = ResolveHost(plan, tr.HostEnclosurePartId, mat, rot);
                float rThread = Math.Max(0.002f, 0.5f * Math.Min(rot.Spec.DimensionsM.X, rot.Spec.DimensionsM.Z));
                float helixPerRad = (float)Math.Sqrt(rThread * rThread + Math.Pow(tr.ThreadPitchM / (2.0 * Math.PI), 2.0));
                int strokes = MathEx.Clamp(tr.TurnStrokes, 1, 16);
                float strokeRad = tr.TotalRotationRad / strokes;
                float tCur = tr.StartTimeSec, vPeakLast = 0.05f;
                var rng = new DeterministicRng(seedTracker.NextSeed(InverseEventSeed.ForThreadedRotationSpec(spec.Seed, tr)));
                for (int s = 0; s < strokes; s++)
                {
                    float strokeDur = MathEx.Clamp(strokeRad / tr.MeanAngularSpeedRadSec, 0.045f, 4.0f);
                    float uMid = (s + 0.5f) / strokes;
                    float loadN = Math.Max(0.3f, MathEx.Lerp(tr.AxialPreloadStartN, tr.AxialPreloadEndN, uMid));
                    float vPeak = MathEx.Clamp(tr.MeanAngularSpeedRadSec * 1.25f * helixPerRad, 0.03f, 2.5f);
                    vPeakLast = vPeak;
                    plan.Slides.Add(new InverseContinuousSlideEvent
                    {
                        StartTimeSec = tCur, DurationSec = strokeDur, MovingPart = rot, GuidePart = mat,
                        HostEnclosure = host, TravelDistanceM = strokeRad * helixPerRad,
                        InitialSpeedMs = vPeak * 0.32f, PeakSpeedMs = vPeak, TerminalSpeedMs = vPeak * 0.24f,
                        NormalForceN = loadN, RailClearanceM = tr.ThreadClearanceM,
                        StartPositionM = rot.Spec.PositionM, EndPositionM = mat.Spec.PositionM
                    });
                    if (tr.ThreadClearanceM > 1e-5f)
                        AddImpact(plan, tCur + 0.004f, rot, mat, 0.06f * Math.Min(rot.MassKg, mat.MassKg),
                            MathEx.Clamp(vPeak * (0.25f + 450f * tr.ThreadClearanceM), 0.04f, 1.4f), host: host);
                    tCur += strokeDur;
                    if (s < strokes - 1) tCur += MathEx.Clamp(0.145f + 0.045f * rng.NextFloat(), 0.11f, 0.22f);
                }
                if (tr.SeatAtEnd && tr.AxialPreloadEndN >= tr.AxialPreloadStartN)
                {
                    float tSeat = tCur;
                    plan.Slides.Add(new InverseContinuousSlideEvent
                    {
                        StartTimeSec = Math.Max(tr.StartTimeSec, tSeat - 0.065f), DurationSec = 0.065f, MovingPart = rot, GuidePart = mat,
                        HostEnclosure = host, TravelDistanceM = strokeRad * helixPerRad,
                        InitialSpeedMs = Math.Max(0.03f, vPeakLast * 0.65f), PeakSpeedMs = Math.Max(0.04f, vPeakLast * 0.50f),
                        TerminalSpeedMs = 0.01f, NormalForceN = Math.Max(2.5f, tr.AxialPreloadEndN * 1.55f), RailClearanceM = 0f,
                        StartPositionM = rot.Spec.PositionM, EndPositionM = mat.Spec.PositionM
                    });
                }
            }
        }

        internal static void CompileElasticReleases(InverseSceneSpec spec, CompiledInversePlan plan)
        {
            foreach (var er in spec.ElasticReleases)
            {
                if (er.DeflectionM <= 1e-6f) continue;
                var elastic = plan.PartsById[er.ElasticPartId];
                var stop = plan.PartsById[er.StopPartId];
                var host = ResolveHost(plan, er.HostEnclosurePartId, stop, elastic);
                float k = er.StiffnessNPerM > 0f ? er.StiffnessNPerM : DeriveCantileverStiffness(elastic);
                float mEff = Math.Max(1e-5f, 0.33f * elastic.MassKg);
                float energy = 0.5f * k * er.DeflectionM * er.DeflectionM + er.PreloadForceN * er.DeflectionM;
                if (energy <= 1e-9f) continue;
                float vRel = MathEx.Clamp((float)Math.Sqrt(2.0 * 0.72 * energy / mEff), 0.01f, 20f);
                float tRel = er.StartTimeSec + er.LoadDurationSec;
                float sealedAtRel = QuerySealedRatio(plan, host, tRel);
                if (er.LoadDurationSec > 0.005f)
                {
                    plan.Slides.Add(new InverseContinuousSlideEvent
                    {
                        StartTimeSec = er.StartTimeSec, DurationSec = er.LoadDurationSec, MovingPart = elastic, GuidePart = stop,
                        TravelDistanceM = er.DeflectionM, HostEnclosure = host,
                        InitialSpeedMs = Math.Max(0.03f, er.DeflectionM / er.LoadDurationSec * 0.5f),
                        PeakSpeedMs = Math.Max(0.05f, er.DeflectionM / er.LoadDurationSec * 1.25f),
                        TerminalSpeedMs = Math.Max(0.04f, er.DeflectionM / er.LoadDurationSec * 0.85f),
                        NormalForceN = Math.Max(0.5f, er.PreloadForceN + 0.5f * k * er.DeflectionM),
                        StartPositionM = elastic.Spec.PositionM, EndPositionM = stop.Spec.PositionM
                    });
                    if (er.PreloadForceN > 0.5f)
                        AddImpact(plan, Math.Max(er.StartTimeSec, tRel - Math.Min(0.009f, er.LoadDurationSec * 0.25f)), elastic, stop, 0.22f * mEff, MathEx.Clamp(vRel * 0.36f, 0.32f, 3.0f), sealedAtRel, 0.65f, 0.05f, true, host);
                }
                AddImpact(plan, tRel, elastic, stop, mEff, vRel, sealedAtRel, MathEx.Clamp01((er.PreloadForceN + k * er.DeflectionM) / 30f), host != null ? 0.20f : 0.12f, true, host);
                float tn = MathEx.Clamp((float)(2.0 * Math.PI * Math.Sqrt(mEff / Math.Max(10f, k))), 0.0022f, 0.016f);
                float eReb = PairRestitution(elastic, stop) * 0.58f;
                float vCur = vRel * eReb;
                float tCur = tRel;
                for (int r = 1; r <= er.ReboundCount; r++)
                {
                    if (vCur < 0.12f) break;
                    tCur += tn * (float)Math.Pow(0.75, r - 1);
                    AddImpact(plan, tCur, elastic, stop, mEff * (float)Math.Pow(0.60, r), vCur, sealedAtRel, 0.85f, 0.05f, true, host);
                    vCur *= eReb * 0.72f;
                }
                float fNat = MathEx.Clamp((float)(Math.Sqrt(Math.Max(10f, k) / mEff) / (2.0 * Math.PI)), 85f, 3200f);
                float loss = MathEx.Clamp01(elastic.MaterialDef.BaseDamping / 58f * 0.72f + elastic.MaterialDef.ViscoelasticLoss * 0.90f);
                float slend = 1f - MathEx.Clamp01((MinDimension(elastic) / Math.Max(0.002f, MaxDimension(elastic))) / 0.28f);
                float autoRing = (1f - loss) * (1f - loss) * (0.25f + 0.75f * slend) * 0.65f;
                float springMix = er.SpringRingRatio >= 0f ? er.SpringRingRatio : autoRing;
                if (springMix > 0.03f)
                {
                    float tension = MathEx.Clamp01(0.25f + 0.50f * (float)Math.Log10(1.0 + k * 0.002) + 0.20f * MathEx.Clamp01(er.PreloadForceN / 20f));
                    float coilMm = MathEx.Clamp((4800f / fNat) * (0.72f + 0.65f * tension), 4f, 240f);
                    plan.ElasticRings.Add(new InverseElasticRingEvent
                    {
                        TimeSec = tRel, ElasticPart = elastic, HostEnclosure = host, NaturalFreqHz = fNat,
                        SpringMix = springMix, Tension = tension, CoilSizeMm = coilMm,
                        SupportDecayMs = elastic.DerivedSupportDecayMs > 0f ? elastic.DerivedSupportDecayMs : 120f,
                        EnergyJ = energy, ReleaseSpeedMs = vRel, PositionM = stop.Spec.PositionM
                    });
                }
            }
        }

    }
}
