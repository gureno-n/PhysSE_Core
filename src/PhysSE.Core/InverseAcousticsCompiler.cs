using System;

namespace PhysSE.Core
{
    public static class InverseAcousticsCompiler
    {
        public static CompiledInversePlan Compile(InverseSceneSpec spec)
        {
            if (spec == null) throw new ArgumentNullException(nameof(spec));
            spec.Validate();
            var plan = new CompiledInversePlan { Scene = spec };
            foreach (var part in spec.Parts)
                plan.PartsById[part.Id] = DerivedPartPhysics.Derive(part, spec.Microphone);
            var rng = new DeterministicRng(spec.Seed ^ 0x5E2D91A3);

            DerivedPartPhysics ResolveHost(DerivedPartPhysics p) =>
                p.Spec.Support.Kind == InverseSupportKind.FastenedToParent
                && !string.IsNullOrEmpty(p.Spec.Support.ParentPartId)
                && plan.PartsById.TryGetValue(p.Spec.Support.ParentPartId, out var host) ? host : null;

            InverseImpactContactEvent AddImpact(float time, DerivedPartPhysics a, DerivedPartPhysics b,
                float mass, float speed, float sealedRatio, float preload, float support = 0f,
                bool elastic = false, DerivedPartPhysics host = null)
            {
                var e = MakeImpact(time, a, b, mass, speed);
                e.SealedRatioAtImpact = sealedRatio;
                e.PreloadRatio = preload;
                e.VerticalSupportImpulseNs = support * e.ImpulseNs;
                e.IsElasticSnapRelease = elastic;
                e.HostEnclosure = host ?? ResolveHost(b) ?? ResolveHost(a);
                plan.Impacts.Add(e);
                return e;
            }

            void AddCavity(DerivedPartPhysics p, float start, float end,
                float openStart, float openEnd, float lenStart, float lenEnd)
            {
                var track = new DynamicCavityTrack { EnclosurePart = p };
                track.Keyframes.Add(new CavityApertureKeyframe
                    { TimeSec = start, OpenRatio = openStart, EffectiveLengthM = lenStart });
                track.Keyframes.Add(new CavityApertureKeyframe
                    { TimeSec = end, OpenRatio = openEnd, EffectiveLengthM = lenEnd });
                plan.DynamicCavities.Add(track);
            }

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
                if (stalled || theta > 1e-3f || omega <= 1e-4f) continue;
                float tHit = h.StartTimeSec + t;
                float vRim = MathEx.Clamp(r * omega, 0.04f, 25f);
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
                    AddCavity(basePart, h.StartTimeSec, tHit, MathEx.Clamp01(h.InitialAngleRad / 0.55f),
                        h.FinalOpenApertureRatio, basePart.CavityCharacteristicLengthM, basePart.CavityCharacteristicLengthM);
                if (h.RimInterferenceDepthM > 1e-5f)
                {
                    float lipH = Math.Max(0.002f, h.RimInterferenceHeightM);
                    float dtLip = MathEx.Clamp(lipH / Math.Max(0.15f, vRim * 0.78f), 0.024f, 0.058f);
                    float speed = MathEx.Clamp(vRim * 0.95f + 380f * h.RimInterferenceDepthM
                        * (moving.LongitudinalSoundSpeedMs / 2200f), 0.55f, 4.8f);
                    AddImpact(Math.Max(h.StartTimeSec, tHit - dtLip), moving, basePart,
                        Math.Max(1e-4f, 0.075f * mass), speed, 0.35f, 0.72f, 0.08f, true);
                }
                float tol = moving.Spec.GeometricToleranceM + basePart.Spec.GeometricToleranceM;
                float span = Math.Max(basePart.Spec.DimensionsM.X, basePart.Spec.DimensionsM.Z);
                float ePair = PairRestitution(moving, basePart);
                AddImpact(tHit, moving, basePart, (h.RimInterferenceDepthM > 1e-5f ? 0.14f : 0.32f) * mass,
                    vRim * (h.RimInterferenceDepthM > 1e-5f ? 0.94f : 0.92f), 0.65f,
                    h.RimInterferenceDepthM > 1e-5f ? 0.42f : 0.45f,
                    h.RimInterferenceDepthM > 1e-5f ? 0.30f : 0.35f);
                float skew = MathEx.Clamp((tol + 0.0035f * span) / Math.Max(0.18f, vRim), 0.005f, 0.044f);
                float tSeat = tHit + skew;
                AddImpact(tSeat, moving, basePart, (h.RimInterferenceDepthM > 1e-5f ? 0.80f : 0.85f) * mass,
                    vRim, 1f - h.FinalOpenApertureRatio,
                    h.RimInterferenceDepthM > 1e-5f ? 0.86f : 0.62f, 1f);
                float eEff = ePair * (h.RimInterferenceDepthM > 1e-5f ? 0.28f : 0.60f);
                float rebound = vRim * eEff;
                for (int k = 1; k <= 3 && rebound > 0.09f; k++)
                {
                    tSeat += MathEx.Clamp(2f * rebound / (h.GravityMps2 + 16f), 0.012f, 0.052f);
                    AddImpact(tSeat, moving, basePart,
                        (h.RimInterferenceDepthM > 1e-5f ? 0.28f : Math.Max(0.12f, 0.34f - 0.08f * k)) * mass,
                        rebound, 1f - h.FinalOpenApertureRatio, 0.78f,
                        h.RimInterferenceDepthM > 1e-5f ? 0.35f : 0.38f);
                    rebound *= eEff * 0.72f;
                }
            }

            foreach (var s in spec.LinearSlides)
            {
                var moving = plan.PartsById[s.MovingPartId];
                var guide = plan.PartsById[s.GuidePartId];
                float dist = s.TravelDistanceM < 0f ? s.StrokeLengthM : Math.Min(s.TravelDistanceM, s.StrokeLengthM);
                if (s.StrokeLengthM <= 1e-5f || dist <= 1e-5f
                    || (s.PeakSpeedMs <= 1e-4f && s.InitialSpeedMs <= 1e-4f && s.TerminalSpeedMs <= 1e-4f)) continue;
                float avg = Math.Max(0.04f, 0.2f * s.InitialSpeedMs + 0.55f * s.PeakSpeedMs + 0.25f * s.TerminalSpeedMs);
                float dur = s.SlideDurationSec > 0.01f ? s.SlideDurationSec : MathEx.Clamp(dist / avg, 0.04f, 10f);
                plan.Slides.Add(new InverseContinuousSlideEvent
                {
                    StartTimeSec = s.StartTimeSec, DurationSec = dur, MovingPart = moving, GuidePart = guide,
                    InitialSpeedMs = s.InitialSpeedMs, PeakSpeedMs = s.PeakSpeedMs, TerminalSpeedMs = s.TerminalSpeedMs,
                    NormalForceN = moving.MassKg * 9.81f + s.ExternalNormalLoadN, RailClearanceM = s.RailClearanceM,
                    OpenRatioStart = s.CavityOpenStartRatio, OpenRatioEnd = s.CavityOpenEndRatio,
                    StartPositionM = moving.Spec.PositionM, EndPositionM = guide.Spec.PositionM
                });
                if (guide.IsHollow || moving.IsHollow)
                {
                    var p = !moving.IsHollow || (guide.IsHollow && guide.CavityVolumeM3 >= moving.CavityVolumeM3) ? guide : moving;
                    float len = p.CavityCharacteristicLengthM;
                    AddCavity(p, s.StartTimeSec, s.StartTimeSec + dur, s.CavityOpenStartRatio,
                        s.CavityOpenEndRatio, len, Math.Max(0.03f, len * 0.38f));
                }
                if (s.RailClearanceM > 0.0002f && dur >= 0.14f)
                {
                    float[] fractions = { 0.22f, 0.51f, 0.79f };
                    foreach (float fraction in fractions)
                    {
                        float u = fraction + (rng.NextFloat() - 0.5f) * 0.025f;
                        float speed = MathEx.Clamp(0.07f + 55f * s.RailClearanceM * s.PeakSpeedMs, 0.06f, 0.28f);
                        AddImpact(s.StartTimeSec + dur * u, moving, guide, 0.12f * moving.MassKg, speed,
                            1f - MathEx.Lerp(s.CavityOpenStartRatio, s.CavityOpenEndRatio, u), 0.75f, 0.15f);
                    }
                }
                bool reachesStop = !string.IsNullOrEmpty(s.StopTargetPartId)
                    && (s.TravelDistanceM < 0f || s.TravelDistanceM >= s.StrokeLengthM - 1e-5f) && s.TerminalSpeedMs >= 0.04f;
                if (!reachesStop) continue;
                var stop = plan.PartsById[s.StopTargetPartId];
                float tStop = s.StartTimeSec + dur;
                AddImpact(tStop, moving, stop, 0.30f * moving.MassKg, s.TerminalSpeedMs * 0.90f,
                    1f - s.CavityOpenEndRatio, 0.72f);
                float skew = MathEx.Clamp((moving.Spec.GeometricToleranceM + stop.Spec.GeometricToleranceM
                    + 0.0025f * Math.Max(moving.Spec.DimensionsM.X, moving.Spec.DimensionsM.Y))
                    / Math.Max(0.15f, s.TerminalSpeedMs), 0.004f, 0.024f);
                AddImpact(tStop + skew, moving, stop, 0.85f * moving.MassKg, s.TerminalSpeedMs,
                    1f - s.CavityOpenEndRatio, 0.86f, 0.16f);
                plan.AirEvents.Add(new InverseAirDisplacementEvent
                {
                    PeakTimeSec = tStop, DurationSec = 0.06f,
                    DisplacedFlowM3PerSec = moving.PanelAreaXyM2 * s.TerminalSpeedMs,
                    GapCharacteristicHz = 95f, PositionM = stop.Spec.PositionM
                });
            }

            foreach (var c in spec.CamSnaps)
            {
                var act = plan.PartsById[c.ActuatorPartId];
                var cat = plan.PartsById[c.CatchPartId];
                var host = !string.IsNullOrEmpty(c.HostEnclosurePartId) ? plan.PartsById[c.HostEnclosurePartId]
                    : (ResolveHost(cat) ?? ResolveHost(act));
                if (c.ActuationSpeedMs <= 1e-4f || c.CamTravelM <= 1e-5f) continue;
                float climb = MathEx.Clamp(c.CamTravelM / c.ActuationSpeedMs, 0.012f, 0.45f);
                float t0 = c.StartTimeSec, tSnap = t0 + climb;
                float sealedAtSnap = QuerySealedRatio(plan, host, tSnap);
                float support = host != null ? (host.Spec.Support.Kind == InverseSupportKind.RestingOnSurface ? 0.22f : 0.15f) : 0f;
                AddImpact(t0, act, cat, 0.35f * act.MassKg,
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
                float energy = 0.5f * stiffness * c.InterferenceHeightM * c.InterferenceHeightM
                    + c.PreloadForceN * c.InterferenceHeightM;
                float speed = MathEx.Clamp((float)Math.Sqrt(2.0 * 0.68 * energy / Math.Max(1e-5, act.MassKg)), 1.1f, 14f);
                AddImpact(tSnap, act, cat, 0.85f * act.MassKg, speed, sealedAtSnap, 0.90f,
                    support, true, host);
                AddImpact(tSnap + 0.0042f, act, cat, 0.40f * act.MassKg, speed * 0.48f, sealedAtSnap, 0.94f, support, true, host);
            }

            CompileFreeImpacts(spec, plan, rng);
            CompileRolling(spec, plan);
            CompileRotaryRatchets(spec, plan, rng);
            CompileThreadedRotations(spec, plan, rng);
            CompileElasticReleases(spec, plan);
            CompileSheetDeformations(spec, plan, rng);
            CompileFluidInteractions(spec, plan, rng);
            CompileAirflows(spec, plan);
            CompileCombustion(spec, plan);
            plan.SheetDeformations.Sort((a, b) => a.StartTimeSec.CompareTo(b.StartTimeSec));
            plan.FluidPours.Sort((a, b) => a.StartTimeSec.CompareTo(b.StartTimeSec));
            plan.FluidImpacts.Sort((a, b) => a.TimeSec.CompareTo(b.TimeSec));
            plan.Airflows.Sort((a, b) => a.StartTimeSec.CompareTo(b.StartTimeSec));
            plan.Combustions.Sort((a, b) => a.StartTimeSec.CompareTo(b.StartTimeSec));
            plan.Fractures.Sort((a, b) => a.TimeSec.CompareTo(b.TimeSec));
            plan.Rolls.Sort((a, b) => a.StartTimeSec.CompareTo(b.StartTimeSec));
            plan.RotaryRatchets.Sort((a, b) => a.StartTimeSec.CompareTo(b.StartTimeSec));
            plan.ElasticRings.Sort((a, b) => a.TimeSec.CompareTo(b.TimeSec));
            plan.AirEvents.Sort((a, b) => a.PeakTimeSec.CompareTo(b.PeakTimeSec));
            plan.Impacts.Sort((a, b) => a.TimeSec.CompareTo(b.TimeSec));
            plan.Slides.Sort((a, b) => a.StartTimeSec.CompareTo(b.StartTimeSec));
            float maxEventEnd = 0f;
            foreach (var e in plan.Impacts) maxEventEnd = Math.Max(maxEventEnd, e.TimeSec);
            foreach (var e in plan.Slides) maxEventEnd = Math.Max(maxEventEnd, e.StartTimeSec + e.DurationSec);
            foreach (var e in plan.AirEvents) maxEventEnd = Math.Max(maxEventEnd, e.PeakTimeSec + e.DurationSec * 0.5f);
            foreach (var track in plan.DynamicCavities)
                foreach (var frame in track.Keyframes) maxEventEnd = Math.Max(maxEventEnd, frame.TimeSec);
            foreach (var e in plan.Fractures)
            {
                maxEventEnd = Math.Max(maxEventEnd, e.TimeSec + DebrisSynthesizer.FractureWindowSec(
                    (e.FracturedIsStriker ? e.Striker : e.Receiver).Spec.Material));
                e.DebrisDrops.Sort((a, b) => a.FloorHitTimeSec.CompareTo(b.FloorHitTimeSec));
                e.DebrisRolls.Sort((a, b) => a.StartTimeSec.CompareTo(b.StartTimeSec));
                foreach (var drop in e.DebrisDrops) maxEventEnd = Math.Max(maxEventEnd, drop.FloorHitTimeSec + 0.22f);
                foreach (var roll in e.DebrisRolls) maxEventEnd = Math.Max(maxEventEnd, roll.StartTimeSec + roll.DurationSec);
            }
            foreach (var e in plan.Rolls) maxEventEnd = Math.Max(maxEventEnd, e.StartTimeSec + e.DurationSec);
            foreach (var e in plan.RotaryRatchets) maxEventEnd = Math.Max(maxEventEnd, e.StartTimeSec + e.DurationSec);
            foreach (var e in plan.ElasticRings) maxEventEnd = Math.Max(maxEventEnd, e.TimeSec + e.SupportDecayMs * 0.001f);
            foreach (var e in plan.SheetDeformations)
            {
                maxEventEnd = Math.Max(maxEventEnd, e.StartTimeSec + e.DurationSec);
                foreach (float time in e.BucklingSnapTimesSec)
                    maxEventEnd = Math.Max(maxEventEnd, time + e.SnapPulseWidthSec);
            }
            foreach (var e in plan.FluidPours) maxEventEnd = Math.Max(maxEventEnd, e.StartTimeSec + e.DurationSec);
            foreach (var e in plan.FluidImpacts) maxEventEnd = Math.Max(maxEventEnd, e.TimeSec + e.EstimatedTailSec);
            foreach (var e in plan.Airflows) maxEventEnd = Math.Max(maxEventEnd, e.StartTimeSec + e.DurationSec);
            foreach (var e in plan.Combustions) maxEventEnd = Math.Max(maxEventEnd, e.StartTimeSec + e.DurationSec);
            plan.EstimatedDurationSec = spec.DurationSec > 0.02f ? MathEx.Clamp(spec.DurationSec, 0.1f, 30f)
                : MathEx.Clamp(maxEventEnd + 0.55f, 0.35f, 20f);
            return plan;
        }


        private static DerivedPartPhysics ResolveHost(CompiledInversePlan plan, DerivedPartPhysics p) =>
            p.Spec.Support.Kind == InverseSupportKind.FastenedToParent
            && !string.IsNullOrEmpty(p.Spec.Support.ParentPartId)
            && plan.PartsById.TryGetValue(p.Spec.Support.ParentPartId, out var host) ? host : null;

        private static DerivedPartPhysics ResolveHost(CompiledInversePlan plan, string id,
            DerivedPartPhysics a, DerivedPartPhysics b) =>
            !string.IsNullOrEmpty(id) ? plan.PartsById[id] : (ResolveHost(plan, a) ?? ResolveHost(plan, b));

        private static float QuerySealedRatio(CompiledInversePlan plan, DerivedPartPhysics host, float timeSec)
        {
            if (host == null || !host.IsHollow) return 0f;
            foreach (var track in plan.DynamicCavities)
            {
                if (track.EnclosurePart != host || track.Keyframes.Count == 0) continue;
                var frames = track.Keyframes;
                float open = frames[0].OpenRatio;
                if (timeSec > frames[0].TimeSec)
                {
                    open = frames[frames.Count - 1].OpenRatio;
                    for (int i = 1; i < frames.Count; i++)
                    {
                        if (timeSec > frames[i].TimeSec) continue;
                        float dt = frames[i].TimeSec - frames[i - 1].TimeSec;
                        open = MathEx.Lerp(frames[i - 1].OpenRatio, frames[i].OpenRatio,
                            dt > 0f ? MathEx.Clamp01((timeSec - frames[i - 1].TimeSec) / dt) : 1f);
                        break;
                    }
                }
                return 1f - MathEx.Clamp01(open);
            }
            return host.Spec.OpenFaces == 0 ? 0.96f : 0.22f;
        }

        private static float MinDimension(DerivedPartPhysics p) =>
            Math.Min(p.Spec.DimensionsM.X, Math.Min(p.Spec.DimensionsM.Y, p.Spec.DimensionsM.Z));

        private static float MaxDimension(DerivedPartPhysics p) =>
            Math.Max(p.Spec.DimensionsM.X, Math.Max(p.Spec.DimensionsM.Y, p.Spec.DimensionsM.Z));

        private static float DeriveCantileverStiffness(DerivedPartPhysics part)
        {
            float dx = part.Spec.DimensionsM.X, dy = part.Spec.DimensionsM.Y, dz = part.Spec.DimensionsM.Z;
            float min = Math.Min(dx, Math.Min(dy, dz)), max = Math.Max(dx, Math.Max(dy, dz));
            float len = Math.Max(0.008f, max);
            float thick = Math.Max(0.0003f, part.IsHollow ? part.EffectiveWallM : min);
            float width = Math.Max(0.002f, dx + dy + dz - min - max);
            return MathEx.Clamp((float)(3.0 * part.MaterialDef.YoungsModulusGpa * 1e9
                * width * thick * thick * thick / (12.0 * len * len * len)), 50f, 250000f);
        }

        private static InverseImpactContactEvent AddImpact(CompiledInversePlan plan, float time,
            DerivedPartPhysics a, DerivedPartPhysics b, float mass, float speed, float sealedRatio = 0f,
            float preload = 0f, float support = 0f, bool elastic = false, DerivedPartPhysics host = null)
        {
            var e = MakeImpact(time, a, b, mass, speed);
            e.HostEnclosure = host ?? ResolveHost(plan, b) ?? ResolveHost(plan, a);
            e.SealedRatioAtImpact = sealedRatio;
            e.PreloadRatio = preload;
            e.VerticalSupportImpulseNs = support * e.ImpulseNs;
            e.IsElasticSnapRelease = elastic;
            plan.Impacts.Add(e);
            return e;
        }

        private static InverseImpactContactEvent AddFreeImpact(CompiledInversePlan plan, float time,
            DerivedPartPhysics moving, DerivedPartPhysics target, float mass, float speed, Vec3 position,
            float tangent = 0f, float support = 0f)
        {
            var e = AddImpact(plan, time, moving, target, mass, speed,
                QuerySealedRatio(plan, target, time), support: support);
            e.IsFreeImpact = true;
            e.ContactPositionM = position;
            e.TangentialSpeedMs = tangent;
            return e;
        }

        private static float ThinAmp(DerivedPartPhysics p)
        {
            float w = p.IsHollow ? p.EffectiveWallM : MinDimension(p);
            float slend = w / Math.Max(0.01f, p.EquivalentBody.Size);
            return slend < 0.25f ? MathEx.Clamp((float)Math.Pow(0.25f / Math.Max(0.005f, slend), 0.42), 1f, 3.2f) : 1f;
        }

        private static void CompileFreeImpacts(InverseSceneSpec spec, CompiledInversePlan plan, DeterministicRng rng)
        {
            foreach (var fi in spec.FreeImpacts)
            {
                if (fi.DropHeightM <= 1e-5f && fi.InitialVelocityMs.Length <= 1e-4f && fi.AngularSpeedRadSec <= 1e-4f) continue;
                var moving = plan.PartsById[fi.MovingPartId];
                var target = !string.IsNullOrEmpty(fi.TargetPartId) ? plan.PartsById[fi.TargetPartId]
                    : DerivedPartPhysics.DeriveFloor(spec.Room, spec.Microphone, moving.Spec.PositionM);
                float vx = fi.InitialVelocityMs.X, vy = fi.InitialVelocityMs.Y, vz = fi.InitialVelocityMs.Z, g = fi.GravityMps2;
                float tFall, vNormal;
                Vec3 hitPos;
                if (fi.DropHeightM > 1e-5f)
                {
                    if (g > 0.01f)
                    {
                        float vDown = (float)Math.Sqrt(Math.Max(0f, vy * vy + 2f * g * fi.DropHeightM));
                        tFall = Math.Max(0f, (vy + vDown) / g);
                        vNormal = vDown;
                    }
                    else if (vy < -1e-4f) { tFall = fi.DropHeightM / (-vy); vNormal = -vy; }
                    else continue;
                    float topY = !string.IsNullOrEmpty(fi.TargetPartId) ? target.Spec.PositionM.Y + target.Spec.DimensionsM.Y * 0.5f : 0f;
                    hitPos = new Vec3(moving.Spec.PositionM.X + vx * tFall, topY, moving.Spec.PositionM.Z + vz * tFall);
                }
                else
                {
                    tFall = 0f;
                    vNormal = Math.Abs(vy) > 1e-4f ? Math.Abs(vy) : fi.InitialVelocityMs.Length;
                    hitPos = !string.IsNullOrEmpty(fi.TargetPartId) ? target.Spec.PositionM : new Vec3(moving.Spec.PositionM.X, 0f, moving.Spec.PositionM.Z);
                }
                float vHoriz = (float)Math.Sqrt(vx * vx + vz * vz);
                Vec3 horizDir = vHoriz > 1e-4f ? new Vec3(vx / vHoriz, 0f, vz / vHoriz) : new Vec3(1f, 0f, 0f);
                float minDim = MinDimension(moving), maxDim = MaxDimension(moving);
                float vTan = vHoriz + fi.AngularSpeedRadSec * Math.Max(0.004f, 0.5f * maxDim);
                float t0 = fi.StartTimeSec + tFall;
                float severity = 0f, fracDamp = 0f, intactScale = 1f;
                bool fracA = false;
                if (fi.AllowBrittleFracture && (moving.MaterialDef.CanBrittleFracture || target.MaterialDef.CanBrittleFracture))
                {
                    float eA = moving.MaterialDef.YoungsModulusGpa * MathEx.Lerp(0.45f, 1.35f, moving.EquivalentBody.Hardness);
                    float eB = target.MaterialDef.YoungsModulusGpa * MathEx.Lerp(0.45f, 1.35f, target.EquivalentBody.Hardness);
                    float eEff = 1f / (1f / Math.Max(0.2f, eA) + 1f / Math.Max(0.2f, eB));
                    float rhoEff = (moving.MaterialDef.DensityKgM3 * target.MaterialDef.DensityKgM3)
                        / Math.Max(100f, moving.MaterialDef.DensityKgM3 + target.MaterialDef.DensityKgM3) * 2f;
                    float stressMpa = 0.62f * (float)Math.Pow(Math.Max(0.5f, eEff), 0.75)
                        * (float)Math.Pow(Math.Max(0.1f, rhoEff / 2500.0), 0.25) * (float)Math.Pow(Math.Max(0.1f, vNormal), 0.60);
                    float ratioA = moving.MaterialDef.CanBrittleFracture ? stressMpa * ThinAmp(moving) / Math.Max(1f, moving.MaterialDef.FractureStressThresholdMpa) : 0f;
                    float ratioB = target.MaterialDef.CanBrittleFracture ? stressMpa * ThinAmp(target) / Math.Max(1f, target.MaterialDef.FractureStressThresholdMpa) : 0f;
                    float bestRatio = Math.Max(ratioA, ratioB);
                    if (bestRatio > 1f)
                    {
                        fracA = ratioA >= ratioB;
                        severity = MathEx.Clamp01(0.28f + 0.55f * (bestRatio - 1f));
                        var fracPart = fracA ? moving : target;
                        fracDamp = 4.60517f * severity / DebrisSynthesizer.FractureWindowSec(fracPart.Spec.Material);
                        intactScale = MathEx.Clamp01(1f - 2.8f * severity);
                        var fracture = new InverseFractureEvent
                        {
                            TimeSec = t0, Striker = moving, Receiver = target,
                            HostEnclosure = ResolveHost(plan, target) ?? ResolveHost(plan, moving),
                            FracturedIsStriker = fracA, NormalSpeedMs = vNormal, Severity = severity,
                            FragmentScale = fi.FractureFragmentScale, ContactPositionM = hitPos
                        };
                        if (fi.FractureFragmentScale > 0.02f && g > 0.05f)
                        {
                            float fracInt = severity * (0.35f + 0.65f * fi.FractureFragmentScale);
                            float velScatter = vNormal <= 8f ? MathEx.Clamp(vNormal / 3.4f, 0.25f, 2.35f)
                                : Math.Min(6.2f, 2.35f + 2f * (float)Math.Log10(1.0 + (vNormal - 8.0) / 5.5));
                            bool isPlainGlass = fracPart.Spec.Material == MaterialId.Glass;
                            bool isTempered = fracPart.Spec.Material == MaterialId.TemperedGlass;
                            int pieces = isPlainGlass ? MathEx.Clamp((int)Math.Round(MathEx.Lerp(10f, 20f, MathEx.Clamp01(fracInt * (0.65f + 0.35f * velScatter)))), 9, 22)
                                : isTempered ? MathEx.Clamp((int)Math.Round(MathEx.Lerp(16f, 34f, MathEx.Clamp01(fracInt * (0.72f + 0.35f * velScatter)))), 14, 36)
                                : MathEx.Clamp((int)Math.Round(MathEx.Lerp(6f, 18f, MathEx.Clamp01(fracInt * (0.45f + fracPart.MaterialDef.Brittleness * 0.65f)))), 4, 20);
                            for (int i = 0; i < pieces; i++)
                            {
                                float sizeRank = (i + rng.NextFloat()) / Math.Max(1, pieces);
                                float sizeRatio;
                                int tier;
                                if (isTempered)
                                {
                                    sizeRatio = rng.Range(0.018f, 0.065f);
                                    tier = 0;
                                }
                                else if (sizeRank < 0.26f)
                                {
                                    sizeRatio = rng.Range(0.18f, 0.36f);
                                    tier = 2;
                                }
                                else if (sizeRank < 0.66f)
                                {
                                    sizeRatio = rng.Range(0.08f, 0.18f);
                                    tier = 1;
                                }
                                else
                                {
                                    sizeRatio = rng.Range(0.032f, 0.085f);
                                    tier = 0;
                                }
                                float size = MathEx.Clamp(fracPart.EquivalentBody.Size * fi.FractureFragmentScale * sizeRatio, 0.002f, 0.12f);
                                float angle = rng.Range(0f, 6.2831853f);
                                Vec3 direction = new Vec3((float)Math.Cos(angle), 0f, (float)Math.Sin(angle));
                                bool lowerZone = (i % 2 == 0);
                                float posY = hitPos.Y + (lowerZone
                                    ? rng.Range(0.006f, Math.Max(0.018f, 0.28f * fracPart.Spec.DimensionsM.Y))
                                    : rng.Range(0.03f, Math.Max(0.05f, 0.85f * fracPart.Spec.DimensionsM.Y)));
                                float up = (lowerZone ? rng.Range(0.02f, 0.24f) : rng.Range(0.10f, 0.68f)) * velScatter;
                                float speedH = (lowerZone ? rng.Range(0.22f, 1.15f) : rng.Range(0.15f, 0.85f)) * velScatter * (0.35f + fracInt);
                                float time = t0 + (lowerZone ? rng.Range(0.002f, 0.024f) : rng.Range(0.006f, 0.042f));
                                Vec3 pos = new Vec3(hitPos.X, posY, hitPos.Z);
                                float floorY = hitPos.Y;
                                float restBase = isPlainGlass ? (tier == 0 ? 0.46f : (tier == 1 ? 0.39f : 0.31f))
                                    : (isTempered ? 0.36f : MathEx.Lerp(0.46f, 0.28f, fracPart.MaterialDef.Brittleness));
                                int bounces = isTempered ? rng.RangeInt(2, 6)
                                    : (isPlainGlass ? (tier == 0 ? rng.RangeInt(3, 7) : rng.RangeInt(2, 5)) : rng.RangeInt(3, 7));
                                for (int j = 0; j <= bounces; j++)
                                {
                                    float down = (float)Math.Sqrt(up * up + 2f * g * Math.Max(0f, pos.Y - floorY));
                                    float dt = (up + down) / g;
                                    if (dt < 0.008f || time + dt > t0 + 4.5f) break;
                                    Vec3 hit = new Vec3(pos.X + direction.X * speedH * dt, floorY, pos.Z + direction.Z * speedH * dt);
                                    fracture.DebrisDrops.Add(new DebrisDropEvent(time, time + dt, pos, hit, down, size,
                                        false, j, tier, rng.RangeInt(0, int.MaxValue)));
                                    time += dt;
                                    pos = hit;
                                    up = down * restBase * rng.Range(0.85f, 1.12f);
                                    speedH *= 0.78f;
                                }
                                if (i >= 3 || time >= t0 + 4.5f || Math.Abs(pos.Y - floorY) > 1e-4f) continue;
                                float duration = Math.Min(t0 + 4.5f - time, isPlainGlass || isTempered ? rng.Range(0.04f, 0.11f) : rng.Range(0.15f, 0.65f));
                                fracture.DebrisRolls.Add(new RollingEvent(time, duration, pos,
                                    pos + direction * (speedH * duration * 0.5f), speedH, size * 0.5f, size,
                                    true, !(isPlainGlass || isTempered), rng.RangeInt(0, int.MaxValue)));
                            }
                        }
                        plan.Fractures.Add(fracture);
                    }
                }
                var primary = AddFreeImpact(plan, t0, moving, target, moving.MassKg, vNormal, hitPos, vTan,
                    target.Spec.Support.Kind == InverseSupportKind.RestingOnSurface ? 1f : 0.35f);
                primary.FractureDampingStriker = fracA ? fracDamp : 0f;
                primary.FractureDampingReceiver = (!fracA && severity > 0f) ? fracDamp : 0f;
                if (intactScale > 0.08f && g > 0.1f)
                {
                    bool isFlatThin = !moving.IsHollow && minDim / Math.Max(0.001f, maxDim) < 0.22f;
                    float ePair = MathEx.Clamp((float)Math.Sqrt(Math.Max(0.02f, moving.MaterialDef.Restitution * target.MaterialDef.Restitution)), 0.14f, 0.78f);
                    float shapeE = (moving.Spec.Shape == ShapeKind.Sphere || (moving.Spec.Shape == ShapeKind.Cylinder && !isFlatThin)) ? 1f : (isFlatThin ? 0.86f : 0.82f);
                    float vCur = vNormal, tCur = t0, vH = vHoriz;
                    Vec3 curPos = hitPos;
                    for (int b = 1; b <= fi.MaxBounces; b++)
                    {
                        vCur *= ePair * shapeE * rng.Range(0.93f, 1.04f);
                        if (vCur < 0.08f) break;
                        float dtAir = 2f * vCur / g;
                        if (dtAir < 0.008f || tCur + dtAir > t0 + 6f) break;
                        tCur += dtAir;
                        curPos = new Vec3(curPos.X + horizDir.X * vH * dtAir, hitPos.Y, curPos.Z + horizDir.Z * vH * dtAir);
                        vH *= 0.86f;
                        AddFreeImpact(plan, tCur, moving, target, moving.MassKg * intactScale, vCur, curPos, vH,
                            target.Spec.Support.Kind == InverseSupportKind.RestingOnSurface ? 0.85f : 0.30f);
                    }
                    if (isFlatThin && intactScale > 0.25f)
                    {
                        float dtRock = MathEx.Clamp(0.026f + 0.018f * (maxDim / 0.03f), 0.014f, 0.048f);
                        float vRock = MathEx.Clamp(Math.Max(0.18f, vCur * 0.85f), 0.14f, 0.95f);
                        for (int r = 0; r < 7; r++)
                        {
                            tCur += dtRock;
                            AddFreeImpact(plan, tCur, moving, target, 0.42f * moving.MassKg * intactScale, vRock, curPos, vH * 0.3f, 0.25f);
                            dtRock *= 0.76f;
                            vRock *= 0.74f;
                            if (dtRock < 0.005f || vRock < 0.045f) break;
                        }
                    }
                    if (fi.TransitionToRolling && intactScale > 0.2f && vH > 0.06f)
                        AddRollingMotion(plan, moving, target, tCur + 0.012f, vH, horizDir, curPos, g, 0f, 3.5f, 0f);
                }
            }
        }

        private static void CompileRolling(InverseSceneSpec spec, CompiledInversePlan plan)
        {
            foreach (var rl in spec.Rolling)
            {
                if (rl.InitialSpeedMs <= 1e-4f && rl.SpinTiltRad <= 1e-4f) continue;
                var moving = plan.PartsById[rl.MovingPartId];
                var surface = !string.IsNullOrEmpty(rl.SurfacePartId) ? plan.PartsById[rl.SurfacePartId]
                    : DerivedPartPhysics.DeriveFloor(spec.Room, spec.Microphone, moving.Spec.PositionM);
                Vec3 dir = new Vec3(rl.TravelDirection.X, 0f, rl.TravelDirection.Z);
                dir = dir.Length > 1e-4f ? dir.Normalized : new Vec3(1f, 0f, 0f);
                float topY = !string.IsNullOrEmpty(rl.SurfacePartId) ? surface.Spec.PositionM.Y + surface.Spec.DimensionsM.Y * 0.5f : 0f;
                Vec3 startPos = new Vec3(moving.Spec.PositionM.X, topY, moving.Spec.PositionM.Z);
                AddRollingMotion(plan, moving, surface, rl.StartTimeSec, rl.InitialSpeedMs, dir, startPos,
                    rl.GravityMps2, rl.SurfaceSlopeDeg, rl.MaxDurationSec, rl.SpinTiltRad);
            }
        }

        private static void AddRollingMotion(CompiledInversePlan plan, DerivedPartPhysics moving, DerivedPartPhysics surface,
            float startTimeSec, float initialSpeedMs, Vec3 dir, Vec3 startPos, float gravityMps2, float slopeDeg,
            float maxDurationSec, float spinTiltRad)
        {
            float minDim = MinDimension(moving), maxDim = MaxDimension(moving);
            bool isFlatThin = !moving.IsHollow && minDim / Math.Max(0.001f, maxDim) < 0.28f;
            bool isRollable = moving.Spec.Shape == ShapeKind.Sphere || moving.Spec.Shape == ShapeKind.Cylinder;
            float rollEndTime = startTimeSec;
            Vec3 rollEndPos = startPos;
            if (initialSpeedMs > 1e-4f)
            {
                float avgRough = 0.5f * (moving.EquivalentBody.Roughness + surface.EquivalentBody.Roughness);
                float avgHard = 0.5f * (moving.EquivalentBody.Hardness + surface.EquivalentBody.Hardness);
                float uneven = MathEx.Clamp01(surface.EquivalentBody.Unevenness + moving.EquivalentBody.Unevenness * 0.65f);
                float muRoll = isRollable ? MathEx.Lerp(0.028f, 0.115f, MathEx.Clamp01(avgRough * 0.7f + uneven * 0.35f))
                    * MathEx.Lerp(1.22f, 0.78f, avgHard) * (moving.Spec.Shape == ShapeKind.Cylinder ? 1.25f : 1f)
                    : MathEx.Lerp(0.28f, 0.54f, avgRough);
                float slopeRad = slopeDeg * (float)(Math.PI / 180.0);
                float decel = gravityMps2 * (muRoll * (float)Math.Cos(slopeRad) - (float)Math.Sin(slopeRad));
                float dur = MathEx.Clamp(decel > 0.05f ? Math.Min(maxDurationSec, initialSpeedMs / decel) : maxDurationSec, 0.05f, maxDurationSec);
                float endSpeed = MathEx.Clamp(initialSpeedMs - decel * dur, 0f, 12f);
                float dist = 0.5f * (initialSpeedMs + endSpeed) * dur;
                rollEndTime = startTimeSec + dur;
                rollEndPos = startPos + dir * dist;
                plan.Rolls.Add(new InverseRollingEvent
                {
                    StartTimeSec = startTimeSec, DurationSec = dur, MovingPart = moving, SurfacePart = surface,
                    InitialSpeedMs = initialSpeedMs, EndSpeedMs = endSpeed, BodyRadiusM = 0.5f * maxDim,
                    NormalForceN = moving.MassKg * Math.Max(0f, gravityMps2 * (float)Math.Cos(slopeRad)),
                    SpinTiltRad = spinTiltRad, IsRollableShape = isRollable,
                    StartPositionM = startPos, EndPositionM = rollEndPos
                });
            }
            if (spinTiltRad > 0.04f && gravityMps2 > 0.1f && isFlatThin)
            {
                float tPrec = initialSpeedMs > 1e-4f ? Math.Max(startTimeSec, rollEndTime - 0.55f) : startTimeSec;
                float radius = Math.Max(0.005f, 0.5f * maxDim);
                float dtPrec = MathEx.Clamp(0.044f * (float)Math.Sqrt(radius / 0.014f * Math.Max(0.2f, Math.Sin(spinTiltRad))), 0.020f, 0.058f);
                float vPrec = MathEx.Clamp(0.45f + 0.50f * spinTiltRad, 0.30f, 0.95f);
                for (int k = 0; k < 26; k++)
                {
                    tPrec += dtPrec;
                    float u = k / 25f;
                    Vec3 pos = Vec3.Lerp(startPos, rollEndPos, MathEx.Clamp01(0.65f + 0.35f * u));
                    AddFreeImpact(plan, tPrec, moving, surface, 0.38f * moving.MassKg, vPrec, pos, 0f, 0.06f);
                    dtPrec *= 0.85f;
                    vPrec *= 0.90f;
                    if (dtPrec < 0.0040f || vPrec < 0.07f) break;
                }
                AddFreeImpact(plan, tPrec + 0.012f, moving, surface, 0.55f * moving.MassKg, 0.18f, rollEndPos, 0f, 0.06f);
            }
        }

        private static void CompileRotaryRatchets(InverseSceneSpec spec, CompiledInversePlan plan, DeterministicRng rng)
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
                float detentE = 0.5f * kPawl * rr.DetentDepthM * rr.DetentDepthM + (rr.DriveTorqueNm / rPitch) * rr.DetentDepthM;
                float basePawlSpeed = MathEx.Clamp((float)Math.Sqrt(2.0 * 0.65 * Math.Max(1e-7f, detentE) / mPawl), 0.40f, 5.2f);
                float rateStart = MathEx.Clamp(rr.InitialAngularSpeedRadSec / dTheta, 0.5f, 160f);
                float rateEnd = MathEx.Clamp(rr.EndAngularSpeedRadSec / dTheta, 0.5f, 160f);
                float torqueLoad = MathEx.Clamp01(0.18f + 0.55f * (float)Math.Log10(1.0 + rr.DriveTorqueNm * 18.0));
                bool metallicPawl = stator.MaterialDef.Category == MaterialCategory.Metal || rotor.MaterialDef.Category == MaterialCategory.Metal;
                float springMix = metallicPawl ? MathEx.Clamp(0.06f + 0.14f * torqueLoad * (1f - MathEx.Clamp01(stator.MaterialDef.BaseDamping / 45f)), 0f, 0.22f) : 0f;
                float coilMm = MathEx.Clamp(Math.Max(rotor.EquivalentBody.Size, stator.EquivalentBody.Size) * 450f, 8f, 140f);
                var ev = new InverseRotaryRatchetEvent
                {
                    StartTimeSec = rr.StartTimeSec, DurationSec = dur, RotorPart = rotor, StatorPart = stator, HostEnclosure = host,
                    RateStartHz = rateStart, RateEndHz = rateEnd, PawlImpactSpeedMs = basePawlSpeed, TorqueLoadRatio = torqueLoad,
                    SpringMix = springMix, CoilSizeMm = coilMm, Tension = MathEx.Clamp01(0.35f + 0.55f * torqueLoad),
                    Regularity = rr.Regularity, SealedRatio = QuerySealedRatio(plan, host, rr.StartTimeSec + dur * 0.5f), ContactPositionM = stator.Spec.PositionM
                };
                float jitter = MathEx.Lerp(0.28f, 0.025f, rr.Regularity);
                float theta = 0f, tLocal = 0.004f;
                for (int i = 0; i < 240 && theta + dTheta * 0.35f <= rr.TotalRotationRad && tLocal < dur + 0.02f; i++)
                {
                    float u = MathEx.Clamp01(tLocal / Math.Max(0.01f, dur));
                    float instOmega = Math.Max(0.15f, MathEx.Lerp(rr.InitialAngularSpeedRadSec, rr.EndAngularSpeedRadSec, u));
                    float vRim = rPitch * instOmega;
                    float clickSpeed = MathEx.Clamp(basePawlSpeed * (0.78f + 0.22f * MathEx.Clamp(vRim / 0.4f, 0f, 2f)) * rng.Range(0.86f, 1.14f), 0.35f, 16f);
                    ev.DetentTimesSec.Add(rr.StartTimeSec + tLocal);
                    ev.DetentSpeedsMs.Add(clickSpeed);
                    float dt = (dTheta / instOmega) * rng.Range(1f - jitter, 1f + jitter);
                    tLocal += Math.Max(0.007f, dt);
                    theta += dTheta;
                }
                plan.RotaryRatchets.Add(ev);
                if (rr.ShaftFrictionPreloadN > 0.05f && dur >= 0.025f)
                {
                    plan.Slides.Add(new InverseContinuousSlideEvent
                    {
                        StartTimeSec = rr.StartTimeSec, DurationSec = dur, MovingPart = rotor, GuidePart = stator,
                        InitialSpeedMs = Math.Max(0.02f, rPitch * rr.InitialAngularSpeedRadSec),
                        PeakSpeedMs = Math.Max(0.03f, rPitch * Math.Max(rr.InitialAngularSpeedRadSec, rr.EndAngularSpeedRadSec)),
                        TerminalSpeedMs = Math.Max(0.02f, rPitch * rr.EndAngularSpeedRadSec),
                        NormalForceN = rr.ShaftFrictionPreloadN * 0.40f, RailClearanceM = 0f,
                        StartPositionM = rotor.Spec.PositionM, EndPositionM = stator.Spec.PositionM
                    });
                }
            }
        }

        private static void CompileThreadedRotations(InverseSceneSpec spec, CompiledInversePlan plan, DeterministicRng rng)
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
                        InitialSpeedMs = vPeak * 0.32f, PeakSpeedMs = vPeak, TerminalSpeedMs = vPeak * 0.24f,
                        NormalForceN = loadN, RailClearanceM = tr.ThreadClearanceM,
                        StartPositionM = rot.Spec.PositionM, EndPositionM = mat.Spec.PositionM
                    });
                    tCur += strokeDur;
                    if (s < strokes - 1) tCur += MathEx.Clamp(0.145f + 0.045f * rng.NextFloat(), 0.11f, 0.22f);
                }
                if (tr.SeatAtEnd && tr.AxialPreloadEndN >= tr.AxialPreloadStartN)
                {
                    float tSeat = tCur;
                    plan.Slides.Add(new InverseContinuousSlideEvent
                    {
                        StartTimeSec = Math.Max(tr.StartTimeSec, tSeat - 0.065f), DurationSec = 0.065f, MovingPart = rot, GuidePart = mat,
                        InitialSpeedMs = Math.Max(0.03f, vPeakLast * 0.65f), PeakSpeedMs = Math.Max(0.04f, vPeakLast * 0.50f),
                        TerminalSpeedMs = 0.01f, NormalForceN = Math.Max(2.5f, tr.AxialPreloadEndN * 1.55f), RailClearanceM = 0f,
                        StartPositionM = rot.Spec.PositionM, EndPositionM = mat.Spec.PositionM
                    });
                }
            }
        }

        private static void CompileElasticReleases(InverseSceneSpec spec, CompiledInversePlan plan)
        {
            foreach (var er in spec.ElasticReleases)
            {
                if (er.DeflectionM <= 1e-6f && er.PreloadForceN <= 1e-4f) continue;
                var elastic = plan.PartsById[er.ElasticPartId];
                var stop = plan.PartsById[er.StopPartId];
                var host = ResolveHost(plan, er.HostEnclosurePartId, stop, elastic);
                float k = er.StiffnessNPerM > 0f ? er.StiffnessNPerM : DeriveCantileverStiffness(elastic);
                float mEff = Math.Max(1e-5f, 0.33f * elastic.MassKg);
                float energy = 0.5f * k * er.DeflectionM * er.DeflectionM + er.PreloadForceN * er.DeflectionM;
                float vRel = MathEx.Clamp((float)Math.Sqrt(2.0 * 0.72 * Math.Max(1e-7f, energy) / mEff), 0.45f, 20f);
                float tRel = er.StartTimeSec + er.LoadDurationSec;
                float sealedAtRel = QuerySealedRatio(plan, host, tRel);
                if (er.LoadDurationSec > 0.005f)
                {
                    plan.Slides.Add(new InverseContinuousSlideEvent
                    {
                        StartTimeSec = er.StartTimeSec, DurationSec = er.LoadDurationSec, MovingPart = elastic, GuidePart = stop,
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
                        EnergyJ = energy, PositionM = stop.Spec.PositionM
                    });
                }
            }
        }

        private static void CompileSheetDeformations(InverseSceneSpec spec, CompiledInversePlan plan, DeterministicRng rng)
        {
            foreach (var s in spec.SheetDeformations)
            {
                if (s.BendAngleRad <= 1e-4f && s.BendingAngularSpeedRadSec <= 1e-4f
                    && s.CurvatureChangePerM <= 1e-4f && s.SlidingSpeedMs <= 1e-4f
                    && s.TearingSpeedMs <= 1e-4f) continue;
                var sheet = plan.PartsById[s.SheetPartId];
                var contact = !string.IsNullOrEmpty(s.ContactPartId) ? plan.PartsById[s.ContactPartId] : null;
                float[] dimensions = { sheet.Spec.DimensionsM.X, sheet.Spec.DimensionsM.Y, sheet.Spec.DimensionsM.Z };
                Array.Sort(dimensions);
                float thickM = s.ThicknessM > 0f ? s.ThicknessM
                    : (sheet.EffectiveWallM > 0f ? sheet.EffectiveWallM : dimensions[0]);
                float lenM = Math.Max(0.01f, dimensions[2]), widthM = Math.Max(0.005f, dimensions[1]);
                float areaM2 = lenM * widthM;
                float eGpa = s.BendingModulusGpa > 0f ? s.BendingModulusGpa : sheet.MaterialDef.YoungsModulusGpa;
                float ePa = eGpa * 1e9f, rho = sheet.MaterialDef.DensityKgM3;
                float arealMass = rho * thickM;
                float sheetRealMassKg = arealMass * areaM2;
                float stiff01 = MathEx.Clamp01(((float)Math.Log10(Math.Max(0.005, eGpa)) + 2.2f) / 3.8f);
                float flexHz = WarpDistilledPhysics.ComputeSheetFlexuralFreqHz(lenM, thickM, ePa, rho, s.InPlaneTensionNPerM);
                float omegaEff = Math.Max(0.5f, s.BendingAngularSpeedRadSec > 1e-4f
                    ? s.BendingAngularSpeedRadSec : s.BendAngleRad / Math.Max(0.05f, s.DurationSec));
                float snapTau = WarpDistilledPhysics.ComputeSheetSnapPulseWidthSec(lenM, thickM, ePa, rho, omegaEff);
                float bendDrive = MathEx.Clamp01(s.BendAngleRad / 2.2f + s.BendingAngularSpeedRadSec / 8.0f);
                float porosity = sheet.MaterialDef.Porosity, visco = sheet.MaterialDef.ViscoelasticLoss;
                float rough = sheet.EquivalentBody.Roughness;
                var paperParams = new PaperSheetParams
                {
                    ThicknessMm = MathEx.Clamp(thickM * 1000f, 0.03f, 2.0f), Stiffness = stiff01,
                    EventCount = MathEx.Clamp(s.CycleCount, 1, 16),
                    GestureSpeed = MathEx.Clamp(0.68f / Math.Max(0.12f, s.DurationSec / Math.Max(1, s.CycleCount)), 0.2f, 3.0f),
                    FrictionMix = bendDrive > 0.01f ? MathEx.Clamp01((0.45f + 0.55f * rough)
                        * (1f - 0.30f * visco) * (0.45f + 0.55f * bendDrive)) : 0f,
                    SnapMix = bendDrive > 0.01f ? MathEx.Clamp01((0.15f + 0.85f * stiff01)
                        * (1f - 0.78f * porosity) * (0.35f + 0.65f * bendDrive)) : 0f,
                    FlutterMix = bendDrive > 0.01f ? MathEx.Clamp01((0.35f + 0.65f * MathEx.Clamp01(areaM2 / 0.045f))
                        * (0.45f + 0.55f * bendDrive)) : 0f
                };
                Vec3 dir = s.TravelDirection.Length > 1e-4f ? s.TravelDirection.Normalized : new Vec3(1f, 0f, 0f);
                var ev = new InverseSheetDeformationEvent
                {
                    StartTimeSec = s.StartTimeSec, DurationSec = s.DurationSec, SheetPart = sheet, ContactPart = contact,
                    StartPositionM = sheet.Spec.PositionM,
                    EndPositionM = sheet.Spec.PositionM + dir * MathEx.Clamp(s.SlidingSpeedMs * s.DurationSec
                        + s.TearingSpeedMs * s.DurationSec * 0.5f, 0f, 0.8f),
                    ThicknessM = thickM, BendingModulusGpa = eGpa, InPlaneTensionNPerM = s.InPlaneTensionNPerM,
                    AreaM2 = areaM2, LengthM = lenM, FlexFreqHz = flexHz, SnapPulseWidthSec = snapTau,
                    Porosity = porosity, ViscoelasticLoss = visco, Stiffness01 = stiff01, Roughness = rough,
                    BendAngleRad = s.BendAngleRad, BendingAngularSpeedRadSec = s.BendingAngularSpeedRadSec,
                    CurvatureChangePerM = s.CurvatureChangePerM, SlidingSpeedMs = s.SlidingSpeedMs,
                    NormalContactForceN = s.NormalContactForceN, TearingSpeedMs = s.TearingSpeedMs,
                    CycleCount = s.CycleCount, DerivedPaperParams = paperParams
                };
                float kappaCrit = 2.5f / Math.Max(0.04f, lenM);
                int snaps = s.BucklingSnapCount > 0 ? MathEx.Clamp(s.BucklingSnapCount, 1, 32)
                    : (s.CurvatureChangePerM > kappaCrit
                        ? MathEx.Clamp((int)Math.Round(s.CurvatureChangePerM / kappaCrit * 1.4f), 2, 24) : 0);
                float rigidity = ePa * thickM * thickM * thickM / (12f * 0.91f);
                // Buckling releases bending energy in a local patch, with curvature set by its radius.
                float bucklingRadiusM = (float)Math.Sqrt(Math.Max(1e-6f, thickM * lenM));
                float kappa = Math.Max(1f / bucklingRadiusM, Math.Max(kappaCrit, s.CurvatureChangePerM));
                float patchAreaM2 = Math.Min(areaM2, (float)Math.PI * bucklingRadiusM * bucklingRadiusM);
                float baseE = 0.5f * rigidity * kappa * kappa * patchAreaM2 * (1f - 0.85f * porosity);
                if (snaps > 0 && baseE > 1e-8f)
                {
                    // Disjoint time strata keep the irregular pulses ordered and their energies paired.
                    for (int i = 0; i < snaps; i++)
                    {
                        ev.BucklingSnapTimesSec.Add(s.StartTimeSec + s.DurationSec * (i + rng.Range(0.15f, 0.85f)) / snaps);
                        ev.BucklingSnapEnergiesJ.Add(baseE * rng.Range(0.65f, 1.35f));
                    }
                }
                if (s.TearingSpeedMs > 1e-4f)
                {
                    float tearStrength = s.TearStrengthMpa > 0f ? s.TearStrengthMpa
                        : Math.Max(0.5f, eGpa * 12f * (1f - 0.45f * porosity));
                    float stress = s.TensileStressMpa > 0f ? s.TensileStressMpa
                        : tearStrength * (1.18f + 0.42f * s.TearingSpeedMs);
                    if (stress >= tearStrength)
                        ev.TearSeverity = MathEx.Clamp01(0.45f + 0.55f * (stress / tearStrength - 1f));
                }
                plan.SheetDeformations.Add(ev);
                if (contact != null && arealMass > 0.35f && bendDrive > 0.20f
                    && s.SlidingSpeedMs <= 1e-4f && s.TearingSpeedMs <= 1e-4f)
                {
                    float cycleDur = s.DurationSec / paperParams.EventCount;
                    for (int i = 0; i < paperParams.EventCount; i++)
                        AddImpact(plan, s.StartTimeSec + i * cycleDur + cycleDur * 0.81f, sheet, contact,
                            Math.Min(0.015f, 0.25f * sheetRealMassKg),
                            MathEx.Clamp(omegaEff * lenM * 0.14f, 0.06f, 0.32f), support: 0.08f);
                }
            }
        }

        private static void CompileFluidInteractions(InverseSceneSpec spec, CompiledInversePlan plan, DeterministicRng rng)
        {
            foreach (var s in spec.FluidInteractions)
            {
                if (s.VolumeFlowRateM3PerSec <= 1e-8f && s.DropHeightM <= 1e-5f && s.ImpactSpeedMs <= 1e-4f) continue;
                var fluid = !string.IsNullOrEmpty(s.FluidPartId) ? plan.PartsById[s.FluidPartId] : null;
                var container = !string.IsNullOrEmpty(s.ContainerPartId) ? plan.PartsById[s.ContainerPartId] : null;
                var impactor = !string.IsNullOrEmpty(s.ImpactorPartId) ? plan.PartsById[s.ImpactorPartId] : null;
                Vec3 entryPos = s.EntryPositionM.Length > 1e-5f ? s.EntryPositionM
                    : (container != null ? container.Spec.PositionM : (fluid != null ? fluid.Spec.PositionM
                        : (impactor != null ? impactor.Spec.PositionM : spec.Parts[0].PositionM)));
                float wallM = 0f, inR = 0f, inH = 0f, openR = 0f;
                if (container != null)
                {
                    wallM = container.IsHollow ? container.EffectiveWallM : Math.Max(0.002f, MinDimension(container) * 0.06f);
                    float inX = Math.Max(0.015f, container.Spec.DimensionsM.X - 2f * wallM);
                    float inZ = Math.Max(0.015f, container.Spec.DimensionsM.Z - 2f * wallM);
                    inR = 0.5f * (float)Math.Sqrt(inX * inZ);
                    inH = Math.Max(0.025f, container.Spec.DimensionsM.Y - container.EffectiveBottomWallM);
                    openR = container.OpenApertureAreaM2 > 1e-6f
                        ? Math.Min(inR, (float)Math.Sqrt(container.OpenApertureAreaM2 / Math.PI)) : inR * 0.88f;
                }
                float wallCoupling = container == null ? 0f : (container.IsHollow
                    ? MathEx.Clamp(0.18f + 0.35f * (1f - MathEx.Clamp01(container.MaterialDef.BaseDamping / 50f)), 0.08f, 0.50f) : 0.06f);
                if (s.VolumeFlowRateM3PerSec > 1e-8f)
                {
                    float dur = s.DurationSec > 0.02f ? s.DurationSec : 2.6f;
                    float jetArea = (float)Math.PI * s.JetDiameterM * s.JetDiameterM * 0.25f;
                    float v0 = s.VolumeFlowRateM3PerSec / Math.Max(1e-7f, jetArea);
                    float vJet = Math.Min(12f, (float)Math.Sqrt(v0 * v0 + 2f * s.GravityMps2 * s.JetDropHeightM));
                    float initFill = MathEx.Clamp(s.InitialFillRatio, 0.01f, 0.92f), finalFill = initFill;
                    float startCavHz = 0f, endCavHz = 0f, wallStart = 1f, wallEnd = 1f;
                    if (container != null)
                    {
                        float volume = (float)Math.PI * inR * inR * inH;
                        finalFill = MathEx.Clamp(initFill + s.VolumeFlowRateM3PerSec * dur / Math.Max(1e-5f, volume), initFill, 0.94f);
                        startCavHz = WarpDistilledPhysics.ComputeVariableCavityFreqHz(inH * (1f - initFill), inR, openR, wallM);
                        endCavHz = WarpDistilledPhysics.ComputeVariableCavityFreqHz(inH * (1f - finalFill), inR, openR, wallM);
                        wallStart = WarpDistilledPhysics.ComputeFluidLoadedWallFreqRatio(initFill, inR, wallM, container.MaterialDef.DensityKgM3);
                        wallEnd = WarpDistilledPhysics.ComputeFluidLoadedWallFreqRatio(finalFill, inR, wallM, container.MaterialDef.DensityKgM3);
                    }
                    float meanDepth = s.FluidDepthM > 0f ? s.FluidDepthM : (container != null
                        ? MathEx.Clamp(inH * 0.5f * (initFill + finalFill), 0.008f, 1.5f)
                        : (fluid != null ? MathEx.Clamp(fluid.Spec.DimensionsM.Y, 0.008f, 3.0f) : 0.08f));
                    float flowSpeed = container != null ? MathEx.Clamp(0.32f + 0.32f * vJet, 0.25f, 2.2f)
                        : MathEx.Clamp(Math.Max(vJet * 0.65f, s.VolumeFlowRateM3PerSec
                            / Math.Max(0.002f, meanDepth * (fluid != null ? fluid.Spec.DimensionsM.X : 0.35f))), 0.12f, 7.5f);
                    float aeration = s.AerationRatio >= 0f ? s.AerationRatio
                        : (container != null ? MathEx.Clamp01(0.45f + 0.35f * MathEx.Clamp01(vJet / 4.0f))
                            : MathEx.Clamp01(0.24f + 0.48f * MathEx.Clamp01((vJet - 0.5f) / 3.5f)));
                    plan.FluidPours.Add(new InverseFluidPourEvent
                    {
                        StartTimeSec = s.StartTimeSec, DurationSec = dur, FluidPart = fluid, ContainerPart = container,
                        EntryPositionM = entryPos, VolumeFlowRateM3PerSec = s.VolumeFlowRateM3PerSec,
                        JetSpeedMs = vJet, JetDiameterM = s.JetDiameterM, JetDropHeightM = s.JetDropHeightM,
                        InitialFillRatio = initFill, FinalFillRatio = finalFill, ContainerInnerRadiusM = inR,
                        ContainerInnerHeightM = inH, ContainerOpenRadiusM = openR, ContainerWallThicknessM = wallM,
                        StartCavityFreqHz = startCavHz, EndCavityFreqHz = endCavHz,
                        WallFreqRatioStart = wallStart, WallFreqRatioEnd = wallEnd, WallCouplingGain = wallCoupling,
                        DerivedFlowParams = new FlowingWaterParams
                        {
                            FlowSpeedMs = flowSpeed, WaterDepthM = meanDepth,
                            SlopeDeg = container != null ? MathEx.Clamp(3f + s.JetDropHeightM * 14f, 3f, 16f)
                                : MathEx.Clamp(s.ChannelSlopeDeg, 0f, 45f),
                            BedRoughnessM = s.BedRoughnessM, Aeration = aeration
                        }
                    });
                }
                if (impactor != null && (s.DropHeightM > 1e-5f || s.ImpactSpeedMs > 1e-4f))
                {
                    bool falling = s.DropHeightM > 1e-5f && s.GravityMps2 > 0.01f;
                    float vImp = falling ? (float)Math.Sqrt(s.ImpactSpeedMs * s.ImpactSpeedMs
                        + 2f * s.GravityMps2 * s.DropHeightM) : s.ImpactSpeedMs;
                    float tFall = falling ? Math.Max(0f, (vImp - s.ImpactSpeedMs) / s.GravityMps2) : 0f;
                    // A height alone cannot produce an impact in zero gravity.
                    if (vImp <= 1e-4f) continue;
                    float depthM = s.FluidDepthM > 0f ? s.FluidDepthM : (container != null
                        ? MathEx.Clamp(inH * Math.Max(0.08f, s.InitialFillRatio), 0.015f, 2.5f)
                        : (fluid != null ? MathEx.Clamp(fluid.Spec.DimensionsM.Y, 0.005f, 3.0f) : 0.28f));
                    float splash = s.SurfaceBreakupRatio >= 0f ? s.SurfaceBreakupRatio : MathEx.Clamp01(0.28f
                        + 0.55f * MathEx.Clamp01(vImp / 5.5f) * MathEx.Clamp01(impactor.EquivalentBody.Size / 0.06f));
                    var waterBody = new BodyParams
                    {
                        Material = MaterialId.Water, Shape = ShapeKind.WaterPool, IsStatic = true,
                        Position = entryPos, WaterDepth = depthM,
                        Size = container != null ? 2f * inR : (fluid != null ? fluid.EquivalentBody.Size : 1f),
                        SizeX = container != null ? 2f * inR : (fluid != null ? fluid.Spec.DimensionsM.X : 1f),
                        SizeY = depthM,
                        SizeZ = container != null ? 2f * inR : (fluid != null ? fluid.Spec.DimensionsM.Z : 1f),
                        Resonance = fluid != null ? fluid.EquivalentBody.Resonance : MaterialLibrary.Get(MaterialId.Water).DefaultResonance
                    };
                    float tailSec = FluidAcousticsSimulator.EstimateUnifiedSloshTailSec(impactor.EquivalentBody, waterBody, vImp, splash, depthM);
                    float fill = MathEx.Clamp(s.InitialFillRatio, 0.01f, 0.92f);
                    float cavHz = 0f, cavLen = 0f, wallRatio = 1f;
                    if (container != null)
                    {
                        cavHz = WarpDistilledPhysics.ComputeVariableCavityFreqHz(inH * (1f - fill), inR, openR, wallM);
                        cavLen = 343f / (4f * cavHz);
                        wallRatio = WarpDistilledPhysics.ComputeFluidLoadedWallFreqRatio(fill, inR, wallM, container.MaterialDef.DensityKgM3);
                    }
                    plan.FluidImpacts.Add(new InverseFluidImpactEvent
                    {
                        TimeSec = s.StartTimeSec + tFall, ImpactorPart = impactor, FluidPart = fluid, ContainerPart = container,
                        EntryPositionM = entryPos, ImpactSpeedMs = vImp, WaterDepthM = depthM, SplashAmount = splash,
                        EstimatedTailSec = tailSec, FillRatio = fill, CavityFreqHz = cavHz, CavityLengthM = cavLen,
                        WallFreqRatio = wallRatio,
                        WallCouplingGain = container == null ? 0f : (container.IsHollow
                            ? MathEx.Clamp(0.28f + 0.45f * (1f - MathEx.Clamp01(container.MaterialDef.BaseDamping / 50f)), 0.14f, 0.68f) : 0.08f)
                    });
                }
            }
        }

        private static void CompileAirflows(InverseSceneSpec spec, CompiledInversePlan plan)
        {
            foreach (var s in spec.Airflows)
            {
                if (s.FlowSpeedStartMs <= 1e-4f && s.FlowSpeedEndMs <= 1e-4f) continue;
                var obstacle = !string.IsNullOrEmpty(s.ObstaclePartId) ? plan.PartsById[s.ObstaclePartId] : null;
                var cavity = !string.IsNullOrEmpty(s.CavityPartId) ? plan.PartsById[s.CavityPartId] : null;
                float apertureM = s.ApertureDiameterM > 0f ? s.ApertureDiameterM
                    : (obstacle != null ? Math.Max(0.003f, MinDimension(obstacle))
                        : (cavity != null && cavity.OpenApertureAreaM2 > 1e-6f
                            ? 2f * (float)Math.Sqrt(cavity.OpenApertureAreaM2 / Math.PI) : 0.045f));
                Vec3 startPos = s.StartPositionM.Length > 1e-5f ? s.StartPositionM
                    : (obstacle != null ? obstacle.Spec.PositionM : (cavity != null ? cavity.Spec.PositionM : spec.Parts[0].PositionM));
                Vec3 endPos = s.EndPositionM.Length > 1e-5f ? s.EndPositionM : startPos;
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
                    lockIn = WarpDistilledPhysics.ComputeAirflowCavityLockInGain(fSt, cavHz);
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
                    CavityFreqHz = cavHz, CavityLengthM = cavLen, CavityLockInGain = lockIn, CavityWetMix = wetMix,
                    DerivedAirWindParams = new AirWindParams
                    {
                        WindSpeedStartMs = Math.Max(0.5f, s.FlowSpeedStartMs), WindSpeedEndMs = Math.Max(0.5f, s.FlowSpeedEndMs),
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

        private static void CompileCombustion(InverseSceneSpec spec, CompiledInversePlan plan)
        {
            foreach (var s in spec.Combustion)
            {
                if (s.HeatReleaseRateW <= 1e-4f && s.ReleaseEnergyJ <= 1e-4f && s.OverpressurePa <= 1e-4f) continue;
                var source = !string.IsNullOrEmpty(s.SourcePartId) ? plan.PartsById[s.SourcePartId] : null;
                var enclosure = !string.IsNullOrEmpty(s.EnclosurePartId) ? plan.PartsById[s.EnclosurePartId] : null;
                Vec3 pos = s.PositionM.Length > 1e-5f ? s.PositionM : (source != null ? source.Spec.PositionM
                    : (enclosure != null ? enclosure.Spec.PositionM : spec.Parts[0].PositionM));
                var radiusPart = source ?? enclosure;
                float r0 = radiusPart != null ? (radiusPart.IsHollow
                    ? (float)Math.Pow(3.0 * radiusPart.CavityVolumeM3 / (4.0 * Math.PI), 1.0 / 3.0)
                    : Math.Max(0.015f, 0.5f * radiusPart.EquivalentBody.Size)) : 0.08f;
                bool isBurst = s.OverpressurePa > 1e-4f && s.HeatReleaseRateW <= 1e-4f
                    && s.PulseRateStartHz <= 0.01f && s.PulseRateEndHz <= 0.01f;
                bool isSingleShot = isBurst || (s.DurationSec <= 0.01f && s.PulseRateStartHz <= 0.01f
                    && s.PulseRateEndHz <= 0.01f && s.ReleaseEnergyJ > 1e-4f);
                float energyJ, vExp, expMs;
                if (isBurst)
                {
                    float volume = (float)(4.0 / 3.0 * Math.PI) * r0 * r0 * r0;
                    float eBurst = (s.OverpressurePa * volume / 0.4f)
                        * (1f - (float)Math.Pow(101325.0 / (101325.0 + s.OverpressurePa), 0.4 / 1.4));
                    energyJ = s.ReleaseEnergyJ > 1e-4f ? s.ReleaseEnergyJ : MathEx.Clamp(eBurst, 0.5f, 1e6f);
                    vExp = s.ExpansionSpeedMs > 1e-4f ? s.ExpansionSpeedMs
                        : MathEx.Clamp((float)Math.Sqrt(2.0 * s.OverpressurePa / 1.225), 25f, 450f);
                    float tPlus = WarpDistilledPhysics.ComputeCombustionPositivePhaseSec(r0, energyJ, vExp);
                    expMs = MathEx.Clamp(tPlus * 1000f / 0.16f, 1.5f, 45f);
                }
                else
                {
                    energyJ = s.ReleaseEnergyJ > 1e-4f ? s.ReleaseEnergyJ
                        : MathEx.Clamp(s.HeatReleaseRateW * (isSingleShot ? 0.12f : 0.008f), 1.0f, 1e6f);
                    vExp = s.ExpansionSpeedMs > 1e-4f ? s.ExpansionSpeedMs
                        : MathEx.Clamp(12f + 22f * s.TurbulenceIntensity, 6f, 220f);
                    if (isSingleShot)
                    {
                        float tPlus = WarpDistilledPhysics.ComputeCombustionPositivePhaseSec(r0, energyJ, vExp);
                        expMs = MathEx.Clamp(tPlus * 1000f / 0.85f, 4f, 180f);
                    }
                    else
                    {
                        // Irregular continuous flames rupture local fuel pockets rather than the whole flame.
                        float rEff = MathEx.Lerp(Math.Min(0.005f, r0 * 0.08f), r0, s.Regularity);
                        float pulseEnergyJ = MathEx.Lerp(MathEx.Clamp(s.HeatReleaseRateW * 0.0032f, 1.5f, 38f), energyJ, s.Regularity);
                        float tPlus = WarpDistilledPhysics.ComputeCombustionPositivePhaseSec(rEff, pulseEnergyJ, vExp);
                        expMs = MathEx.Clamp(tPlus * 1000f / 0.85f, 2.2f, MathEx.Lerp(11.0f, 120.0f, s.Regularity));
                    }
                }
                bool isIrregularContinuous = !isSingleShot && s.Regularity < 0.45f;
                float rStart = s.PulseRateStartHz, rEnd = s.PulseRateEndHz;
                if (!isSingleShot)
                {
                    float autoRate = isIrregularContinuous
                        ? MathEx.Clamp(8.0f + 12.0f * (float)Math.Pow(Math.Max(100f, s.HeatReleaseRateW) / 5000.0, 0.35), 5f, 32f)
                        : 4.0f + 7.5f * (float)Math.Pow(Math.Max(100f, s.HeatReleaseRateW) / 5000.0, 0.35);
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

        private static float PairRestitution(DerivedPartPhysics a, DerivedPartPhysics b) =>
            MathEx.Clamp((float)Math.Sqrt(Math.Max(0.02f, a.MaterialDef.Restitution * b.MaterialDef.Restitution)), 0.12f, 0.76f);

        private static InverseImpactContactEvent MakeImpact(float time, DerivedPartPhysics a,
            DerivedPartPhysics b, float mEff, float vNormal)
        {
            float mReceiver = b.MassKg;
            float mStar = (mEff * mReceiver) / Math.Max(1e-7f, mEff + mReceiver);
            float ePair = PairRestitution(a, b);
            return new InverseImpactContactEvent
            {
                TimeSec = time, Striker = a, Receiver = b, NormalSpeedMs = vNormal,
                EffectiveMassKg = mEff, ImpulseNs = (1f + ePair) * mStar * vNormal,
                ContactPositionM = b.Spec.PositionM
            };
        }
    }
}
