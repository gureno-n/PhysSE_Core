using System;

namespace PhysSE.Core
{
    /// <summary>
    /// 統一流体物理音響シミュレータ (FluidAcousticsSimulator) へのファサード。
    /// 単一の水素材（MaterialId.Water）に対し、物理的役割（プール／液塊受容側か、固体面へ衝突する液滴・水塊か）のみを判定し、
    /// サイズに依存しない同一の流体音響ソルバへ連続的に入力する。
    /// </summary>
    public static class WaterSynthesizer
    {
        /// <summary>
        /// 互換用ヘルパ：水素材が小形水滴相当か（可視化・旧参照互換用）。音響モデルの分岐には使用しない。
        /// </summary>
        public static bool IsSmallWaterDroplet(BodyParams body)
        {
            if (body == null) return false;
            var def = MaterialLibrary.Get(body.Material);
            return def.IsLiquid && body.Shape != ShapeKind.WaterPool && body.GetEquivalentSize() <= 0.085f;
        }

        /// <summary>
        /// 水側が「受容流体プール／水体（他の物体や水滴が飛び込む側）」として振る舞うかを物理配置から判定する。
        /// </summary>
        public static bool IsPoolRole(BodyParams waterBody, BodyParams partnerBody)
        {
            if (waterBody == null) return false;
            var waterDef = MaterialLibrary.Get(waterBody.Material);
            if (!waterDef.IsLiquid) return false;

            if (waterBody.Shape == ShapeKind.WaterPool) return true;
            if (waterBody.IsStatic) return true;
            if (partnerBody == null) return false;

            var partnerDef = MaterialLibrary.Get(partnerBody.Material);
            if (partnerDef.IsLiquid)
            {
                if (partnerBody.Shape == ShapeKind.WaterPool || partnerBody.IsStatic) return false;
                return waterBody.GetEquivalentSize() >= partnerBody.GetEquivalentSize();
            }

            // 固体が動いており、水塊が十分大きければ「固体が水へ飛び込む」とみなす
            return !partnerBody.IsStatic && waterBody.GetEquivalentSize() >= partnerBody.GetEquivalentSize() * 1.4f;
        }

        /// <summary>
        /// 水体（プール・薄い水膜）の実効水深 (m) を算出する。1mm (0.001m)〜3.0m まで WaterDepth と Resonance の双方を反映する。
        /// </summary>
        public static float ComputeEffectiveWaterDepthM(BodyParams waterBody)
        {
            if (waterBody == null) return 0.25f;
            float baseDepth = MathEx.Clamp(waterBody.WaterDepth, 0.001f, 3.0f);
            float resMod = MathEx.Lerp(0.75f, 1.35f, MathEx.Clamp01(waterBody.Resonance));
            return MathEx.Clamp(baseDepth * resMod, 0.001f, 3.0f);
        }

        public static void SynthesizeWaterImpact(
            float[] buffer,
            int sampleRate,
            ImpactEvent ev,
            BodyParams bodyA,
            BodyParams bodyB,
            float splashAmount,
            int seed)
        {
            SynthesizeWaterImpact(buffer, sampleRate, ev, bodyA, bodyB, splashAmount, seed, 0f, 0f);
        }

        public static void SynthesizeWaterImpact(
            float[] buffer,
            int sampleRate,
            ImpactEvent ev,
            BodyParams bodyA,
            BodyParams bodyB,
            float splashAmount,
            int seed,
            float resonanceSuppression,
            float bubbleToneSuppression)
        {
            var defA = MaterialLibrary.Get(bodyA.Material);
            var defB = MaterialLibrary.Get(bodyB.Material);
            if (!defA.IsLiquid && !defB.IsLiquid) return;

            if (defA.IsLiquid && defB.IsLiquid)
            {
                bool aIsPool = IsPoolRole(bodyA, bodyB) && !IsPoolRole(bodyB, bodyA);
                BodyParams impactor = aIsPool ? bodyB : (IsPoolRole(bodyB, bodyA) ? bodyA : (bodyA.GetEquivalentSize() <= bodyB.GetEquivalentSize() ? bodyA : bodyB));
                BodyParams target = ReferenceEquals(impactor, bodyA) ? bodyB : bodyA;
                bool bothPool = bodyA.Shape == ShapeKind.WaterPool && bodyB.Shape == ShapeKind.WaterPool;
                float waterDepthM = bothPool
                    ? Math.Max(ComputeEffectiveWaterDepthM(bodyA), ComputeEffectiveWaterDepthM(bodyB))
                    : ComputeEffectiveWaterDepthM(target);
                FluidAcousticsSimulator.SimulateUnifiedFluidImpact(buffer, sampleRate, ev, impactor, target, splashAmount, waterDepthM, seed, resonanceSuppression, bubbleToneSuppression);
                return;
            }

            BodyParams liquidBody = defA.IsLiquid ? bodyA : bodyB;
            BodyParams solidBody = defA.IsLiquid ? bodyB : bodyA;

            if (IsPoolRole(liquidBody, solidBody))
            {
                float waterDepthM = ComputeEffectiveWaterDepthM(liquidBody);
                FluidAcousticsSimulator.SimulateUnifiedFluidImpact(buffer, sampleRate, ev, solidBody, liquidBody, splashAmount, waterDepthM, seed, resonanceSuppression, bubbleToneSuppression);
            }
            else
            {
                FluidAcousticsSimulator.SimulateLiquidOnSolid(buffer, sampleRate, ev, liquidBody, solidBody, splashAmount, seed, resonanceSuppression, bubbleToneSuppression);
            }
        }

        public static void SynthesizeWaterDropHit(float[] buffer, int sampleRate, DebrisDropEvent drop, bool landingOnWater = true)
        {
            FluidAcousticsSimulator.SynthesizeMiniDropReimpact(buffer, sampleRate, drop, landingOnWater, 0f, 0f);
        }

        public static void SynthesizeWaterDropHit(
            float[] buffer,
            int sampleRate,
            DebrisDropEvent drop,
            bool landingOnWater,
            float resonanceSuppression,
            float bubbleToneSuppression)
        {
            FluidAcousticsSimulator.SynthesizeMiniDropReimpact(buffer, sampleRate, drop, landingOnWater, resonanceSuppression, bubbleToneSuppression);
        }
    }
}
