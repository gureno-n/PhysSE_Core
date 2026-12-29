using System;
namespace PhysSE.Core
{
    internal static class InverseImpactCompiler
    {
        internal static DerivedPartPhysics ResolveHost(CompiledInversePlan plan, DerivedPartPhysics p) =>
            p.Spec.Support.Kind == InverseSupportKind.FastenedToParent && !string.IsNullOrEmpty(p.Spec.Support.ParentPartId)
            && plan.PartsById.TryGetValue(p.Spec.Support.ParentPartId, out var host) ? host : null;
        internal static DerivedPartPhysics ResolveHost(CompiledInversePlan plan, string id, DerivedPartPhysics a, DerivedPartPhysics b) =>
            !string.IsNullOrEmpty(id) ? plan.PartsById[id] : (ResolveHost(plan, a) ?? ResolveHost(plan, b));
        internal static float QuerySealedRatio(CompiledInversePlan plan, DerivedPartPhysics host, float timeSec)
        {
            if (host == null || !host.IsHollow) return 0f;
            var frames = new System.Collections.Generic.List<CavityApertureKeyframe>();
            foreach (var track in plan.DynamicCavities)
                if (track.EnclosurePart == host) frames.AddRange(track.Keyframes);
            if (frames.Count == 0) return host.Spec.OpenFaces == 0 ? 0.96f : 0.22f;
            frames.Sort((a, b) => a.TimeSec.CompareTo(b.TimeSec));
            float open = frames[0].OpenRatio;
            if (!(timeSec > frames[0].TimeSec)) return 1f - MathEx.Clamp01(open);
            open = frames[frames.Count - 1].OpenRatio;
            for (int i = 1; i < frames.Count; i++)
            {
                    if (timeSec > frames[i].TimeSec) continue;
                    float dt = frames[i].TimeSec - frames[i - 1].TimeSec;
                    open = MathEx.Lerp(frames[i - 1].OpenRatio, frames[i].OpenRatio, dt > 0f ? MathEx.Clamp01((timeSec - frames[i - 1].TimeSec) / dt) : 1f);
                    break;
            }
            return 1f - MathEx.Clamp01(open);
        }
        internal static float MinDimension(DerivedPartPhysics p) => Math.Min(p.Spec.DimensionsM.X, Math.Min(p.Spec.DimensionsM.Y, p.Spec.DimensionsM.Z));
        internal static float MaxDimension(DerivedPartPhysics p) => Math.Max(p.Spec.DimensionsM.X, Math.Max(p.Spec.DimensionsM.Y, p.Spec.DimensionsM.Z));
        internal static float DeriveCantileverStiffness(DerivedPartPhysics part)
        {
            float dx = part.Spec.DimensionsM.X, dy = part.Spec.DimensionsM.Y, dz = part.Spec.DimensionsM.Z,
                min = Math.Min(dx, Math.Min(dy, dz)), max = Math.Max(dx, Math.Max(dy, dz)), len = Math.Max(0.008f, max), thick = Math.Max(0.0003f, part.IsHollow ? part.EffectiveWallM : min);
            float width = Math.Max(0.002f, dx + dy + dz - min - max);
            return MathEx.Clamp((float)(3.0 * part.MaterialDef.YoungsModulusGpa * 1e9 * width * thick * thick * thick / (12.0 * len * len * len)), 50f, 250000f);
        }
        internal static InverseImpactContactEvent AddImpact(CompiledInversePlan plan, float time, DerivedPartPhysics a, DerivedPartPhysics b, float mass, float speed, float sealedRatio = 0f,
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
        internal static InverseImpactContactEvent AddFreeImpact(CompiledInversePlan plan, float time, DerivedPartPhysics moving, DerivedPartPhysics target, float mass, float speed, Vec3 position,
            float tangent = 0f, float support = 0f)
        {
            var e = AddImpact(plan, time, moving, target, mass, speed, QuerySealedRatio(plan, target, time), support: support);
            e.IsFreeImpact = true;
            e.ContactPositionM = position;
            e.TangentialSpeedMs = tangent;
            return e;
        }
        internal static float ThinAmp(DerivedPartPhysics p)
        {
            float w = p.IsHollow ? p.EffectiveWallM : MinDimension(p), slend = w / Math.Max(0.01f, p.EquivalentBody.Size);
            return slend < 0.25f ? MathEx.Clamp((float)Math.Pow(0.25f / Math.Max(0.005f, slend), 0.42), 1f, 3.2f) : 1f;
        }
        internal static void CompileFreeImpacts(InverseSceneSpec spec, CompiledInversePlan plan, InverseEventSeedTracker seedTracker)
        {
            foreach (var fi in spec.FreeImpacts)
            {
                if (fi.DropHeightM <= 1e-5f && fi.InitialVelocityMs.Length <= 1e-4f && fi.AngularSpeedRadSec <= 1e-4f) continue;
                var moving = plan.PartsById[fi.MovingPartId];
                var target = !string.IsNullOrEmpty(fi.TargetPartId) ? plan.PartsById[fi.TargetPartId] : ResolveFloorTarget(spec, plan, moving.Spec.PositionM);
                float vx = fi.InitialVelocityMs.X, vy = fi.InitialVelocityMs.Y, vz = fi.InitialVelocityMs.Z, g = fi.GravityMps2;
                float tFall, vNormal;
                Vec3 hitPos;
                if (fi.DropHeightM > 1e-5f)
                {
                    if (g > 0.01f)
                    {
                        float vDown = (float)Math.Sqrt(Math.Max(0f, vy * vy + 2f * g * fi.DropHeightM));
                        tFall = Math.Max(0f, (vy + vDown) / g); vNormal = vDown;
                    }
                    else if (vy < -1e-4f)
                    {
                        tFall = fi.DropHeightM / (-vy); vNormal = -vy;
                    }
                    else continue;
                    float topY = !string.IsNullOrEmpty(fi.TargetPartId) ? target.Spec.PositionM.Y + target.Spec.DimensionsM.Y * 0.5f : 0f;
                    hitPos = new Vec3(moving.Spec.PositionM.X + vx * tFall, topY, moving.Spec.PositionM.Z + vz * tFall);
                }
                else
                {
                    tFall = 0f; vNormal = Math.Max(0f, -vy);
                    hitPos = !string.IsNullOrEmpty(fi.TargetPartId) ? target.Spec.PositionM : new Vec3(moving.Spec.PositionM.X, 0f, moving.Spec.PositionM.Z);
                }
                float vHoriz = (float)Math.Sqrt(vx * vx + vz * vz);
                Vec3 horizDir = vHoriz > 1e-4f ? new Vec3(vx / vHoriz, 0f, vz / vHoriz) : new Vec3(1f, 0f, 0f);
                float minDim = MinDimension(moving), maxDim = MaxDimension(moving), vTan = vHoriz + fi.AngularSpeedRadSec * Math.Max(0.004f, 0.5f * maxDim), t0 = fi.StartTimeSec + tFall;
                if (vNormal <= 1e-4f)
                {
                    if (vHoriz > 1e-4f)
                        InverseRollingCompiler.AddRollingMotion(plan, moving, target, fi.StartTimeSec, vHoriz, horizDir, hitPos, g, 0f, 3.5f, 0f);
                    else if (fi.AngularSpeedRadSec > 1e-4f)
                    {
                        float vSpin = fi.AngularSpeedRadSec * Math.Max(0.004f, 0.5f * maxDim), dur = MathEx.Clamp(0.18f + 0.012f * fi.AngularSpeedRadSec, 0.16f, 1.4f);
                        plan.Slides.Add(new InverseContinuousSlideEvent
                        {
                            MovingPart = moving, GuidePart = target, StartTimeSec = fi.StartTimeSec, DurationSec = dur, InitialSpeedMs = vSpin, PeakSpeedMs = vSpin, TerminalSpeedMs = vSpin * 0.15f,
                            NormalForceN = Math.Max(0.08f, moving.MassKg * Math.Max(1f, g)), TravelDistanceM = vSpin * dur * 0.5f, StartPositionM = hitPos, EndPositionM = hitPos
                        });
                    }
                    continue;
                }
                if (moving.MaterialDef.IsLiquid || target.MaterialDef.IsLiquid)
                {
                    var fluidPart = target.MaterialDef.IsLiquid ? target : moving;
                    var container = (!target.MaterialDef.IsLiquid && target.IsHollow) ? target : null;
                    float depthM = MathEx.Clamp(fluidPart.Spec.DimensionsM.Y, 0.005f, 3.0f), splash = MathEx.Clamp01(0.28f + 0.55f * MathEx.Clamp01(vNormal / 5.5f) * MathEx.Clamp01(moving.EquivalentBody.Size / 0.06f));
                    var waterBody = new BodyParams
                    {
                        Material = MaterialId.Water, Shape = ShapeKind.WaterPool, IsStatic = true, Position = hitPos, WaterDepth = depthM, Size = fluidPart.EquivalentBody.Size,
                        SizeX = fluidPart.Spec.DimensionsM.X, SizeY = depthM, SizeZ = fluidPart.Spec.DimensionsM.Z
                    };
                    float tailSec = FluidAcousticsSimulator.EstimateUnifiedSloshTailSec(moving.EquivalentBody, waterBody, vNormal, splash, depthM);
                    plan.FluidImpacts.Add(new InverseFluidImpactEvent
                    {
                        TimeSec = t0, ImpactorPart = moving, FluidPart = fluidPart, ContainerPart = container, EntryPositionM = hitPos, ImpactSpeedMs = vNormal, WaterDepthM = depthM,
                        SplashAmount = splash, EstimatedTailSec = tailSec, FillRatio = 0.5f
                    });
                    continue;
                }
                var rng = new DeterministicRng(seedTracker.NextSeed(InverseEventSeed.ForFreeImpactSpec(spec.Seed, fi)));
                float severity = 0f, fracDamp = 0f, intactScale = 1f;
                bool fracA = false;
                if (fi.AllowBrittleFracture && (moving.MaterialDef.CanBrittleFracture || target.MaterialDef.CanBrittleFracture))
                {
                    float eA = moving.MaterialDef.YoungsModulusGpa * MathEx.Lerp(0.45f, 1.35f, moving.EquivalentBody.Hardness),
                        eB = target.MaterialDef.YoungsModulusGpa * MathEx.Lerp(0.45f, 1.35f, target.EquivalentBody.Hardness), eEff = 1f / (1f / Math.Max(0.2f, eA) + 1f / Math.Max(0.2f, eB)), rhoEff = (moving.MaterialDef.DensityKgM3 * target.MaterialDef.DensityKgM3) / Math.Max(100f, moving.MaterialDef.DensityKgM3 + target.MaterialDef.DensityKgM3) * 2f;
                    float stressMpa = 0.62f * (float)Math.Pow(Math.Max(0.5f, eEff), 0.75) * (float)Math.Pow(Math.Max(0.1f, rhoEff / 2500.0), 0.25) * (float)Math.Pow(Math.Max(0.1f, vNormal), 0.60),
                        ratioA = moving.MaterialDef.CanBrittleFracture ? stressMpa * ThinAmp(moving) / Math.Max(1f, moving.MaterialDef.FractureStressThresholdMpa) : 0f, ratioB = target.MaterialDef.CanBrittleFracture ? stressMpa * ThinAmp(target) / Math.Max(1f, target.MaterialDef.FractureStressThresholdMpa) : 0f, bestRatio = Math.Max(ratioA, ratioB);
                    if (bestRatio > 1f)
                    {
                        fracA = ratioA >= ratioB; severity = MathEx.Clamp01(0.28f + 0.55f * (bestRatio - 1f));
                        var fracPart = fracA ? moving : target;
                        fracDamp = 4.60517f * severity / DebrisSynthesizer.FractureWindowSec(fracPart.Spec.Material);
                        intactScale = MathEx.Clamp01(1f - 2.8f * severity);
                        var fracture = new InverseFractureEvent
                        {
                            TimeSec = t0, Striker = moving, Receiver = target, HostEnclosure = ResolveHost(plan, target) ?? ResolveHost(plan, moving),
                            FracturedIsStriker = fracA, NormalSpeedMs = vNormal, Severity = severity, FragmentScale = fi.FractureFragmentScale, ContactPositionM = hitPos
                        };
                        InverseRollingCompiler.PopulateFractureDebris(fi, rng, fracture, fracPart, severity, g, vNormal, t0, hitPos);
                        plan.Fractures.Add(fracture);
                    }
                }
                var primary = AddFreeImpact(plan, t0, moving, target, moving.MassKg, vNormal, hitPos, vTan, target.Spec.Support.Kind == InverseSupportKind.RestingOnSurface ? 1f : 0.35f);
                primary.FractureDampingStriker = fracA ? fracDamp : 0f; primary.FractureDampingReceiver = (!fracA && severity > 0f) ? fracDamp : 0f;
                if (intactScale > 0.08f && g > 0.1f)
                {
                    bool isFlatThin = !moving.IsHollow && minDim / Math.Max(0.001f, maxDim) < 0.22f;
                    float ePair = MathEx.Clamp((float)Math.Sqrt(Math.Max(0.02f, moving.MaterialDef.Restitution * target.MaterialDef.Restitution)), 0.14f, 0.78f),
                        shapeE = (moving.Spec.Shape == ShapeKind.Sphere || (moving.Spec.Shape == ShapeKind.Cylinder && !isFlatThin)) ? 1f : (isFlatThin ? 0.86f : 0.82f), vCur = vNormal, tCur = t0, vH = vHoriz;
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
                        AddFreeImpact(plan, tCur, moving, target, moving.MassKg * intactScale, vCur, curPos, vH, target.Spec.Support.Kind == InverseSupportKind.RestingOnSurface ? 0.85f : 0.30f);
                    }
                    if (isFlatThin && intactScale > 0.25f)
                    {
                        float dtRock = MathEx.Clamp(0.026f + 0.018f * (maxDim / 0.03f), 0.014f, 0.048f), vRock = MathEx.Clamp(Math.Max(0.18f, vCur * 0.85f), 0.14f, 0.95f);
                        for (int r = 0; r < 7; r++)
                        {
                            tCur += dtRock;
                            AddFreeImpact(plan, tCur, moving, target, 0.42f * moving.MassKg * intactScale, vRock, curPos, vH * 0.3f, 0.25f);
                            dtRock *= 0.76f; vRock *= 0.74f;
                            if (dtRock < 0.005f || vRock < 0.045f) break;
                        }
                    }
                    if (fi.TransitionToRolling && intactScale > 0.2f && vH > 0.06f)
                        InverseRollingCompiler.AddRollingMotion(plan, moving, target, tCur + 0.012f, vH, horizDir, curPos, g, 0f, 3.5f, 0f);
                }
            }
        }
        internal static void CompileRolling(InverseSceneSpec spec, CompiledInversePlan plan) => InverseRollingCompiler.CompileRolling(spec, plan);
        internal static float PairRestitution(DerivedPartPhysics a, DerivedPartPhysics b) => MathEx.Clamp((float)Math.Sqrt(Math.Max(0.02f, a.MaterialDef.Restitution * b.MaterialDef.Restitution)), 0.12f, 0.76f);
        internal static InverseImpactContactEvent MakeImpact(float time, DerivedPartPhysics a, DerivedPartPhysics b, float mEff, float vNormal)
        {
            float mReceiver = b.MassKg, mStar = (mEff * mReceiver) / Math.Max(1e-7f, mEff + mReceiver), ePair = PairRestitution(a, b);
            return new InverseImpactContactEvent
            {
                TimeSec = time, Striker = a, Receiver = b, NormalSpeedMs = vNormal, EffectiveMassKg = mEff, ImpulseNs = (1f + ePair) * mStar * vNormal, ContactPositionM = b.Spec.PositionM
            };
        }
        internal static void AddDiagnosticOnce(CompiledInversePlan plan, string note)
        {
            if (!plan.DiagnosticNotes.Contains(note)) plan.DiagnosticNotes.Add(note);
        }
        internal static DerivedPartPhysics ResolveFloorTarget(InverseSceneSpec spec, CompiledInversePlan plan, Vec3 pos)
        {
            var floor = DerivedPartPhysics.DeriveFloor(spec.Room, spec.Microphone, pos);
            if (!spec.Room.EnableFloor) AddDiagnosticOnce(plan, "Implicit floor plane used while room.enableFloor is false.");
            return floor;
        }
    }
}
