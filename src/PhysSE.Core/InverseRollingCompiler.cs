using System;
namespace PhysSE.Core
{
    internal static class InverseRollingCompiler
    {
        internal static void CompileRolling(InverseSceneSpec spec, CompiledInversePlan plan)
        {
            foreach (var rl in spec.Rolling)
            {
                if (rl.InitialSpeedMs <= 1e-4f && rl.SpinTiltRad <= 1e-4f) continue;
                var moving = plan.PartsById[rl.MovingPartId];
                var surface = !string.IsNullOrEmpty(rl.SurfacePartId) ? plan.PartsById[rl.SurfacePartId]
                    : InverseImpactCompiler.ResolveFloorTarget(spec, plan, moving.Spec.PositionM);
                Vec3 dir = new Vec3(rl.TravelDirection.X, 0f, rl.TravelDirection.Z);
                dir = dir.Length > 1e-4f ? dir.Normalized : new Vec3(1f, 0f, 0f);
                float topY = !string.IsNullOrEmpty(rl.SurfacePartId) ? surface.Spec.PositionM.Y + surface.Spec.DimensionsM.Y * 0.5f : 0f;
                Vec3 startPos = new Vec3(moving.Spec.PositionM.X, topY, moving.Spec.PositionM.Z);
                AddRollingMotion(plan, moving, surface, rl.StartTimeSec, rl.InitialSpeedMs, dir, startPos,
                    rl.GravityMps2, rl.SurfaceSlopeDeg, rl.MaxDurationSec, rl.SpinTiltRad);
            }
        }
        internal static void AddRollingMotion(CompiledInversePlan plan, DerivedPartPhysics moving, DerivedPartPhysics surface,
            float startTimeSec, float initialSpeedMs, Vec3 dir, Vec3 startPos, float gravityMps2, float slopeDeg,
            float maxDurationSec, float spinTiltRad)
        {
            if (moving.MaterialDef.IsLiquid || surface.MaterialDef.IsLiquid)
            {
                InverseImpactCompiler.AddDiagnosticOnce(plan, "Rolling skipped for liquid material pair.");
                return;
            }
            float minDim = InverseImpactCompiler.MinDimension(moving), maxDim = InverseImpactCompiler.MaxDimension(moving);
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
                float endSpeed = MathEx.Clamp(initialSpeedMs - decel * dur, 0f, 18f);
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
                    InverseImpactCompiler.AddFreeImpact(plan, tPrec, moving, surface, 0.38f * moving.MassKg, vPrec, pos, 0f, 0.06f);
                    dtPrec *= 0.85f;
                    vPrec *= 0.90f;
                    if (dtPrec < 0.0040f || vPrec < 0.07f) break;
                }
                InverseImpactCompiler.AddFreeImpact(plan, tPrec + 0.012f, moving, surface, 0.55f * moving.MassKg, 0.18f, rollEndPos, 0f, 0.06f);
            }
        }
        internal static void PopulateFractureDebris(InverseFreeImpactSpec fi, DeterministicRng rng,
            InverseFractureEvent fracture, DerivedPartPhysics fracPart, float severity, float g,
            float vNormal, float t0, Vec3 hitPos)
        {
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
        }
    }
}
