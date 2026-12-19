using System;
using System.Collections.Generic;

namespace PhysSE.Core
{
    public readonly struct ImpactEvent
    {
        public readonly float TimeSec;
        public readonly Vec3 Position;
        public readonly Vec3 Normal;
        public readonly float NormalSpeed;
        public readonly float TangentialSpeed;
        public readonly float ImpulseScale;
        internal readonly bool UsesStrictContact;
        internal readonly Vec3? BodyCenterA;
        internal readonly Vec3? BodyCenterB;

        public ImpactEvent(float timeSec, Vec3 position, Vec3 normal, float normalSpeed, float tangentialSpeed, float impulseScale)
            : this(timeSec, position, normal, normalSpeed, tangentialSpeed, impulseScale, false, null, null)
        {
        }

        internal ImpactEvent(float timeSec, Vec3 position, Vec3 normal, float normalSpeed, float tangentialSpeed,
            float impulseScale, bool usesStrictContact, Vec3? bodyCenterA, Vec3? bodyCenterB)
        {
            TimeSec = timeSec;
            Position = position;
            Normal = normal;
            NormalSpeed = normalSpeed;
            TangentialSpeed = tangentialSpeed;
            ImpulseScale = impulseScale;
            UsesStrictContact = usesStrictContact;
            BodyCenterA = bodyCenterA;
            BodyCenterB = bodyCenterB;
        }
    }

    public readonly struct FrictionEvent
    {
        public readonly float StartTimeSec;
        public readonly float DurationSec;
        public readonly Vec3 StartPosition;
        public readonly Vec3 EndPosition;
        public readonly float SlideSpeed;
        public readonly float EndSlideSpeed;
        public readonly float NormalForceScale;

        public FrictionEvent(float startTimeSec, float durationSec, Vec3 startPosition, Vec3 endPosition, float slideSpeed, float normalForceScale)
            : this(startTimeSec, durationSec, startPosition, endPosition, slideSpeed, slideSpeed, normalForceScale)
        {
        }

        public FrictionEvent(float startTimeSec, float durationSec, Vec3 startPosition, Vec3 endPosition, float slideSpeed, float endSlideSpeed, float normalForceScale)
        {
            StartTimeSec = startTimeSec;
            DurationSec = durationSec;
            StartPosition = startPosition;
            EndPosition = endPosition;
            SlideSpeed = slideSpeed;
            EndSlideSpeed = endSlideSpeed;
            NormalForceScale = normalForceScale;
        }
    }

    public readonly struct DebrisDropEvent
    {
        public readonly float LaunchTimeSec;
        public readonly float FloorHitTimeSec;
        public readonly Vec3 LaunchPos;
        public readonly Vec3 HitPos;
        public readonly float HitSpeed;
        public readonly float PieceSize;
        public readonly bool IsWaterDrop;
        public readonly int BounceIndex;
        public readonly int ScaleTier;
        public readonly int Seed;

        public DebrisDropEvent(
            float launchTimeSec,
            float floorHitTimeSec,
            Vec3 launchPos,
            Vec3 hitPos,
            float hitSpeed,
            float pieceSize,
            bool isWaterDrop,
            int bounceIndex,
            int scaleTier,
            int seed)
        {
            LaunchTimeSec = launchTimeSec;
            FloorHitTimeSec = floorHitTimeSec;
            LaunchPos = launchPos;
            HitPos = hitPos;
            HitSpeed = hitSpeed;
            PieceSize = pieceSize;
            IsWaterDrop = isWaterDrop;
            BounceIndex = bounceIndex;
            ScaleTier = scaleTier;
            Seed = seed;
        }
    }

    public readonly struct RollingEvent
    {
        public readonly float StartTimeSec;
        public readonly float DurationSec;
        public readonly Vec3 StartPosition;
        public readonly Vec3 EndPosition;
        public readonly float InitialSpeed;
        public readonly float BodyRadius;
        public readonly float PieceSize;
        public readonly bool IsDebris;
        public readonly bool IsRollableShape;
        public readonly int Seed;

        public RollingEvent(
            float startTimeSec,
            float durationSec,
            Vec3 startPosition,
            Vec3 endPosition,
            float initialSpeed,
            float bodyRadius,
            float pieceSize,
            bool isDebris,
            bool isRollableShape,
            int seed)
        {
            StartTimeSec = startTimeSec;
            DurationSec = durationSec;
            StartPosition = startPosition;
            EndPosition = endPosition;
            InitialSpeed = initialSpeed;
            BodyRadius = bodyRadius;
            PieceSize = pieceSize;
            IsDebris = isDebris;
            IsRollableShape = isRollableShape;
            Seed = seed;
        }
    }

    public readonly struct TrajectorySample
    {
        public readonly float TimeSec;
        public readonly Vec3 PosA;
        public readonly Vec3 PosB;

        public TrajectorySample(float timeSec, Vec3 posA, Vec3 posB)
        {
            TimeSec = timeSec;
            PosA = posA;
            PosB = posB;
        }
    }

    public sealed class SimulationTimeline
    {
        public List<ImpactEvent> Impacts { get; } = new List<ImpactEvent>();
        public List<ImpactEvent> FloorImpacts { get; } = new List<ImpactEvent>();
        public List<FrictionEvent> Frictions { get; } = new List<FrictionEvent>();
        public List<RollingEvent> BodyRolls { get; } = new List<RollingEvent>();
        public List<DebrisDropEvent> DebrisDrops { get; } = new List<DebrisDropEvent>();
        public List<TrajectorySample> TrajectorySamples { get; } = new List<TrajectorySample>();
        public Vec3 PredictedImpactPoint { get; set; }
        public float PredictedImpactTimeSec { get; set; }
        public bool WillCollideNaturally { get; set; }
        public float ClosestDistanceM { get; set; }
        public Vec3 EffectiveVelocityA { get; set; }
        public Vec3 EffectiveVelocityB { get; set; }
        public float PhysicalFractureSeverity { get; set; }
        public int FracturedBodyIndex { get; set; } = -1;
        public float AudioActivityEndSec { get; set; }

        public void SamplePose(float timeSec, out Vec3 posA, out Vec3 posB)
        {
            int count = TrajectorySamples.Count;
            if (count == 0)
            {
                posA = PredictedImpactPoint;
                posB = PredictedImpactPoint;
                return;
            }
            if (timeSec <= TrajectorySamples[0].TimeSec)
            {
                posA = TrajectorySamples[0].PosA;
                posB = TrajectorySamples[0].PosB;
                return;
            }
            if (timeSec >= TrajectorySamples[count - 1].TimeSec)
            {
                posA = TrajectorySamples[count - 1].PosA;
                posB = TrajectorySamples[count - 1].PosB;
                return;
            }

            int lo = 0;
            int hi = count - 1;
            while (lo + 1 < hi)
            {
                int mid = (lo + hi) >> 1;
                if (TrajectorySamples[mid].TimeSec <= timeSec) lo = mid;
                else hi = mid;
            }

            var s0 = TrajectorySamples[lo];
            var s1 = TrajectorySamples[hi];
            float span = Math.Max(1e-5f, s1.TimeSec - s0.TimeSec);
            float u = MathEx.Clamp01((timeSec - s0.TimeSec) / span);
            posA = Vec3.Lerp(s0.PosA, s1.PosA, u);
            posB = Vec3.Lerp(s0.PosB, s1.PosB, u);
        }
    }

    /// <summary>
    /// 3D 空間の物体形状（球/箱/円柱/板/水面）に基づく厳密接触検出、反発・摩擦・水中減衰の軌道計算、
    /// ヘルツ接触応力に基づく脆性破壊判定（金属非破壊）を決定論的に評価する。
    /// </summary>
    public static partial class PhysicsTrajectoryEvaluator
    {
        private const float Gravity = 9.81f;

        private static float GetBodyGravity(BodyParams body)
        {
            if (body == null || body.IsStatic) return 0f;
            return MathEx.Clamp(MathEx.Sanitize(body.Gravity, Gravity), 0f, 50f);
        }

        private static Vec3 PredictFreePosition(Vec3 p0, Vec3 v0, float g, float t, bool floorEnabled, float floorY)
        {
            Vec3 p = p0 + v0 * t + new Vec3(0f, -0.5f * g * t * t, 0f);
            if (floorEnabled && p.Y < floorY)
                p = new Vec3(p.X, floorY, p.Z);
            return p;
        }

        private static Vec3 PredictFreeVelocity(Vec3 v0, float g, float t, bool floorEnabled, float p0Y, float floorY)
        {
            if (g <= 1e-4f) return v0;
            if (floorEnabled)
            {
                if (p0Y <= floorY + 1e-4f)
                {
                    if (v0.Y <= 0f)
                        return new Vec3(v0.X, v0.Y < -0.05f && t <= 0.005f ? v0.Y : 0f, v0.Z);
                }
                else
                {
                    float disc = v0.Y * v0.Y + 2f * g * (p0Y - floorY);
                    float tFloor = (v0.Y + (float)Math.Sqrt(Math.Max(0f, disc))) / g;
                    if (t > tFloor + 0.005f)
                        return new Vec3(v0.X, 0f, v0.Z);
                    float tEff = Math.Min(t, tFloor);
                    return v0 + new Vec3(0f, -g * tEff, 0f);
                }
            }
            return v0 + new Vec3(0f, -g * t, 0f);
        }

        public static SimulationTimeline Evaluate(PhysSESceneState state)
        {
            var timeline = new SimulationTimeline();
            var rng = new DeterministicRng(state.Simulation.Seed ^ 0x51A7F3);

            var defA = MaterialLibrary.Get(state.BodyA.Material);
            var defB = MaterialLibrary.Get(state.BodyB.Material);
            bool hasWater = defA.IsLiquid || defB.IsLiquid;

            Vec3 posA0 = state.BodyA.Position;
            Vec3 posB0 = state.BodyB.Position;
            Vec3 velA0 = state.BodyA.IsStatic ? Vec3.Zero : state.BodyA.Velocity;
            Vec3 velB0 = state.BodyB.IsStatic ? Vec3.Zero : state.BodyB.Velocity;
            float gA = GetBodyGravity(state.BodyA);
            float gB = GetBodyGravity(state.BodyB);
            bool floorEnabled0 = state.Room.EnableFloor;

            Vec3 relVel0 = velA0 - velB0;
            float relSpeed0 = relVel0.Length;
            float gravityMotionScale = Math.Max(gA, gB) * 0.35f;
            float effectiveMotionSpeed = Math.Max(relSpeed0, gravityMotionScale);
            bool hasPhysicalMotion = relSpeed0 > 0.05f || gA > 0.01f || gB > 0.01f;
            Vec3 fallbackDir = (posA0 - posB0).Length > 1e-4f ? (posA0 - posB0).Normalized : Vec3.UnitY;

            // 1. 形状表面ベースのスイープ接触検出（物体A/Bそれぞれの重力放物線を含む）
            Vec3 hA = GetHalfExtents(state.BodyA);
            Vec3 hB = GetHalfExtents(state.BodyB);
            float floorY0A = Math.Min(posA0.Y, hA.Y);
            float floorY0B = Math.Min(posB0.Y, hB.Y);
            float initialDist = Vec3.Distance(posA0, posB0);
            float minBodySize = Math.Max(0.001f, Math.Min(state.BodyA.GetMinAxisSize(), state.BodyB.GetMinAxisSize()));
            float maxExtentSum = state.BodyA.GetMaxAxisSize() + state.BodyB.GetMaxAxisSize();
            float sweepStepDist = Math.Min(0.004f, Math.Max(0.0004f, minBodySize * 0.35f));
            float maxSweepSec = effectiveMotionSpeed > 0.05f
                ? MathEx.Clamp((initialDist + maxExtentSum + 2.5f) / effectiveMotionSpeed, 0.12f, Math.Min(2.0f, Math.Max(0.4f, state.Simulation.DurationSec * 0.7f)))
                : 0.15f;
            float sweepDt = effectiveMotionSpeed > 0.05f
                ? MathEx.Clamp(sweepStepDist / effectiveMotionSpeed, 5.0e-6f, 0.0015f)
                : 0.0015f;
            int maxSweepSteps = MathEx.Clamp((int)Math.Ceiling(maxSweepSec / sweepDt), 16, 24000);
            sweepDt = maxSweepSec / maxSweepSteps;

            float minSep = float.MaxValue;
            float tClosest = 0.08f;
            Vec3 hitNormal = fallbackDir;
            bool exactContactFound = false;

            for (int step = 0; step <= maxSweepSteps; step++)
            {
                float t = step * sweepDt;
                Vec3 pA = PredictFreePosition(posA0, velA0, gA, t, floorEnabled0, floorY0A);
                Vec3 pB = PredictFreePosition(posB0, velB0, gB, t, floorEnabled0, floorY0B);
                EvaluateShapeContact(pA, state.BodyA.Shape, hA, pB, state.BodyB.Shape, hB, fallbackDir, out float sep, out Vec3 nBtoA);

                if (sep < minSep)
                {
                    minSep = sep;
                    tClosest = t;
                    hitNormal = nBtoA;
                }

                if (sep <= 0f)
                {
                    // バイセクションで表面ちょうど（貫通ゼロ）まで時刻を詰める
                    float tPrev = Math.Max(0f, (step - 1) * sweepDt);
                    float tLo = tPrev;
                    float tHi = t;
                    for (int iter = 0; iter < 8; iter++)
                    {
                        float tMid = 0.5f * (tLo + tHi);
                        Vec3 pAm = PredictFreePosition(posA0, velA0, gA, tMid, floorEnabled0, floorY0A);
                        Vec3 pBm = PredictFreePosition(posB0, velB0, gB, tMid, floorEnabled0, floorY0B);
                        EvaluateShapeContact(pAm, state.BodyA.Shape, hA, pBm, state.BodyB.Shape, hB, fallbackDir, out float sepMid, out _);
                        if (sepMid <= 0f) tHi = tMid;
                        else tLo = tMid;
                    }
                    tClosest = tHi;
                    Vec3 pAh = PredictFreePosition(posA0, velA0, gA, tClosest, floorEnabled0, floorY0A);
                    Vec3 pBh = PredictFreePosition(posB0, velB0, gB, tClosest, floorEnabled0, floorY0B);
                    EvaluateShapeContact(pAh, state.BodyA.Shape, hA, pBh, state.BodyB.Shape, hB, fallbackDir, out minSep, out hitNormal);
                    exactContactFound = true;
                    break;
                }
            }

            bool naturalHit = hasPhysicalMotion && (exactContactFound || minSep <= 0.08f);
            timeline.ClosestDistanceM = Math.Max(0f, minSep);
            timeline.WillCollideNaturally = naturalHit;

            Vec3 effectiveVelA = PredictFreeVelocity(velA0, gA, tClosest, floorEnabled0, posA0.Y, floorY0A);
            Vec3 effectiveVelB = PredictFreeVelocity(velB0, gB, tClosest, floorEnabled0, posB0.Y, floorY0B);
            Vec3 pAatHit;
            Vec3 pBatHit;

            if (naturalHit)
            {
                tClosest = Math.Max(0.002f, tClosest);
                pAatHit = PredictFreePosition(posA0, velA0, gA, tClosest, floorEnabled0, floorY0A);
                pBatHit = PredictFreePosition(posB0, velB0, gB, tClosest, floorEnabled0, floorY0B);
                effectiveVelA = PredictFreeVelocity(velA0, gA, tClosest, floorEnabled0, posA0.Y, floorY0A);
                effectiveVelB = PredictFreeVelocity(velB0, gB, tClosest, floorEnabled0, posB0.Y, floorY0B);
                if (minSep < 0f)
                {
                    // 初期状態から重なっていた場合も非貫通表面位置へ押し戻す
                    if (state.BodyB.IsStatic)
                        pAatHit += hitNormal * (-minSep + 0.001f);
                    else if (state.BodyA.IsStatic)
                        pBatHit -= hitNormal * (-minSep + 0.001f);
                    else
                    {
                        pAatHit += hitNormal * ((-minSep + 0.001f) * 0.5f);
                        pBatHit -= hitNormal * ((-minSep + 0.001f) * 0.5f);
                    }
                }
            }
            else if (relSpeed0 < 0.05f && gA <= 0.01f && gB <= 0.01f)
            {
                Vec3 dir = (posB0 - posA0).Length > 1e-4f ? (posB0 - posA0).Normalized : Vec3.UnitX;
                effectiveVelA = dir * 2.4f;
                tClosest = 0.08f;
                pBatHit = posB0;
                pAatHit = ComputeSurfaceContactPoint(posB0, state.BodyB.Shape, hB, state.BodyA.Shape, hA, -dir);
                hitNormal = (pAatHit - pBatHit).Length > 1e-4f ? (pAatHit - pBatHit).Normalized : -dir;
            }
            else
            {
                // 方向が逸れているが速度・重力がある場合
                pAatHit = PredictFreePosition(posA0, velA0, gA, tClosest, floorEnabled0, floorY0A);
                pBatHit = PredictFreePosition(posB0, velB0, gB, tClosest, floorEnabled0, floorY0B);
            }

            timeline.EffectiveVelocityA = effectiveVelA;
            timeline.EffectiveVelocityB = effectiveVelB;

            Vec3 relEff = effectiveVelA - effectiveVelB;
            if (hitNormal.SqrLength < 1e-6f) hitNormal = Vec3.UnitY;

            // 外向き法線に対する接近速度の大きさ
            float vn = Math.Abs(Vec3.Dot(relEff, hitNormal));
            if (vn < 0.15f && (state.Simulation.EnableImpact || state.Simulation.Mode == InteractionMode.Impact))
                vn = Math.Max(0.45f, relEff.Length * 0.6f);

            Vec3 tangentVel = relEff - hitNormal * Vec3.Dot(relEff, hitNormal);
            float vt = tangentVel.Length;

            // 実際の表面接触点
            Vec3 halfB = hB;
            Vec3 hitPoint = pBatHit + new Vec3(
                MathEx.Clamp(pAatHit.X - pBatHit.X, -halfB.X, halfB.X),
                MathEx.Clamp(pAatHit.Y - pBatHit.Y, -halfB.Y, halfB.Y),
                MathEx.Clamp(pAatHit.Z - pBatHit.Z, -halfB.Z, halfB.Z));

            timeline.PredictedImpactPoint = hitPoint;
            timeline.PredictedImpactTimeSec = tClosest;

            bool wantImpact = state.Simulation.EnableImpact;
            bool wantFriction = state.Simulation.EnableFriction;
            if (!wantImpact && !wantFriction && state.Simulation.Mode == InteractionMode.Auto)
                wantImpact = true;

            if (wantImpact)
            {
                timeline.Impacts.Add(new ImpactEvent(
                    timeSec: tClosest,
                    position: hitPoint,
                    normal: hitNormal,
                    normalSpeed: Math.Max(0.20f, vn),
                    tangentialSpeed: vt,
                    impulseScale: 1.0f));
            }

            Vec3 slideDir = tangentVel.Length > 0.05f ? tangentVel.Normalized : (relEff.Length > 0.05f ? relEff.Normalized : Vec3.UnitX);
            if (wantFriction)
            {
                float frictionSpeed = Math.Max(0.25f, vt > 0.1f ? vt : relEff.Length);
                float start = wantImpact ? tClosest + 0.015f : 0.05f;
                float maxAllowedDur = Math.Max(0.08f, state.Simulation.DurationSec - start - 0.04f);
                float dur = MathEx.Clamp(state.Simulation.SlideDurationSec, 0.08f, maxAllowedDur);
                Vec3 endPos = hitPoint + slideDir * Math.Min(3.0f, frictionSpeed * dur);

                timeline.Frictions.Add(new FrictionEvent(
                    startTimeSec: start,
                    durationSec: dur,
                    startPosition: hitPoint,
                    endPosition: endPos,
                    slideSpeed: frictionSpeed,
                    normalForceScale: MathEx.Clamp(0.4f + (state.BodyA.GetEquivalentSize() + state.BodyB.GetEquivalentSize()) * 0.5f, 0.3f, 1.5f)));
            }

            // 2. 物理軌道シミュレーション（すり抜け完全防止・床落下バウンド＆転がり・水中減衰）
            float maxSimHorizonSec = state.Export.TrimSilence
                ? 16.0f
                : MathEx.Clamp(Math.Max(state.Simulation.DurationSec, 3.0f), 0.3f, 20.0f);

            BuildBounceTrajectory(state, defA, defB, hasWater, wantImpact, wantFriction, tClosest, pAatHit, pBatHit, hitNormal, effectiveVelA, effectiveVelB, slideDir, maxSimHorizonSec, timeline);

            // 3. 物理的破壊応力判定（金属は脆性破壊しない）
            if (hasWater)
            {
                timeline.PhysicalFractureSeverity = 0f;
                timeline.FracturedBodyIndex = -1;
            }
            else
            {
                EvaluatePhysicalFracture(state, defA, defB, vn, out float fracSeverity, out int fracIdx);
                timeline.PhysicalFractureSeverity = fracSeverity;
                timeline.FracturedBodyIndex = fracIdx;
            }

            // 速度に応じた連続散乱スケール（6〜8m/s で頭打ちせず高速時は広く・高く飛散する）
            float velScatter = vn <= 8.0f
                ? MathEx.Clamp(vn / 3.4f, 0.25f, 2.35f)
                : Math.Min(6.2f, 2.35f + 2.0f * (float)Math.Log10(1.0 + (vn - 8.0) / 5.5));
            bool floorEnabled = state.Room.EnableFloor;

            // 4. 破片・水飛沫イベント生成
            if (state.Simulation.EnableDebrisOrSplash && state.Simulation.DebrisAmount > 0.02f)
            {
                if (hasWater)
                {
                    bool bothLiquid = defA.IsLiquid && defB.IsLiquid;
                    bool liquidOnSolid = (defA.IsLiquid && !defB.IsLiquid && !WaterSynthesizer.IsPoolRole(state.BodyA, state.BodyB))
                                      || (defB.IsLiquid && !defA.IsLiquid && !WaterSynthesizer.IsPoolRole(state.BodyB, state.BodyA));

                    float impSize;
                    bool liquidImpactor;
                    BodyParams targetBody;
                    if (bothLiquid)
                    {
                        bool aPool = WaterSynthesizer.IsPoolRole(state.BodyA, state.BodyB) && !WaterSynthesizer.IsPoolRole(state.BodyB, state.BodyA);
                        bool bPool = WaterSynthesizer.IsPoolRole(state.BodyB, state.BodyA) && !WaterSynthesizer.IsPoolRole(state.BodyA, state.BodyB);
                        impSize = aPool ? state.BodyB.GetEquivalentSize() : (bPool ? state.BodyA.GetEquivalentSize() : Math.Min(state.BodyA.GetEquivalentSize(), state.BodyB.GetEquivalentSize()));
                        targetBody = aPool ? state.BodyA : state.BodyB;
                        liquidImpactor = true;
                    }
                    else if (liquidOnSolid)
                    {
                        BodyParams liquidBody = defA.IsLiquid ? state.BodyA : state.BodyB;
                        targetBody = defA.IsLiquid ? state.BodyB : state.BodyA;
                        impSize = liquidBody.GetEquivalentSize();
                        liquidImpactor = true;
                    }
                    else
                    {
                        impSize = !defA.IsLiquid ? state.BodyA.GetEquivalentSize() : state.BodyB.GetEquivalentSize();
                        targetBody = defB.IsLiquid ? state.BodyB : state.BodyA;
                        liquidImpactor = false;
                    }

                    // 水＋水・水＋固体で統一した無次元 Bo / We 連続飛沫放出量（1cm小滴では微量、大水塊は多数飛び散る）
                    float boEff = (impSize / 0.038f) * (impSize / 0.038f);
                    float ejectEnergy = liquidOnSolid
                        ? MathEx.Clamp01((boEff - 0.18f) / 3.8f + (vn > 4.2f ? (vn - 4.2f) * 0.045f * MathEx.Clamp01(impSize / 0.030f) : 0f))
                        : (liquidImpactor
                            ? MathEx.Clamp01((boEff - 1.15f) / 6.5f)
                            : MathEx.Clamp01((impSize - 0.012f) / 0.11f));
                    float splashScale = MathEx.Clamp01(state.Simulation.DebrisAmount) * ejectEnergy * MathEx.Clamp(velScatter, 0.28f, 2.2f);
                    int dropCount = ejectEnergy > 0.04f
                        ? MathEx.Clamp((int)Math.Round(MathEx.Lerp(0f, 54f, MathEx.Clamp01(splashScale))), 0, 56)
                        : 0;

                    float sizeNorm = MathEx.Clamp01((impSize - 0.035f) / 0.18f);
                    Vec3 targetHalf = GetHalfExtents(targetBody);
                    float targetTopY = Math.Max(0.02f, targetBody.Position.Y + targetHalf.Y);
                    float launchY = liquidOnSolid
                        ? Math.Max(0.02f, hitPoint.Y + 0.01f)
                        : Math.Max(0.02f, Math.Min(hitPoint.Y, MathEx.Lerp(0.03f, 0.11f, sizeNorm)));
                    float velHorizBoost = 0.42f + 0.58f * velScatter;
                    float velUpBoost = (float)Math.Sqrt(velScatter);

                    // 斜め衝突時は衝突側（ターゲットでない方の物体）の接線速度成分を飛沫の飛散方向へ自然に引き継ぐ
                    Vec3 impVel = ReferenceEquals(targetBody, state.BodyA)
                        ? (timeline.EffectiveVelocityB - timeline.EffectiveVelocityA)
                        : (timeline.EffectiveVelocityA - timeline.EffectiveVelocityB);
                    Vec3 hitNrm = timeline.Impacts.Count > 0 ? timeline.Impacts[0].Normal : Vec3.UnitY;
                    Vec3 tanVel = impVel - hitNrm * Vec3.Dot(impVel, hitNrm);
                    float tanHorizSpeed = (float)Math.Sqrt(tanVel.X * tanVel.X + tanVel.Z * tanVel.Z);
                    float tanCarryScale = tanHorizSpeed > 0.1f ? Math.Min(2.4f, tanHorizSpeed * 0.22f) / tanHorizSpeed : 0f;
                    float tanCarryX = tanVel.X * tanCarryScale;
                    float tanCarryZ = tanVel.Z * tanCarryScale;

                    for (int i = 0; i < dropCount; i++)
                    {
                        float angle = rng.Range(0f, (float)(Math.PI * 2.0));
                        bool earlyBurst = i < (dropCount * 2) / 5;
                        float horizSpeed = rng.Range(0.26f, 1.65f) * MathEx.Lerp(0.45f, 1.0f, sizeNorm) * velHorizBoost;
                        float vx = (float)Math.Cos(angle) * horizSpeed + tanCarryX * rng.Range(0.25f, 1.0f);
                        float vz = (float)Math.Sin(angle) * horizSpeed + tanCarryZ * rng.Range(0.25f, 1.0f);
                        float upSpeed = (earlyBurst ? rng.Range(0.20f, 0.78f) : rng.Range(0.55f, 1.95f)) * MathEx.Lerp(0.42f, 1.18f, sizeNorm) * velUpBoost;

                        float waterDebrisG = MathEx.Clamp(MathEx.Sanitize(defA.IsLiquid ? state.BodyA.Gravity : state.BodyB.Gravity, Gravity), 0f, 50f);
                        if (waterDebrisG <= 0.05f) continue;

                        // 着地先予測（まずターゲット上面を仮定し、外側に出るなら床面 y=0.02 へ切り替える）
                        float discTop = upSpeed * upSpeed + 2f * waterDebrisG * Math.Max(0.005f, launchY - (liquidOnSolid ? targetTopY : 0.02f));
                        float fallDurTop = (upSpeed + (float)Math.Sqrt(Math.Max(0f, discTop))) / waterDebrisG;
                        float probeX = hitPoint.X + vx * fallDurTop;
                        float probeZ = hitPoint.Z + vz * fallDurTop;
                        float footMargin = liquidOnSolid ? 1.0f : 1.15f;
                        bool inFootprint = Math.Abs(probeX - targetBody.Position.X) <= targetHalf.X * footMargin
                                          && Math.Abs(probeZ - targetBody.Position.Z) <= targetHalf.Z * footMargin;
                        if (!floorEnabled && !inFootprint) continue;

                        float landY = (liquidOnSolid && inFootprint) ? Math.Max(0.01f, targetTopY) : 0.02f;
                        float disc = upSpeed * upSpeed + 2f * waterDebrisG * Math.Max(0.005f, launchY - landY);
                        float fallDur = (upSpeed + (float)Math.Sqrt(Math.Max(0f, disc))) / waterDebrisG;
                        float lateSpan = MathEx.Lerp(0.085f, 0.24f, sizeNorm) * Math.Min(1.9f, 0.85f + 0.32f * velScatter);
                        float launchTime = tClosest + (earlyBurst ? rng.Range(0.010f, 0.070f) : rng.Range(0.038f, Math.Max(0.06f, lateSpan)));
                        float hitTime = launchTime + fallDur;
                        if (hitTime >= maxSimHorizonSec - 0.05f) continue;

                        Vec3 dropHitPos = new Vec3(
                            hitPoint.X + vx * fallDur,
                            landY,
                            hitPoint.Z + vz * fallDur);

                        float impactSpeedY = (float)Math.Sqrt(Math.Max(0.1f, disc));
                        float u = rng.NextFloat();
                        int tier = u > 0.70f ? (u > 0.88f ? 2 : 1) : 0;
                        float blobScale = liquidOnSolid ? MathEx.Clamp01((impSize - 0.045f) / 0.14f) : 0f;
                        float dropSize = tier == 2
                            ? rng.Range(MathEx.Lerp(0.0020f, 0.0045f, blobScale), MathEx.Lerp(0.0036f, 0.0155f, blobScale))
                            : (tier == 1
                                ? rng.Range(MathEx.Lerp(0.0012f, 0.0020f, blobScale), MathEx.Lerp(0.0020f, 0.0048f, blobScale))
                                : rng.Range(0.0006f, 0.0014f));

                        timeline.DebrisDrops.Add(new DebrisDropEvent(
                            launchTimeSec: launchTime,
                            floorHitTimeSec: hitTime,
                            launchPos: new Vec3(hitPoint.X, launchY, hitPoint.Z),
                            hitPos: dropHitPos,
                            hitSpeed: impactSpeedY,
                            pieceSize: dropSize,
                            isWaterDrop: true,
                            bounceIndex: 0,
                            scaleTier: tier,
                            seed: state.Simulation.Seed + i * 73 + 17));

                        // 高速・大粒の水滴着地時の2次しぶき跳ね返り（ポチャン…ピチャッ）
                        if (tier >= 1 && impactSpeedY > 2.4f && vn > 4.2f)
                        {
                            float secVy = impactSpeedY * rng.Range(0.18f, 0.30f);
                            float secAir = (2f * secVy) / waterDebrisG;
                            float secHitTime = hitTime + secAir;
                            if (secAir > 0.03f && secHitTime < maxSimHorizonSec - 0.05f)
                            {
                                Vec3 secPos = new Vec3(
                                    dropHitPos.X + vx * 0.25f * secAir,
                                    landY,
                                    dropHitPos.Z + vz * 0.25f * secAir);
                                timeline.DebrisDrops.Add(new DebrisDropEvent(
                                    launchTimeSec: hitTime,
                                    floorHitTimeSec: secHitTime,
                                    launchPos: dropHitPos,
                                    hitPos: secPos,
                                    hitSpeed: secVy,
                                    pieceSize: dropSize * 0.65f,
                                    isWaterDrop: true,
                                    bounceIndex: 1,
                                    scaleTier: 0,
                                    seed: state.Simulation.Seed + i * 197 + 43));
                            }
                        }
                    }
                }
                else if (timeline.PhysicalFractureSeverity > 0.001f && timeline.FracturedBodyIndex >= 0)
                {
                    // 実際に破壊応力を超えた脆性材側のみ破片化（普通ガラス＝大小の板状破片＋短い滑り停止、強化ガラス＝細かい粒状粉砕）
                    var fracDef = timeline.FracturedBodyIndex == 0 ? defA : defB;
                    var fracBody = timeline.FracturedBodyIndex == 0 ? state.BodyA : state.BodyB;
                    float fracIntensity = timeline.PhysicalFractureSeverity * (0.35f + 0.65f * state.Simulation.DebrisAmount);
                    bool isPlainGlass = fracDef.Id == MaterialId.Glass;
                    bool isTemperedGlass = fracDef.Id == MaterialId.TemperedGlass;

                    int pieceCount;
                    float restitutionBase;
                    if (isPlainGlass)
                    {
                        // 一般ガラス：粉々ではなく大〜中の板状破片を中心に数枚〜十数枚
                        pieceCount = MathEx.Clamp((int)Math.Round(MathEx.Lerp(4f, 12f, MathEx.Clamp01(fracIntensity * (0.65f + 0.35f * velScatter)))), 4, 14);
                        restitutionBase = 0.24f;
                    }
                    else if (isTemperedGlass)
                    {
                        // 強化ガラス：残留応力解放による細かいサイコロ状粒の大量粉砕
                        pieceCount = MathEx.Clamp((int)Math.Round(MathEx.Lerp(14f, 34f, MathEx.Clamp01(fracIntensity * (0.72f + 0.35f * velScatter)))), 12, 36);
                        restitutionBase = 0.36f;
                    }
                    else
                    {
                        pieceCount = MathEx.Clamp((int)Math.Round(MathEx.Lerp(4f, 20f, MathEx.Clamp01(fracIntensity * MathEx.Clamp(0.45f + fracDef.Brittleness * 0.65f, 0.35f, 1.15f) * (0.70f + 0.35f * velScatter)))), 3, 24);
                        restitutionBase = MathEx.Lerp(0.46f, 0.28f, fracDef.Brittleness);
                    }

                    float velHorizBoost = 0.45f + 0.55f * velScatter;
                    float velUpBoost = (float)Math.Sqrt(velScatter);
                    Vec3 halfBForDebris = GetHalfExtents(state.BodyB);
                    float fracEqSize = fracBody.GetEquivalentSize();
                    int maxDebrisSlidesOrRolls = isPlainGlass ? 4 : (isTemperedGlass ? 5 : 6);
                    int debrisSlideRollCount = 0;

                    for (int i = 0; i < pieceCount; i++)
                    {
                        bool isLarge;
                        int tier;
                        float pieceSize;
                        if (isPlainGlass)
                        {
                            isLarge = i < Math.Max(2, (pieceCount * 2) / 5);
                            tier = isLarge ? 2 : 1;
                            pieceSize = isLarge
                                ? rng.Range(0.045f, Math.Min(0.115f, Math.Max(0.055f, fracEqSize * 0.36f)))
                                : rng.Range(0.015f, Math.Min(0.044f, Math.Max(0.020f, fracEqSize * 0.15f)));
                        }
                        else if (isTemperedGlass)
                        {
                            isLarge = i < Math.Max(2, pieceCount / 8);
                            tier = isLarge ? 2 : 1;
                            pieceSize = isLarge
                                ? rng.Range(0.014f, 0.026f)
                                : rng.Range(0.0045f, 0.013f);
                        }
                        else
                        {
                            isLarge = i < Math.Max(2, pieceCount / 4);
                            tier = isLarge ? 2 : 1;
                            pieceSize = isLarge
                                ? rng.Range(0.036f, Math.Min(0.090f, Math.Max(0.042f, fracEqSize * 0.32f)))
                                : rng.Range(0.012f, Math.Min(0.038f, Math.Max(0.016f, fracEqSize * 0.15f)));
                        }

                        float angle = rng.Range(0f, (float)(Math.PI * 2.0));
                        float horizSpeed = isPlainGlass
                            ? rng.Range(0.45f, 1.75f) * velHorizBoost
                            : (isTemperedGlass ? rng.Range(0.75f, 2.65f) * velHorizBoost : rng.Range(0.55f, 2.25f) * velHorizBoost);
                        float upSpeed = isPlainGlass
                            ? rng.Range(0.08f, 0.62f) * (isLarge ? 0.70f : 1.05f) * velUpBoost
                            : (isTemperedGlass
                                ? rng.Range(0.22f, 1.35f) * velUpBoost
                                : rng.Range(0.18f, 1.32f) * (isLarge ? 0.82f : 1.12f) * velUpBoost);
                        float startHeight = Math.Max(pieceSize * 0.5f + 0.02f, hitPoint.Y * (isPlainGlass ? 0.48f : 0.55f));

                        float solidDebrisG = MathEx.Clamp(MathEx.Sanitize(fracBody.Gravity, Gravity), 0f, 50f);
                        if (solidDebrisG <= 0.05f) continue;

                        float disc = upSpeed * upSpeed + 2f * solidDebrisG * Math.Max(0.01f, startHeight - pieceSize * 0.5f);
                        float fallDur = (upSpeed + (float)Math.Sqrt(Math.Max(0f, disc))) / solidDebrisG;
                        float launchTime = tClosest + rng.Range(0.003f, isTemperedGlass ? 0.055f : 0.028f);
                        float hitTime = launchTime + fallDur;
                        float impactSpeedY = (float)Math.Sqrt(Math.Max(0.25f, disc));

                        Vec3 curPos = new Vec3(
                            hitPoint.X + (float)Math.Cos(angle) * horizSpeed * fallDur,
                            pieceSize * 0.5f,
                            hitPoint.Z + (float)Math.Sin(angle) * horizSpeed * fallDur);

                        float e = isPlainGlass
                            ? MathEx.Clamp(restitutionBase * rng.Range(0.72f, 1.18f), 0.16f, 0.30f)
                            : MathEx.Clamp(restitutionBase * rng.Range(0.82f, 1.15f), 0.22f, 0.50f);
                        int maxBounces = isPlainGlass
                            ? (isLarge ? rng.RangeInt(1, 3) : rng.RangeInt(2, 4))
                            : (isTemperedGlass ? rng.RangeInt(2, 5) : (isLarge ? rng.RangeInt(4, 7) : rng.RangeInt(3, 6)));
                        float curTime = hitTime;
                        float curVy = impactSpeedY;
                        float curHoriz = horizSpeed;
                        int actualBounces = 0;

                        for (int b = 0; b < maxBounces; b++)
                        {
                            if (curTime >= maxSimHorizonSec - 0.05f) break;
                            if (curVy < 0.14f && b > 0) break;

                            bool overBodyB = Math.Abs(curPos.X - state.BodyB.Position.X) <= halfBForDebris.X
                                          && Math.Abs(curPos.Z - state.BodyB.Position.Z) <= halfBForDebris.Z;
                            if (!floorEnabled && !overBodyB) break;

                            timeline.DebrisDrops.Add(new DebrisDropEvent(
                                launchTimeSec: b == 0 ? launchTime : curTime - (2f * curVy / solidDebrisG),
                                floorHitTimeSec: curTime,
                                launchPos: b == 0 ? new Vec3(hitPoint.X, startHeight, hitPoint.Z) : curPos,
                                hitPos: curPos,
                                hitSpeed: curVy,
                                pieceSize: pieceSize,
                                isWaterDrop: false,
                                bounceIndex: b,
                                scaleTier: tier,
                                seed: state.Simulation.Seed + i * 131 + b * 29 + 17));
                            actualBounces++;

                            curVy *= e;
                            curHoriz *= isPlainGlass ? 0.68f : 0.76f;
                            float bounceAirTime = (2f * curVy) / solidDebrisG;
                            if (bounceAirTime < 0.012f) break;
                            curTime += bounceAirTime;
                            curPos = new Vec3(
                                curPos.X + (float)Math.Cos(angle) * curHoriz * bounceAirTime,
                                pieceSize * 0.5f,
                                curPos.Z + (float)Math.Sin(angle) * curHoriz * bounceAirTime);
                        }

                        // 最終バウンド後：ガラス破片はごく短い滑り停止（0.05〜0.18秒、数片のみ）、他素材は短い転がり収束
                        bool eligibleForSlideOrRoll = actualBounces > 0
                            && curHoriz > 0.14f
                            && debrisSlideRollCount < maxDebrisSlidesOrRolls
                            && (!isPlainGlass || isLarge || i % 3 == 0)
                            && (floorEnabled || (Math.Abs(curPos.X - state.BodyB.Position.X) <= halfBForDebris.X && Math.Abs(curPos.Z - state.BodyB.Position.Z) <= halfBForDebris.Z));

                        if (eligibleForSlideOrRoll)
                        {
                            float rollDur;
                            bool rollableDebris;
                            if (isPlainGlass)
                            {
                                rollDur = MathEx.Clamp(rng.Range(0.05f, 0.18f) * (isLarge ? 1.0f : 0.78f), 0.05f, 0.18f);
                                rollableDebris = false;
                            }
                            else if (isTemperedGlass)
                            {
                                rollDur = rng.Range(0.045f, 0.13f);
                                rollableDebris = false;
                            }
                            else
                            {
                                float muShardRoll = MathEx.Lerp(0.24f, 0.48f, (fracBody.Roughness + state.BodyB.Roughness) * 0.5f);
                                rollDur = MathEx.Clamp(curHoriz / (muShardRoll * solidDebrisG), 0.10f, 0.65f);
                                rollableDebris = true;
                            }

                            if (curTime + rollDur < maxSimHorizonSec)
                            {
                                Vec3 dirH = new Vec3((float)Math.Cos(angle), 0f, (float)Math.Sin(angle));
                                timeline.BodyRolls.Add(new RollingEvent(
                                    startTimeSec: curTime,
                                    durationSec: rollDur,
                                    startPosition: curPos,
                                    endPosition: curPos + dirH * (0.5f * curHoriz * rollDur),
                                    initialSpeed: curHoriz,
                                    bodyRadius: pieceSize * 0.5f,
                                    pieceSize: pieceSize,
                                    isDebris: true,
                                    isRollableShape: rollableDebris,
                                    seed: state.Simulation.Seed + i * 313 + 71));
                                debrisSlideRollCount++;
                            }
                        }
                    }
                }
            }

            // 音声アクティビティ終端を全タイムラインイベントから算出
            float actEnd = wantImpact ? tClosest + 0.12f : tClosest;
            for (int i = 0; i < timeline.Impacts.Count; i++)
                actEnd = Math.Max(actEnd, timeline.Impacts[i].TimeSec + 0.12f);
            for (int i = 0; i < timeline.FloorImpacts.Count; i++)
                actEnd = Math.Max(actEnd, timeline.FloorImpacts[i].TimeSec + 0.15f);
            for (int i = 0; i < timeline.Frictions.Count; i++)
                actEnd = Math.Max(actEnd, timeline.Frictions[i].StartTimeSec + timeline.Frictions[i].DurationSec);
            for (int i = 0; i < timeline.BodyRolls.Count; i++)
                actEnd = Math.Max(actEnd, timeline.BodyRolls[i].StartTimeSec + timeline.BodyRolls[i].DurationSec);
            for (int i = 0; i < timeline.DebrisDrops.Count; i++)
                actEnd = Math.Max(actEnd, timeline.DebrisDrops[i].FloorHitTimeSec + (timeline.DebrisDrops[i].IsWaterDrop ? 0.12f : 0.22f));
            timeline.AudioActivityEndSec = actEnd;

            return timeline;
        }

        private static void EvaluatePhysicalFracture(
            PhysSESceneState state,
            MaterialDefinition defA,
            MaterialDefinition defB,
            float vn,
            out float severity,
            out int fracturedBodyIdx)
        {
            severity = 0f;
            fracturedBodyIdx = -1;

            bool canA = defA.CanBrittleFracture;
            bool canB = defB.CanBrittleFracture;
            if (!canA && !canB) return;

            float eA = defA.YoungsModulusGpa * MathEx.Lerp(0.45f, 1.35f, state.BodyA.Hardness);
            float eB = defB.YoungsModulusGpa * MathEx.Lerp(0.45f, 1.35f, state.BodyB.Hardness);
            float eEff = 1.0f / (1.0f / Math.Max(0.2f, eA) + 1.0f / Math.Max(0.2f, eB));

            float rhoEff = (defA.DensityKgM3 * defB.DensityKgM3) / Math.Max(100f, defA.DensityKgM3 + defB.DensityKgM3) * 2.0f;
            float stressMpa = 0.62f * (float)Math.Pow(Math.Max(0.5f, eEff), 0.75)
                                    * (float)Math.Pow(Math.Max(0.1f, rhoEff / 2500.0), 0.25)
                                    * (float)Math.Pow(Math.Max(0.1f, vn), 0.60);

            float ratioA = canA ? stressMpa / Math.Max(1f, defA.FractureStressThresholdMpa) : 0f;
            float ratioB = canB ? stressMpa / Math.Max(1f, defB.FractureStressThresholdMpa) : 0f;

            float bestRatio = Math.Max(ratioA, ratioB);
            if (bestRatio <= 1.0f) return;

            fracturedBodyIdx = ratioA >= ratioB ? 0 : 1;
            severity = MathEx.Clamp01(0.28f + 0.55f * (bestRatio - 1.0f));
        }

        private static void BuildBounceTrajectory(
            PhysSESceneState state,
            MaterialDefinition defA,
            MaterialDefinition defB,
            bool hasWater,
            bool wantImpact,
            bool wantFriction,
            float tHit,
            Vec3 pAatHit,
            Vec3 pBatHit,
            Vec3 hitNormal,
            Vec3 effVelA,
            Vec3 effVelB,
            Vec3 slideDir,
            float maxSimHorizonSec,
            SimulationTimeline timeline)
        {
            float simEnd = MathEx.Clamp(maxSimHorizonSec, 0.3f, 20.0f);
            const float dt = 0.005f;
            int totalSteps = Math.Max(20, (int)Math.Ceiling(simEnd / dt));

            Vec3 pA = state.BodyA.Position;
            Vec3 pB = state.BodyB.Position;
            float gA = GetBodyGravity(state.BodyA);
            float gB = GetBodyGravity(state.BodyB);
            Vec3 vA = state.BodyA.IsStatic ? Vec3.Zero : state.BodyA.Velocity;
            Vec3 vB = state.BodyB.IsStatic ? Vec3.Zero : state.BodyB.Velocity;

            // 静止かつ無重力で補完された場合のみ、初期フレームでAがBへ向かって進む初速整合
            if (!timeline.WillCollideNaturally && vA.Length < 0.05f && gA <= 0.01f && gB <= 0.01f && tHit > 1e-4f)
            {
                vA = state.BodyA.IsStatic ? Vec3.Zero : (pAatHit - state.BodyA.Position) / tHit;
                if (!state.BodyB.IsStatic)
                    vB = (pBatHit - state.BodyB.Position) / tHit;
            }
            else if (timeline.WillCollideNaturally && tHit <= dt * 1.1f)
            {
                pA = pAatHit;
                if (!state.BodyB.IsStatic) pB = pBatHit;
                vA = state.BodyA.IsStatic ? Vec3.Zero : effVelA;
                vB = state.BodyB.IsStatic ? Vec3.Zero : effVelB;
            }

            float eqSizeA = state.BodyA.GetEquivalentSize();
            float eqSizeB = state.BodyB.GetEquivalentSize();
            float massA = Math.Max(1e-5f, defA.DensityKgM3 * (float)Math.Pow(Math.Max(0.001f, eqSizeA), 3));
            float massB = Math.Max(1e-5f, defB.DensityKgM3 * (float)Math.Pow(Math.Max(0.001f, eqSizeB), 3));
            float restitution = MathEx.Clamp((defA.Restitution + defB.Restitution) * 0.5f * MathEx.Lerp(0.85f, 1.12f, (state.BodyA.Hardness + state.BodyB.Hardness) * 0.5f), 0.22f, 0.76f);

            bool floorEnabled = state.Room.EnableFloor;
            MaterialDefinition defFloor = MaterialLibrary.Get(state.Room.FloorMaterial);
            float floorRestitution = MathEx.Clamp(
                (defA.Restitution + defFloor.Restitution) * 0.5f
                * MathEx.Lerp(0.85f, 1.12f, (state.BodyA.Hardness + state.Room.FloorHardness) * 0.5f),
                0.20f, 0.76f);
            Vec3 halfAEval = GetHalfExtents(state.BodyA);
            Vec3 halfBEval = GetHalfExtents(state.BodyB);
            float floorHalfYA = halfAEval.Y;
            float floorY = Math.Min(state.BodyA.Position.Y, floorHalfYA);
            float floorHalfYB = halfBEval.Y;
            float floorYB = Math.Min(state.BodyB.Position.Y, floorHalfYB);
            bool isRollableA = state.BodyA.Shape == ShapeKind.Sphere || state.BodyA.Shape == ShapeKind.Cylinder;

            // 転がり摩擦係数（球/円柱は長時間コロコロ転がり、箱/板は減速してピタッと止まる）
            float muFloorDecel = isRollableA
                ? MathEx.Lerp(0.042f, 0.135f, MathEx.Clamp01((state.BodyA.Roughness + state.Room.FloorRoughness) * 0.5f + (state.Room.FloorUnevenness + state.BodyA.Unevenness * 0.65f) * 0.35f))
                  * MathEx.Lerp(1.22f, 0.78f, (state.BodyA.Hardness + state.Room.FloorHardness) * 0.5f)
                  * (state.BodyA.Shape == ShapeKind.Cylinder ? 1.35f : 1.0f)
                : MathEx.Lerp(0.30f, 0.56f, (state.BodyA.Roughness + state.Room.FloorRoughness) * 0.5f);

            bool bouncedOnce = false;
            int abImpactCount = 1;
            float lastAbImpactTime = tHit;
            int floorBounceCount = 0;
            float lastFloorImpactTime = -1f;
            bool isRollingOnFloor = false;
            float rollStartTime = -1f;
            Vec3 rollStartPos = Vec3.Zero;
            float rollInitSpeed = 0f;
            int settledSteps = 0;

            int recordStride = Math.Max(1, totalSteps / 320);
            timeline.TrajectorySamples.Add(new TrajectorySample(0f, pA, pB));

            FrictionEvent fr = timeline.Frictions.Count > 0 ? timeline.Frictions[0] : default;

            for (int step = 1; step <= totalSteps; step++)
            {
                float t = step * dt;

                if (wantFriction && timeline.Frictions.Count > 0)
                {
                    if (t < fr.StartTimeSec)
                    {
                        float u = MathEx.Clamp01(t / Math.Max(0.01f, fr.StartTimeSec));
                        pA = Vec3.Lerp(state.BodyA.Position, pAatHit, u);
                    }
                    else
                    {
                        float uSlide = MathEx.Clamp01((t - fr.StartTimeSec) / Math.Max(0.05f, fr.DurationSec));
                        float eased = 1f - (1f - uSlide) * (1f - uSlide);
                        Vec3 targetCenter = pAatHit + (fr.EndPosition - fr.StartPosition);
                        pA = Vec3.Lerp(pAatHit, targetCenter, eased);
                    }

                    // 摩擦中でもBに貫通しないよう表面上へ押し戻す
                    EvaluateShapeContact(pA, state.BodyA.Shape, halfAEval, pB, state.BodyB.Shape, halfBEval, hitNormal, out float sepF, out Vec3 nF);
                    if (sepF < 0f && !state.BodyA.IsStatic)
                        pA += nF * (-sepF + 0.001f);

                    if (t > fr.StartTimeSec + fr.DurationSec + 0.15f)
                        settledSteps++;
                }
                else if (t < tHit && !bouncedOnce && timeline.WillCollideNaturally)
                {
                    if (!state.BodyA.IsStatic)
                    {
                        vA += new Vec3(0f, -gA, 0f) * dt;
                        pA += vA * dt;
                        if (floorEnabled && pA.Y < floorY)
                        {
                            pA = new Vec3(pA.X, floorY, pA.Z);
                            if (vA.Y < 0f) vA = new Vec3(vA.X, 0f, vA.Z);
                        }
                    }
                    if (!state.BodyB.IsStatic)
                    {
                        vB += new Vec3(0f, -gB, 0f) * dt;
                        pB += vB * dt;
                        if (floorEnabled && pB.Y < floorYB)
                        {
                            pB = new Vec3(pB.X, floorYB, pB.Z);
                            if (vB.Y < 0f) vB = new Vec3(vB.X, 0f, vB.Z);
                        }
                    }
                }
                else
                {
                    if (!bouncedOnce)
                    {
                        bouncedOnce = true;
                        if (timeline.WillCollideNaturally)
                        {
                            pA = pAatHit;
                            if (!state.BodyB.IsStatic) pB = pBatHit;
                            vA = state.BodyA.IsStatic ? Vec3.Zero : effVelA;
                            vB = state.BodyB.IsStatic ? Vec3.Zero : effVelB;

                            if (defA.IsLiquid)
                            {
                                // 水滴・水塊自体が物体Bへ落ちた場合：接触面へ広がり飛沫となる
                                vA = Vec3.Zero;
                            }
                            else if (hasWater)
                            {
                                // 固体が水面接触：反発せず速度を大きく減衰して水中へ進む
                                vA *= 0.25f;
                                if (!state.BodyB.IsStatic) vB *= 0.25f;
                            }
                            else
                            {
                                ApplyBounceImpulse(ref vA, ref vB, state.BodyA.IsStatic, state.BodyB.IsStatic, massA, massB, hitNormal, restitution);
                            }
                        }
                    }

                    // 衝突後の重力・空気/水中抵抗積分（物体A/Bそれぞれの重力設定を使用）
                    if (!state.BodyA.IsStatic)
                    {
                        if (defA.IsLiquid && timeline.WillCollideNaturally)
                        {
                            vA = Vec3.Zero;
                        }
                        else if (hasWater && timeline.WillCollideNaturally)
                        {
                            vA += new Vec3(0f, -gA * 0.35f, 0f) * dt;
                            vA *= (float)Math.Exp(-6.5f * dt);
                            pA += vA * dt;
                        }
                        else
                        {
                            if (!isRollingOnFloor || gA <= 0.01f)
                            {
                                isRollingOnFloor = false;
                                vA += new Vec3(0f, -gA, 0f) * dt;
                                vA *= (float)Math.Exp(-0.12f * dt);
                            }
                            else
                            {
                                float vh = (float)Math.Sqrt(vA.X * vA.X + vA.Z * vA.Z);
                                float nextVh = Math.Max(0f, vh - muFloorDecel * gA * dt);
                                if (nextVh <= 0.025f || vh <= 1e-5f)
                                {
                                    if (rollStartTime >= 0f && (t - rollStartTime) >= 0.04f)
                                    {
                                        timeline.BodyRolls.Add(new RollingEvent(
                                            startTimeSec: rollStartTime,
                                            durationSec: t - rollStartTime,
                                            startPosition: rollStartPos,
                                            endPosition: pA,
                                            initialSpeed: rollInitSpeed,
                                            bodyRadius: floorHalfYA,
                                            pieceSize: eqSizeA,
                                            isDebris: false,
                                            isRollableShape: isRollableA,
                                            seed: state.Simulation.Seed + 709));
                                    }
                                    isRollingOnFloor = false;
                                    rollStartTime = -1f;
                                    vA = Vec3.Zero;
                                }
                                else
                                {
                                    float ratio = nextVh / vh;
                                    vA = new Vec3(vA.X * ratio, 0f, vA.Z * ratio);
                                }
                            }
                            pA += vA * dt;
                        }
                    }

                    if (!state.BodyB.IsStatic)
                    {
                        vB += new Vec3(0f, -gB, 0f) * dt;
                        vB *= (float)Math.Exp(-0.16f * dt);
                        pB += vB * dt;
                    }

                    // Bとの再接触（すり抜け完全防止・再バウンド＆再衝突音記録）
                    if (!hasWater)
                    {
                        EvaluateShapeContact(pA, state.BodyA.Shape, halfAEval, pB, state.BodyB.Shape, halfBEval, hitNormal, out float sep, out Vec3 nCur);
                        if (sep < 0f)
                        {
                            float vnClosing = -Vec3.Dot(vA - vB, nCur);
                            float vtNow = ((vA - vB) - nCur * Vec3.Dot(vA - vB, nCur)).Length;
                            Vec3 bouncePos = pA - nCur * floorHalfYA;

                            if (state.BodyB.IsStatic && !state.BodyA.IsStatic)
                            {
                                pA += nCur * (-sep + 0.0015f);
                                ApplyBounceImpulse(ref vA, ref vB, false, true, massA, massB, nCur, restitution * 0.85f);
                            }
                            else if (!state.BodyA.IsStatic && !state.BodyB.IsStatic)
                            {
                                float invSum = 1f / massA + 1f / massB;
                                pA += nCur * ((-sep + 0.0015f) * ((1f / massA) / invSum));
                                pB -= nCur * ((-sep + 0.0015f) * ((1f / massB) / invSum));
                                ApplyBounceImpulse(ref vA, ref vB, false, false, massA, massB, nCur, restitution * 0.85f);
                            }

                            if (wantImpact && vnClosing >= 0.16f && (t - lastAbImpactTime) >= 0.025f && abImpactCount < 6)
                            {
                                timeline.Impacts.Add(new ImpactEvent(
                                    timeSec: t,
                                    position: bouncePos,
                                    normal: nCur,
                                    normalSpeed: vnClosing,
                                    tangentialSpeed: vtNow,
                                    impulseScale: 0.92f));
                                lastAbImpactTime = t;
                                abImpactCount++;
                            }
                        }

                        // 床面反発＆転がり（床 ON の場合のみ y=0 面に反応し、独立した床素材で床音を発生）
                        if (floorEnabled)
                        {
                            if (!state.BodyA.IsStatic && pA.Y <= floorY)
                            {
                                pA = new Vec3(pA.X, floorY, pA.Z);
                                if (!isRollingOnFloor && vA.Y < 0f)
                                {
                                    float hitVy = -vA.Y;
                                    float horizNow = (float)Math.Sqrt(vA.X * vA.X + vA.Z * vA.Z);
                                    float eFloor = MathEx.Clamp(floorRestitution * 0.84f, 0.18f, 0.72f);
                                    float newVy = hitVy * eFloor;
                                    float horizKeep = isRollableA ? 0.88f : 0.72f;

                                    if (wantImpact && hitVy >= 0.14f && (t - lastFloorImpactTime) >= 0.024f && floorBounceCount < 10)
                                    {
                                        timeline.FloorImpacts.Add(new ImpactEvent(
                                            timeSec: t,
                                            position: new Vec3(pA.X, 0f, pA.Z),
                                            normal: Vec3.UnitY,
                                            normalSpeed: hitVy,
                                            tangentialSpeed: horizNow,
                                            impulseScale: 1.0f));
                                        lastFloorImpactTime = t;
                                        floorBounceCount++;
                                    }

                                    if (newVy >= 0.14f && floorBounceCount < 10)
                                    {
                                        vA = new Vec3(vA.X * horizKeep, newVy, vA.Z * horizKeep);
                                    }
                                    else
                                    {
                                        vA = new Vec3(vA.X * horizKeep, 0f, vA.Z * horizKeep);
                                        float vStart = (float)Math.Sqrt(vA.X * vA.X + vA.Z * vA.Z);
                                        if (vStart >= 0.07f && gA > 0.01f && (isRollableA || wantFriction))
                                        {
                                            isRollingOnFloor = true;
                                            rollStartTime = t;
                                            rollStartPos = pA;
                                            rollInitSpeed = vStart;
                                        }
                                        else
                                        {
                                            vA = Vec3.Zero;
                                        }
                                    }
                                }
                            }

                            if (!state.BodyB.IsStatic && pB.Y <= floorYB)
                            {
                                pB = new Vec3(pB.X, floorYB, pB.Z);
                                if (vB.Y < 0f)
                                {
                                    float newVy = -vB.Y * restitution * 0.78f;
                                    if (Math.Abs(newVy) < 0.12f) newVy = 0f;
                                    vB = new Vec3(vB.X * 0.84f, newVy, vB.Z * 0.84f);
                                }
                            }
                        }

                        bool atFloorOrFallen = gA <= 0.01f
                            ? true
                            : (floorEnabled
                                ? (pA.Y <= floorY + 0.004f && !isRollingOnFloor)
                                : (pA.Y < -8.0f));
                        if (vA.SqrLength < 1e-4f && (state.BodyB.IsStatic || vB.SqrLength < 1e-4f) && atFloorOrFallen)
                            settledSteps++;
                        else
                            settledSteps = 0;
                    }
                    else
                    {
                        float settleBottomY = Math.Max(-0.35f, state.BodyB.Position.Y - state.BodyB.WaterDepth);
                        if (!state.BodyA.IsStatic && pA.Y < settleBottomY)
                        {
                            pA = new Vec3(pA.X, settleBottomY, pA.Z);
                            vA = Vec3.Zero;
                        }
                        if (vA.SqrLength < 1e-4f && t > tHit + 0.5f)
                            settledSteps++;
                    }
                }

                if (step % recordStride == 0 || step == totalSteps || settledSteps == 30)
                {
                    timeline.TrajectorySamples.Add(new TrajectorySample(t, pA, pB));
                }

                if (settledSteps >= 30 && t >= Math.Min(simEnd, tHit + 0.35f))
                {
                    // 最終未記録の転がりがあれば確定
                    if (isRollingOnFloor && rollStartTime >= 0f && (t - rollStartTime) >= 0.04f)
                    {
                        timeline.BodyRolls.Add(new RollingEvent(
                            startTimeSec: rollStartTime,
                            durationSec: t - rollStartTime,
                            startPosition: rollStartPos,
                            endPosition: pA,
                            initialSpeed: rollInitSpeed,
                            bodyRadius: floorHalfYA,
                            pieceSize: state.BodyA.Size,
                            isDebris: false,
                            isRollableShape: isRollableA,
                            seed: state.Simulation.Seed + 709));
                    }
                    break;
                }
            }

            if (isRollingOnFloor && rollStartTime >= 0f && (simEnd - rollStartTime) >= 0.04f)
            {
                timeline.BodyRolls.Add(new RollingEvent(
                    startTimeSec: rollStartTime,
                    durationSec: simEnd - rollStartTime,
                    startPosition: rollStartPos,
                    endPosition: pA,
                    initialSpeed: rollInitSpeed,
                    bodyRadius: floorHalfYA,
                    pieceSize: state.BodyA.Size,
                    isDebris: false,
                    isRollableShape: isRollableA,
                    seed: state.Simulation.Seed + 709));
            }
        }

        private static void ApplyBounceImpulse(
            ref Vec3 vA,
            ref Vec3 vB,
            bool staticA,
            bool staticB,
            float massA,
            float massB,
            Vec3 normalBtoA,
            float restitution)
        {
            Vec3 rel = vA - vB;
            float vn = Vec3.Dot(rel, normalBtoA);
            if (vn >= 0f)
            {
                // 既に離れる方向でも視覚的跳ね返り速度が極端に小さければわずかに離す
                if (vn < 0.05f && !staticA)
                    vA += normalBtoA * 0.25f;
                return;
            }

            float invA = staticA ? 0f : 1f / massA;
            float invB = staticB ? 0f : 1f / massB;
            float invSum = invA + invB;
            if (invSum < 1e-8f) return;

            float j = -(1f + restitution) * vn / invSum;
            Vec3 tangent = rel - normalBtoA * vn;
            Vec3 tDir = tangent.Length > 1e-4f ? tangent.Normalized : Vec3.Zero;
            float jt = Math.Min(tangent.Length / invSum * 0.35f, j * 0.22f);

            if (!staticA)
                vA += normalBtoA * (j * invA) - tDir * (jt * invA);
            if (!staticB)
                vB -= normalBtoA * (j * invB) - tDir * (jt * invB);
        }

        public static Vec3 GetHalfExtents(BodyParams body)
        {
            if (body == null) return new Vec3(0.125f, 0.125f, 0.125f);
            return GetHalfExtents(body.Shape, body.GetAxisSizeX(), body.GetAxisSizeY(), body.GetAxisSizeZ(), body.HasExplicitAxisSizeY);
        }

        public static Vec3 GetHalfExtents(ShapeKind shape, float size)
        {
            return GetHalfExtents(shape, size, size, size, explicitY: false);
        }

        public static Vec3 GetHalfExtents(ShapeKind shape, float sizeX, float sizeY, float sizeZ, bool explicitY = true)
        {
            float sx = MathEx.Clamp(sizeX, 0.001f, 3.0f);
            float sy = MathEx.Clamp(sizeY, 0.001f, 3.0f);
            float sz = MathEx.Clamp(sizeZ, 0.001f, 3.0f);
            float plateHalfY = sy >= 0.10f ? sy * 0.08f : (sy >= 0.01f ? Math.Max(0.008f, sy * 0.08f) : Math.Max(0.0005f, sy * 0.08f));
            float waterHalfY = explicitY ? MathEx.Clamp(sy * 0.50f, 0.0005f, 1.50f) : 0.03f;
            return shape switch
            {
                ShapeKind.Plate => new Vec3(sx * 0.70f, plateHalfY, sz * 0.70f),
                ShapeKind.WaterPool => new Vec3(sx * 0.90f, waterHalfY, sz * 0.90f),
                ShapeKind.Cylinder => new Vec3(sx * 0.50f, sy * 0.65f, sz * 0.50f),
                _ => new Vec3(sx * 0.50f, sy * 0.50f, sz * 0.50f)
            };
        }

        private static Vec3 ComputeSurfaceContactPoint(Vec3 centerB, ShapeKind shapeB, Vec3 hB, ShapeKind shapeA, Vec3 hA, Vec3 dirFromB)
        {
            Vec3 dir = dirFromB.Length > 1e-4f ? dirFromB.Normalized : Vec3.UnitY;
            float dist = shapeB == ShapeKind.Sphere
                ? GetEllipsoidRadiusAlong(hB, dir) + (shapeA == ShapeKind.Sphere ? GetEllipsoidRadiusAlong(hA, dir) : MaxAxisExtent(hA, dir))
                : MaxAxisExtent(hB, dir) + (shapeA == ShapeKind.Sphere ? GetEllipsoidRadiusAlong(hA, dir) : MaxAxisExtent(hA, dir));
            return centerB + dir * dist;
        }

        private static float GetEllipsoidRadiusAlong(Vec3 half, Vec3 unitDir)
        {
            if (Math.Abs(half.X - half.Y) < 1e-5f && Math.Abs(half.X - half.Z) < 1e-5f)
                return half.X;
            double ix = unitDir.X / Math.Max(0.0004f, half.X);
            double iy = unitDir.Y / Math.Max(0.0004f, half.Y);
            double iz = unitDir.Z / Math.Max(0.0004f, half.Z);
            double denom = ix * ix + iy * iy + iz * iz;
            return denom > 1e-9 ? (float)(1.0 / Math.Sqrt(denom)) : half.X;
        }

        private static float MaxAxisExtent(Vec3 half, Vec3 dir)
        {
            return Math.Abs(dir.X) * half.X + Math.Abs(dir.Y) * half.Y + Math.Abs(dir.Z) * half.Z;
        }

        public static void EvaluateShapeContact(
            Vec3 posA, ShapeKind shapeA, float sizeA,
            Vec3 posB, ShapeKind shapeB, float sizeB,
            Vec3 fallbackNormalBtoA,
            out float separation,
            out Vec3 normalBtoA)
        {
            EvaluateShapeContact(
                posA, shapeA, GetHalfExtents(shapeA, sizeA),
                posB, shapeB, GetHalfExtents(shapeB, sizeB),
                fallbackNormalBtoA, out separation, out normalBtoA);
        }

        public static void EvaluateShapeContact(
            Vec3 posA, ShapeKind shapeA, Vec3 hA,
            Vec3 posB, ShapeKind shapeB, Vec3 hB,
            Vec3 fallbackNormalBtoA,
            out float separation,
            out Vec3 normalBtoA)
        {
            if (shapeA == ShapeKind.Sphere && shapeB == ShapeKind.Sphere)
            {
                Vec3 d = posA - posB;
                float dist = d.Length;
                Vec3 dir = dist > 1e-5f ? (d / dist) : (fallbackNormalBtoA.Length > 1e-5f ? fallbackNormalBtoA.Normalized : Vec3.UnitY);
                float rSum = GetEllipsoidRadiusAlong(hA, dir) + GetEllipsoidRadiusAlong(hB, dir);
                separation = dist - rSum;
                normalBtoA = dir;
                return;
            }

            if (shapeA == ShapeKind.Sphere || shapeB == ShapeKind.Sphere)
            {
                bool aIsSphere = shapeA == ShapeKind.Sphere;
                Vec3 sPos = aIsSphere ? posA : posB;
                Vec3 sHalf = aIsSphere ? hA : hB;
                Vec3 bPos = aIsSphere ? posB : posA;
                Vec3 bHalf = aIsSphere ? hB : hA;

                Vec3 rel = sPos - bPos;
                Vec3 clamped = new Vec3(
                    MathEx.Clamp(rel.X, -bHalf.X, bHalf.X),
                    MathEx.Clamp(rel.Y, -bHalf.Y, bHalf.Y),
                    MathEx.Clamp(rel.Z, -bHalf.Z, bHalf.Z));
                Vec3 diff = rel - clamped;
                float dist = diff.Length;

                Vec3 nBoxToSphere;
                if (dist > 1e-5f)
                {
                    Vec3 unitD = diff / dist;
                    separation = dist - GetEllipsoidRadiusAlong(sHalf, unitD);
                    nBoxToSphere = unitD;
                }
                else
                {
                    // 球中心が箱内部に入った場合は最短脱出面を外向き法線にする
                    float dx = bHalf.X - Math.Abs(rel.X);
                    float dy = bHalf.Y - Math.Abs(rel.Y);
                    float dz = bHalf.Z - Math.Abs(rel.Z);
                    if (dx <= dy && dx <= dz)
                    {
                        separation = -(dx + sHalf.X);
                        nBoxToSphere = new Vec3(rel.X >= 0f ? 1f : -1f, 0f, 0f);
                    }
                    else if (dy <= dz)
                    {
                        separation = -(dy + sHalf.Y);
                        nBoxToSphere = new Vec3(0f, rel.Y >= 0f ? 1f : -1f, 0f);
                    }
                    else
                    {
                        separation = -(dz + sHalf.Z);
                        nBoxToSphere = new Vec3(0f, 0f, rel.Z >= 0f ? 1f : -1f);
                    }
                }

                normalBtoA = aIsSphere ? nBoxToSphere : -nBoxToSphere;
                return;
            }

            // AABB vs AABB
            Vec3 delta = posA - posB;
            float ox = (hA.X + hB.X) - Math.Abs(delta.X);
            float oy = (hA.Y + hB.Y) - Math.Abs(delta.Y);
            float oz = (hA.Z + hB.Z) - Math.Abs(delta.Z);

            if (ox > 0f && oy > 0f && oz > 0f)
            {
                if (ox <= oy && ox <= oz)
                {
                    separation = -ox;
                    normalBtoA = new Vec3(delta.X >= 0f ? 1f : -1f, 0f, 0f);
                }
                else if (oy <= oz)
                {
                    separation = -oy;
                    normalBtoA = new Vec3(0f, delta.Y >= 0f ? 1f : -1f, 0f);
                }
                else
                {
                    separation = -oz;
                    normalBtoA = new Vec3(0f, 0f, delta.Z >= 0f ? 1f : -1f);
                }
            }
            else
            {
                float gx = Math.Max(0f, -ox);
                float gy = Math.Max(0f, -oy);
                float gz = Math.Max(0f, -oz);
                separation = (float)Math.Sqrt(gx * gx + gy * gy + gz * gz);
                normalBtoA = delta.Length > 1e-5f ? delta.Normalized : fallbackNormalBtoA;
            }
        }
    }
}
