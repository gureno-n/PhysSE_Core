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

        private static void AddFractureDebris(InverseFractureEvent fracture, DerivedPartPhysics part,
            float gravity, DeterministicRng rng)
        {
            bool plain = part.Spec.Material == MaterialId.Glass;
            bool fine = part.Spec.Material == MaterialId.TemperedGlass;
            int minCount = fine ? 12 : 4, maxCount = fine ? 30 : (plain ? 12 : 18);
            int count = rng.RangeInt(minCount, maxCount + 1);
            int stopLimit = plain || fine ? 4 : 6;
            float g = Math.Max(0f, gravity);
            for (int i = 0; i < count; i++)
            {
                float size = MathEx.Clamp(part.EquivalentBody.Size * fracture.FragmentScale
                    * rng.Range(fine ? 0.015f : 0.07f, fine ? 0.06f : (plain ? 0.26f : 0.20f)), 0.001f, 0.12f);
                float angle = rng.Range(0f, 6.2831853f);
                var direction = new Vec3((float)Math.Cos(angle), 0f, (float)Math.Sin(angle));
                float speedH = rng.Range(0.12f, 0.75f) * (0.3f + fracture.Severity);
                float up = rng.Range(0.08f, 0.7f) * Math.Max(0.3f, fracture.NormalSpeedMs);
                float time = fracture.TimeSec + rng.Range(0f, 0.035f);
                var pos = fracture.ContactPositionM;
                int bounces = fine ? rng.RangeInt(2, 6) : (plain ? rng.RangeInt(1, 4) : rng.RangeInt(3, 7));
                if (g <= 0.01f) continue;
                for (int j = 0; j <= bounces; j++)
                {
                    float down = (float)Math.Sqrt(up * up + 2f * g * Math.Max(0f, pos.Y));
                    float dt = (up + down) / g;
                    var hit = pos + direction * (speedH * dt);
                    hit.Y = 0f;
                    fracture.DebrisDrops.Add(new DebrisDropEvent(time, time + dt, pos, hit, down, size,
                        false, j, fine ? 0 : (plain ? 2 : 1), rng.RangeInt(0, int.MaxValue)));
                    time += dt;
                    pos = hit;
                    up = down * rng.Range(plain ? 0.24f : 0.36f, plain ? 0.42f : 0.58f);
                    speedH *= 0.78f;
                }
                if (i >= stopLimit) continue;
                float duration = plain || fine ? rng.Range(0.05f, 0.18f) : rng.Range(0.15f, 0.65f);
                fracture.DebrisRolls.Add(new RollingEvent(time, duration, pos,
                    pos + direction * (speedH * duration * 0.5f), speedH, size * 0.5f, size,
                    true, !(plain || fine), rng.RangeInt(0, int.MaxValue)));
            }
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
                            int pieces = isPlainGlass ? MathEx.Clamp((int)Math.Round(MathEx.Lerp(4f, 12f, MathEx.Clamp01(fracInt * (0.65f + 0.35f * velScatter)))), 4, 14)
                                : isTempered ? MathEx.Clamp((int)Math.Round(MathEx.Lerp(14f, 32f, MathEx.Clamp01(fracInt * (0.72f + 0.35f * velScatter)))), 12, 34)
                                : MathEx.Clamp((int)Math.Round(MathEx.Lerp(4f, 18f, MathEx.Clamp01(fracInt * (0.45f + fracPart.MaterialDef.Brittleness * 0.65f)))), 3, 20);
                            float restBase = isPlainGlass ? 0.24f : (isTempered ? 0.36f : MathEx.Lerp(0.46f, 0.28f, fracPart.MaterialDef.Brittleness));
                            for (int i = 0; i < pieces; i++)
                            {
                                float size = MathEx.Clamp(fracPart.EquivalentBody.Size * fi.FractureFragmentScale
                                    * rng.Range(isTempered ? 0.015f : 0.07f, isTempered ? 0.06f : (isPlainGlass ? 0.26f : 0.20f)), 0.001f, 0.12f);
                                float angle = rng.Range(0f, 6.2831853f);
                                Vec3 direction = new Vec3((float)Math.Cos(angle), 0f, (float)Math.Sin(angle));
                                float speedH = rng.Range(0.12f, 0.75f) * velScatter * (0.3f + fracInt);
                                float up = rng.Range(0.08f, 0.7f) * velScatter;
                                float time = t0 + rng.Range(0f, 0.035f);
                                Vec3 pos = new Vec3(hitPos.X, hitPos.Y + rng.Range(0.015f, Math.Max(0.03f, 0.72f * fracPart.Spec.DimensionsM.Y)), hitPos.Z);
                                float floorY = hitPos.Y;
                                int bounces = isTempered ? rng.RangeInt(2, 6) : (isPlainGlass ? rng.RangeInt(1, 4) : rng.RangeInt(3, 7));
                                for (int j = 0; j <= bounces; j++)
                                {
                                    float down = (float)Math.Sqrt(up * up + 2f * g * Math.Max(0f, pos.Y - floorY));
                                    float dt = (up + down) / g;
                                    if (dt < 0.008f || time + dt > t0 + 4.5f) break;
                                    Vec3 hit = new Vec3(pos.X + direction.X * speedH * dt, floorY, pos.Z + direction.Z * speedH * dt);
                                    fracture.DebrisDrops.Add(new DebrisDropEvent(time, time + dt, pos, hit, down, size,
                                        false, j, isTempered ? 0 : (isPlainGlass ? 2 : 1), rng.RangeInt(0, int.MaxValue)));
                                    time += dt;
                                    pos = hit;
                                    up = down * restBase * rng.Range(0.85f, 1.12f);
                                    speedH *= 0.78f;
                                }
                                if (i >= (isPlainGlass ? 4 : 6) || time >= t0 + 4.5f || Math.Abs(pos.Y - floorY) > 1e-4f) continue;
                                float duration = Math.Min(t0 + 4.5f - time, isPlainGlass || isTempered ? rng.Range(0.05f, 0.18f) : rng.Range(0.15f, 0.65f));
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
                    if (tr.ThreadClearanceM > 1e-5f)
                    {
                        int ticks = MathEx.Clamp((int)Math.Round((strokeRad / (2.0 * Math.PI)) * 3.0), 2, 10);
                        for (int k = 0; k < ticks; k++)
                        {
                            float u = MathEx.Clamp((k + 0.5f) / ticks + (rng.NextFloat() - 0.5f) * 0.06f, 0.05f, 0.95f);
                            float tTick = tCur + strokeDur * u;
                            var imp = AddImpact(plan, tTick, rot, mat, 0.14f * rot.MassKg, MathEx.Clamp(0.14f + 420f * tr.ThreadClearanceM * vPeak, 0.12f, 0.72f), QuerySealedRatio(plan, host, tTick), MathEx.Clamp01(loadN / 25f), 0.05f, false, host);
                            imp.IsDetentImpact = true;
                            imp.DetentResonanceSuppression = 0.82f;
                        }
                    }
                    tCur += strokeDur;
                    if (s < strokes - 1) tCur += MathEx.Clamp(0.145f + 0.045f * rng.NextFloat(), 0.11f, 0.22f);
                }
                if (tr.SeatAtEnd && tr.AxialPreloadEndN >= tr.AxialPreloadStartN)
                {
                    float tSeat = tCur;
                    plan.Slides.Add(new InverseContinuousSlideEvent
                    {
                        StartTimeSec = Math.Max(tr.StartTimeSec, tSeat - 0.045f), DurationSec = 0.045f, MovingPart = rot, GuidePart = mat,
                        InitialSpeedMs = Math.Max(0.03f, vPeakLast * 0.55f), PeakSpeedMs = Math.Max(0.04f, vPeakLast * 0.45f),
                        TerminalSpeedMs = 0.015f, NormalForceN = Math.Max(2f, tr.AxialPreloadEndN * 1.4f),
                        StartPositionM = rot.Spec.PositionM, EndPositionM = mat.Spec.PositionM
                    });
                    var seatImp = AddImpact(plan, tSeat, rot, mat, 0.30f * rot.MassKg, MathEx.Clamp(0.28f + 0.030f * tr.AxialPreloadEndN + vPeakLast * 0.90f, 0.25f, 1.8f), QuerySealedRatio(plan, host, tSeat), MathEx.Clamp01(tr.AxialPreloadEndN / 24f), host != null ? 0.20f : 0.12f, false, host);
                    seatImp.IsDetentImpact = true;
                    seatImp.DetentResonanceSuppression = 0.65f;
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
