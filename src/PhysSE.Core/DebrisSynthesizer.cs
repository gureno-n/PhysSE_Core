using System;

namespace PhysSE.Core
{
    /// <summary>
    /// 純サイン波を完全廃止した Source-Filter 物理モデルによる破片・破壊音シンセサイザ。
    /// 1) 脆性クラック伝播  2) 微細粉ポアソンクラウド  3) Source-Filter バンドパス共振バンクによる減衰バウンス＋転がり収束
    /// </summary>
    public static class DebrisSynthesizer
    {
        private struct DebrisBiquad
        {
            private float _b0, _b1, _b2, _a1, _a2;
            private float _z1, _z2;

            public void SetBandPass(float freqHz, float q, int sampleRate)
            {
                freqHz = MathEx.Clamp(freqHz, 60f, sampleRate * 0.44f);
                float w0 = (float)(2.0 * Math.PI * freqHz / sampleRate);
                float cosW = (float)Math.Cos(w0);
                float alpha = (float)Math.Sin(w0) / (2.0f * Math.Max(0.6f, q));
                float a0 = 1.0f + alpha;

                _b0 = alpha / a0;
                _b1 = 0f;
                _b2 = -alpha / a0;
                _a1 = (-2.0f * cosW) / a0;
                _a2 = (1.0f - alpha) / a0;
                _z1 = 0f;
                _z2 = 0f;
            }

            public float Process(float x)
            {
                float y = _b0 * x + _z1;
                _z1 = _b1 * x - _a1 * y + _z2;
                _z2 = _b2 * x - _a2 * y;
                return y;
            }
        }

        internal static float FractureWindowSec(MaterialId id) =>
            id == MaterialId.TemperedGlass ? 0.085f : (id == MaterialId.Glass ? 0.055f : 0.045f);

        /// <summary>
        /// 層1：衝突瞬間の脆性クラック・破断連鎖（0〜55ms）。物理破壊が発生した脆性材のみ発音。
        /// </summary>
        public static void SynthesizeFractureCrack(
            float[] buffer,
            int sampleRate,
            ImpactEvent ev,
            BodyParams bodyA,
            BodyParams bodyB,
            float debrisAmount,
            float fractureSeverity,
            int fracturedBodyIndex,
            int seed)
        {
            if (fractureSeverity <= 0.001f || fracturedBodyIndex < 0 || debrisAmount <= 0.05f) return;
            var defA = MaterialLibrary.Get(bodyA.Material);
            var defB = MaterialLibrary.Get(bodyB.Material);
            if (defA.IsLiquid || defB.IsLiquid) return;

            var crackMat = fracturedBodyIndex == 0 ? defA : defB;
            if (!crackMat.CanBrittleFracture) return;

            var rng = new FastDeterministicRng(seed);
            int baseStart = MathEx.Clamp((int)(ev.TimeSec * sampleRate), 0, Math.Max(0, buffer.Length - 1));

            float strength = MathEx.Clamp01(fractureSeverity * (0.35f + 0.65f * debrisAmount));
            bool isPlainGlass = crackMat.Id == MaterialId.Glass;
            bool isTemperedGlass = crackMat.Id == MaterialId.TemperedGlass;

            int crackCount = isTemperedGlass
                ? MathEx.Clamp((int)Math.Round(MathEx.Lerp(10f, 24f, strength)), 8, 26)
                : MathEx.Clamp((int)Math.Round(MathEx.Lerp(5f, 16f, strength)), 4, 18);
            float windowSec = FractureWindowSec(crackMat.Id);
            float speedScale = MathEx.Clamp((float)Math.Pow(Math.Min(ev.NormalSpeed, 30f) / 3.5f, 0.72), 0.25f, 2.2f);

            for (int c = 0; c < crackCount; c++)
            {
                float tOffset = (float)Math.Pow(rng.NextFloat(), isTemperedGlass ? 1.15 : 1.45) * windowSec;
                int startSample = baseStart + (int)(tOffset * sampleRate);
                if (startSample >= buffer.Length - 32) continue;

                float envDecay = (float)Math.Exp(-tOffset * (isTemperedGlass ? 18f : 26f));
                float amp = rng.Range(0.42f, 0.92f) * (0.4f + 0.6f * crackMat.Brittleness) * strength * speedScale * envDecay;

                float centerHz;
                float q;
                if (isPlainGlass)
                {
                    // 一般ガラスの初期破断：中域の太い「ガシャン」と高域の鋭い「パリン」を両立
                    bool midSnap = c % 3 == 0;
                    centerHz = midSnap ? rng.Range(1050f, 2550f) : rng.Range(2600f, 8400f);
                    q = midSnap ? rng.Range(1.8f, 3.4f) : rng.Range(2.4f, 5.2f);
                }
                else if (isTemperedGlass)
                {
                    // 強化ガラスの残留応力解放：高域主体の鋭い連鎖破断「バキッ・パァン・パチパチ」
                    centerHz = rng.Range(3000f, 10500f);
                    q = rng.Range(2.2f, 5.2f);
                }
                else
                {
                    centerHz = crackMat.Category == MaterialCategory.Stone
                        ? rng.Range(850f, 4200f)
                        : (crackMat.Category == MaterialCategory.Wood ? rng.Range(320f, 2000f) : rng.Range(1100f, 4800f));
                    q = rng.Range(1.6f, 4.0f);
                }

                float grainDur = isTemperedGlass ? rng.Range(0.0025f, 0.009f) : rng.Range(0.0045f, 0.015f);
                AddFilteredBurst(buffer, sampleRate, startSample, centerHz, q, grainDur, amp, ref rng);
            }
        }

        /// <summary>
        /// 層2：衝突直後から途切れなく繋がる微細粉・破片干渉のポアソンクラウド（8〜450ms）。
        /// </summary>
        public static void SynthesizeMicroDebrisCloud(
            float[] buffer,
            int sampleRate,
            ImpactEvent ev,
            BodyParams bodyA,
            BodyParams bodyB,
            float debrisAmount,
            float fractureSeverity,
            int fracturedBodyIndex,
            int seed)
        {
            if (fractureSeverity <= 0.001f || fracturedBodyIndex < 0 || debrisAmount <= 0.08f) return;
            var defA = MaterialLibrary.Get(bodyA.Material);
            var defB = MaterialLibrary.Get(bodyB.Material);
            if (defA.IsLiquid || defB.IsLiquid) return;

            var debrisDef = fracturedBodyIndex == 0 ? defA : defB;
            if (!debrisDef.CanBrittleFracture) return;
            var floorDef = fracturedBodyIndex == 0 ? defB : defA;

            var rng = new FastDeterministicRng(seed ^ 0x3A17);
            float strength = MathEx.Clamp01(fractureSeverity * (0.35f + 0.65f * debrisAmount));
            bool isPlainGlass = debrisDef.Id == MaterialId.Glass;
            bool isTemperedGlass = debrisDef.Id == MaterialId.TemperedGlass;

            int grainCount;
            float cloudSpanSec;
            if (isPlainGlass)
            {
                // 一般ガラス：微細粉は控えめ・短時間にとどめ、大小破片の着地を邪魔しない
                grainCount = MathEx.Clamp((int)Math.Round(MathEx.Lerp(8f, 24f, strength)), 6, 26);
                cloudSpanSec = MathEx.Lerp(0.11f, 0.22f, strength);
            }
            else if (isTemperedGlass)
            {
                // 強化ガラス：細かい粒の「ジャラジャラッ」散乱クラウドを主役にする（低Qでキュルキュル防止）
                grainCount = MathEx.Clamp((int)Math.Round(MathEx.Lerp(28f, 64f, strength)), 22, 68);
                cloudSpanSec = MathEx.Lerp(0.22f, 0.42f, strength);
            }
            else
            {
                grainCount = MathEx.Clamp((int)Math.Round(MathEx.Lerp(14f, 52f, strength * MathEx.Clamp01(0.35f + debrisDef.Brittleness * 0.70f))), 10, 56);
                cloudSpanSec = MathEx.Lerp(0.18f, 0.38f, strength);
            }
            float speedScale = MathEx.Clamp((float)Math.Pow(Math.Min(ev.NormalSpeed, 30f) / 3.5f, 0.72), 0.25f, 2.0f);

            for (int i = 0; i < grainCount; i++)
            {
                float u = rng.NextFloat();
                float delaySec = 0.008f + (float)Math.Pow(u, isPlainGlass ? 1.5 : 1.7) * cloudSpanSec;
                int startSample = MathEx.Clamp((int)((ev.TimeSec + delaySec) * sampleRate), 0, Math.Max(0, buffer.Length - 1));
                if (startSample >= buffer.Length - 24) continue;

                float timeFade = (float)Math.Exp(-delaySec * (isPlainGlass ? 7.5f : 4.6f));
                float amp = rng.Range(0.12f, 0.34f) * (isPlainGlass ? 0.85f : 1.0f) * strength * speedScale * timeFade;

                float freqHz;
                float q;
                if (isPlainGlass)
                {
                    freqHz = rng.Range(2000f, 8200f);
                    q = rng.Range(1.8f, 4.0f);
                }
                else if (isTemperedGlass)
                {
                    freqHz = rng.Range(2800f, 9600f);
                    q = rng.Range(1.8f, 4.2f);
                }
                else if (debrisDef.Category == MaterialCategory.Stone || floorDef.Category == MaterialCategory.Stone)
                {
                    freqHz = rng.Range(750f, 4800f);
                    q = rng.Range(1.8f, 4.4f);
                }
                else if (debrisDef.Category == MaterialCategory.Wood)
                {
                    freqHz = rng.Range(380f, 2400f);
                    q = rng.Range(1.5f, 3.6f);
                }
                else
                {
                    freqHz = rng.Range(1000f, 5600f);
                    q = rng.Range(2.0f, 5.2f);
                }

                float dur = isTemperedGlass ? rng.Range(0.0020f, 0.0060f) : rng.Range(0.0025f, 0.0075f);
                AddFilteredBurst(buffer, sampleRate, startSample, freqHz, q, dur, amp, ref rng);
            }
        }

        /// <summary>
        /// 層3：Source-Filter 方式による大小破片の減衰バウンス着地音（電子的な音階・サイン波感ゼロ）。
        /// </summary>
        public static void SynthesizeDebrisBounce(
            float[] buffer,
            int sampleRate,
            DebrisDropEvent drop,
            MaterialId debrisMaterialId,
            MaterialId floorMaterialId,
            float debrisHardness,
            float floorHardness,
            float debrisResonance,
            float fractureSeverity)
        {
            SynthesizeDebrisBounce(buffer, sampleRate, drop, debrisMaterialId, floorMaterialId, debrisHardness, floorHardness, debrisResonance, fractureSeverity, 0.0f);
        }

        public static void SynthesizeDebrisBounce(
            float[] buffer,
            int sampleRate,
            DebrisDropEvent drop,
            MaterialId debrisMaterialId,
            MaterialId floorMaterialId,
            float debrisHardness,
            float floorHardness,
            float debrisResonance,
            float fractureSeverity,
            float resonanceSuppression)
        {
            if (fractureSeverity <= 0.001f) return;
            var debrisDef = MaterialLibrary.Get(debrisMaterialId);
            var floorDef = MaterialLibrary.Get(floorMaterialId);
            if (debrisDef.IsLiquid || !debrisDef.CanBrittleFracture) return;

            int startSample = MathEx.Clamp((int)(drop.FloorHitTimeSec * sampleRate), 0, Math.Max(0, buffer.Length - 1));
            int remaining = buffer.Length - startSample;
            if (remaining <= 16) return;

            var rng = new FastDeterministicRng(drop.Seed);
            float sup = MathEx.Clamp01(resonanceSuppression);
            float bounceAtten = (float)Math.Pow(0.58, drop.BounceIndex);
            float sizeNorm = MathEx.Clamp(drop.PieceSize / 0.045f, 0.30f, 1.85f);
            float speedNorm = MathEx.Clamp(drop.HitSpeed / 3.2f, 0.14f, 1.50f);

            // 本体衝突に対して控えめ・現実的な音量バランス（AutoNormalize OFF基準に整合）
            float baseAmp = MathEx.Clamp(3.0f * speedNorm * (0.45f + 0.55f * sizeNorm) * bounceAtten * (0.45f + 0.55f * fractureSeverity), 0.16f, 3.8f);

            // 1. 破片材質＆サイズに基づく 5〜7本の 2次バンドパス共振器バンク（すべて非正弦・Biquad応答）
            bool isPlainGlass = debrisDef.Id == MaterialId.Glass;
            bool isTemperedGlass = debrisDef.Id == MaterialId.TemperedGlass;

            float minF = debrisDef.Category switch
            {
                MaterialCategory.Wood => 280f,
                MaterialCategory.Stone => 480f,
                MaterialCategory.Metal => 720f,
                MaterialCategory.Soft => 180f,
                _ => isTemperedGlass ? 2400f : (isPlainGlass ? 1100f : 420f)
            };
            float maxF = debrisDef.Category switch
            {
                MaterialCategory.Wood => 1350f,
                MaterialCategory.Stone => 2200f,
                MaterialCategory.Metal => 3200f,
                MaterialCategory.Soft => 950f,
                _ => isTemperedGlass ? 7200f : (isPlainGlass ? 4200f : 2000f)
            };

            float sizePitch = MathEx.Clamp(0.045f / Math.Max(isTemperedGlass ? 0.005f : 0.012f, drop.PieceSize), 0.55f, isTemperedGlass ? 3.2f : 2.2f);
            float f0 = MathEx.Clamp(debrisDef.BaseFrequencyHz * 1.35f * sizePitch * rng.Range(0.86f, 1.16f), minF, maxF);

            int bankCount = isTemperedGlass ? 4 : (drop.ScaleTier >= 2 ? 7 : 5);
            Span<DebrisBiquad> bank = stackalloc DebrisBiquad[bankCount + 2];
            Span<float> bankGains = stackalloc float[bankCount + 2];

            float floorAbsorb = floorDef.Category == MaterialCategory.Soft
                ? 0.36f
                : (floorDef.Category == MaterialCategory.Wood || floorDef.Id == MaterialId.HardPlastic ? 0.65f : 1.0f);
            float baseQ = (isPlainGlass
                ? MathEx.Lerp(3.2f, 6.8f, debrisResonance)
                : (isTemperedGlass
                    ? MathEx.Lerp(2.6f, 5.4f, debrisResonance)
                    : MathEx.Lerp(2.8f, 8.0f, debrisResonance))) * floorAbsorb;
            baseQ *= MathEx.Lerp(1.0f, 0.45f, sup);
            baseQ = MathEx.Clamp(baseQ, 1.4f, 12.0f);

            float maxFreq = sampleRate * 0.43f;
            float maxRatio = Math.Min(4.8f, (maxFreq * 0.90f) / Math.Max(100f, f0));

            for (int m = 0; m < bankCount; m++)
            {
                float u = (float)m / Math.Max(1, bankCount - 1);
                float ratio = 1.0f + (maxRatio - 1.0f) * (float)Math.Pow(u, 1.18) * rng.Range(0.90f, 1.10f);
                float freq = f0 * ratio;
                float q = MathEx.Clamp(baseQ / (1.0f + m * 0.16f), 1.6f, 12.0f);
                bank[m].SetBandPass(freq, q, sampleRate);
                bankGains[m] = (1.0f / (1.0f + m * 0.34f)) * rng.Range(0.6f, 1.25f);
            }

            // 床側材質の2共振器を追加
            float floorF1 = MathEx.Clamp(floorDef.BaseFrequencyHz * rng.Range(0.82f, 1.15f), 140f, 1600f);
            float floorF2 = MathEx.Clamp(floorF1 * rng.Range(1.55f, 2.1f), 260f, 3400f);
            float floorQ = floorDef.Category == MaterialCategory.Stone ? 2.6f : 2.0f;
            bank[bankCount].SetBandPass(floorF1, floorQ, sampleRate);
            bankGains[bankCount] = 0.55f;
            bank[bankCount + 1].SetBandPass(floorF2, floorQ, sampleRate);
            bankGains[bankCount + 1] = 0.38f;

            // 励振長：短い接触インパルス(0.5〜1.6ms) + フィルタリング残響（合計 18〜38ms）
            float contactDur = MathEx.Lerp(0.0016f, 0.0005f, (debrisHardness + floorHardness) * 0.5f);
            float totalDur = isTemperedGlass
                ? 0.018f
                : (isPlainGlass ? (drop.ScaleTier >= 2 ? 0.038f : 0.028f) : 0.030f);
            int len = Math.Min(remaining, Math.Max(16, (int)(totalDur * sampleRate)));
            int contactSamples = Math.Max(4, (int)(contactDur * sampleRate));
            float invSr = 1.0f / sampleRate;

            for (int i = 0; i < len; i++)
            {
                float exc = 0f;
                if (i < contactSamples)
                {
                    float u = (float)i / Math.Max(1, contactSamples - 1);
                    float pulse = (float)Math.Sin(Math.PI * u);
                    exc = (pulse * 0.65f + rng.NextGaussian() * 0.65f) * 1.4f;
                }
                else
                {
                    // 接触直後のわずかな表面擦れマイクロノイズ
                    float tAfter = (i - contactSamples) * invSr;
                    exc = rng.NextGaussian() * (float)Math.Exp(-tAfter * 280f) * 0.14f;
                }

                float sum = 0f;
                for (int b = 0; b < bank.Length; b++)
                {
                    sum += bank[b].Process(exc) * bankGains[b];
                }

                // 初期クリックをわずかに混ぜて輪郭を立たせる
                float directClick = i < contactSamples ? exc * 0.18f : 0f;
                buffer[startSample + i] += (sum * 0.95f + directClick) * baseAmp;
            }

            // 最終バウンド付近の微小転がり収束クリック（ガラスは別パスの滑り停止音へ一本化するため除外）
            if (!debrisDef.IsGlass && drop.BounceIndex >= 2 && drop.ScaleTier >= 1)
            {
                int rollCount = rng.RangeInt(2, 4);
                float rollOffset = 0.015f;
                for (int r = 0; r < rollCount; r++)
                {
                    int rStart = startSample + (int)(rollOffset * sampleRate);
                    if (rStart < buffer.Length - 16)
                    {
                        AddFilteredBurst(buffer, sampleRate, rStart, f0 * rng.Range(0.9f, 1.4f), 2.4f, 0.0045f, baseAmp * 0.045f / (r + 1), ref rng);
                    }
                    rollOffset += rng.Range(0.012f, 0.026f);
                }
            }
        }

        /// <summary>
        /// バウンド後の破片が床面を転がり・滑走して停止するまでの減速クリック連鎖（カラカラ…コロ…コッ）を物理合成する。
        /// </summary>
        public static void SynthesizeDebrisRoll(
            float[] buffer,
            int sampleRate,
            RollingEvent rollEv,
            MaterialId debrisMaterialId,
            MaterialId floorMaterialId,
            float debrisHardness,
            float debrisResonance,
            float fractureSeverity)
        {
            SynthesizeDebrisRoll(buffer, sampleRate, rollEv, debrisMaterialId, floorMaterialId, debrisHardness, debrisResonance, fractureSeverity, 0.0f);
        }

        public static void SynthesizeDebrisRoll(
            float[] buffer,
            int sampleRate,
            RollingEvent rollEv,
            MaterialId debrisMaterialId,
            MaterialId floorMaterialId,
            float debrisHardness,
            float debrisResonance,
            float fractureSeverity,
            float resonanceSuppression)
        {
            if (buffer == null || rollEv.DurationSec <= 0.03f || rollEv.InitialSpeed <= 0.05f || fractureSeverity <= 0.001f) return;
            var debrisDef = MaterialLibrary.Get(debrisMaterialId);
            var floorDef = MaterialLibrary.Get(floorMaterialId);
            if (debrisDef.IsLiquid || floorDef.IsLiquid || !debrisDef.CanBrittleFracture) return;

            var rng = new FastDeterministicRng(rollEv.Seed);
            float sup = MathEx.Clamp01(resonanceSuppression);

            // ガラス破片や非転がり形状は高Qランダムピッチ連打を使わず、ごく短い低Qの擦れ・滑り停止音「サッ／ジャリッ」を合成
            if (debrisDef.IsGlass || !rollEv.IsRollableShape)
            {
                SynthesizeGlassSlideStop(buffer, sampleRate, rollEv, debrisDef, floorDef, debrisHardness, fractureSeverity, sup, ref rng);
                return;
            }

            float pieceSize = MathEx.Clamp(rollEv.PieceSize, 0.001f, 0.10f);
            float sizePitch = MathEx.Clamp(0.045f / Math.Max(0.012f, pieceSize), 0.55f, 2.2f);
            float fBase = MathEx.Clamp(debrisDef.BaseFrequencyHz * 1.35f * sizePitch * rng.Range(0.88f, 1.14f), 280f, 3600f);
            float floorF = MathEx.Clamp(floorDef.BaseFrequencyHz * rng.Range(0.86f, 1.14f), 160f, 1800f);
            float q = MathEx.Lerp(1.6f, 3.4f, debrisResonance) * MathEx.Lerp(1.0f, 0.55f, sup);

            float dur = rollEv.DurationSec;
            float t = 0.012f;
            float v = rollEv.InitialSpeed;
            int maxTaps = 12;
            int tap = 0;

            while (t < dur && tap < maxTaps && v > 0.05f)
            {
                float progress = t / Math.Max(0.05f, dur);
                v = rollEv.InitialSpeed * Math.Max(0f, 1f - progress);
                int startSample = MathEx.Clamp((int)((rollEv.StartTimeSec + t) * sampleRate), 0, Math.Max(0, buffer.Length - 1));
                if (startSample >= buffer.Length - 16) break;

                float speedWeight = MathEx.Clamp(v / 2.4f, 0.06f, 0.72f);
                float amp = rng.Range(0.08f, 0.18f) * speedWeight * (0.45f + 0.55f * fractureSeverity) * MathEx.Lerp(0.7f, 1.15f, debrisHardness);
                float fTap = (tap % 3 == 2 ? floorF : fBase) * rng.Range(0.92f, 1.10f);
                float tapDur = rng.Range(0.0035f, 0.0095f);
                AddFilteredBurst(buffer, sampleRate, startSample, fTap, q, tapDur, amp, ref rng);

                // 減速に応じて打鍵間隔が自然に広がっていく
                float dtStep = MathEx.Lerp(0.018f, 0.075f, progress * progress) * rng.Range(0.80f, 1.25f);
                t += dtStep;
                tap++;
            }
        }

        /// <summary>
        /// ガラス板破片などの着地直後の短い低Q擦れ・滑り停止音（サッ／ジャリッ、0.05〜0.18秒）。
        /// ピッチ跳躍する高Qタップ列を使わず、広帯域の減速スクレープと微小な静止クリックで自然に止める。
        /// </summary>
        private static void SynthesizeGlassSlideStop(
            float[] buffer,
            int sampleRate,
            RollingEvent rollEv,
            MaterialDefinition debrisDef,
            MaterialDefinition floorDef,
            float debrisHardness,
            float fractureSeverity,
            float resonanceSuppression,
            ref FastDeterministicRng rng)
        {
            int startSample = MathEx.Clamp((int)(rollEv.StartTimeSec * sampleRate), 0, Math.Max(0, buffer.Length - 1));
            float durSec = MathEx.Clamp(rollEv.DurationSec, 0.05f, 0.18f);
            int len = Math.Min(buffer.Length - startSample, Math.Max(32, (int)(durSec * sampleRate)));
            if (len <= 24) return;

            bool isTempered = debrisDef.Id == MaterialId.TemperedGlass;
            float speedWeight = MathEx.Clamp(rollEv.InitialSpeed / 1.8f, 0.15f, 0.95f);
            float sizeWeight = MathEx.Clamp(rollEv.PieceSize / 0.055f, 0.35f, 1.25f);
            float floorRough = floorDef.Category == MaterialCategory.Soft ? 0.35f : MathEx.Lerp(0.70f, 1.15f, floorDef.DefaultRoughness);
            float baseGain = 0.24f * speedWeight * sizeWeight * floorRough * (0.45f + 0.55f * fractureSeverity) * MathEx.Lerp(0.85f, 1.15f, debrisHardness);

            // 2本の低Q広帯域バンドパス（床擦れ中域＋ガラス縁の微細シャリ高域）
            var bpLow = new DebrisBiquad();
            var bpHigh = new DebrisBiquad();
            float fLow = MathEx.Clamp((floorDef.Category == MaterialCategory.Stone ? 1450f : 1150f) * rng.Range(0.82f, 1.20f), 750f, 2400f);
            float fHigh = MathEx.Clamp((isTempered ? 4800f : 3800f) * rng.Range(0.84f, 1.18f), 2600f, 6800f);
            float qLow = rng.Range(1.05f, 1.55f) * MathEx.Lerp(1.0f, 0.80f, resonanceSuppression);
            float qHigh = rng.Range(1.25f, 1.85f) * MathEx.Lerp(1.0f, 0.78f, resonanceSuppression);
            bpLow.SetBandPass(fLow, qLow, sampleRate);
            bpHigh.SetBandPass(fHigh, qHigh, sampleRate);

            float invLen = 1.0f / Math.Max(1, len - 1);
            float gritState = 0f;
            float gritDecay = (float)Math.Exp(-1.0 / Math.Max(1.0, sampleRate * 0.0022));

            for (int i = 0; i < len; i++)
            {
                float u = i * invLen;
                // 素早く立ち上がり、摩擦減速とともに滑らかに静止するエンベロープ
                float attack = MathEx.Clamp01(u / 0.09f);
                float decel = (float)Math.Pow(Math.Max(0f, 1f - u), 1.65);
                float env = attack * decel;

                // 床の細かな凹凸に引っかかる非周期ジャリ感（高Qにせずエンベロープ変調のみ）
                if (rng.NextFloat() < 0.0085f * (1f - 0.6f * u))
                    gritState = Math.Min(1.8f, gritState + rng.Range(0.45f, 1.15f));
                gritState *= gritDecay;

                float white = rng.NextGaussian();
                float exc = white * (0.42f + 0.58f * gritState) * env;
                float s = bpLow.Process(exc) * 1.15f + bpHigh.Process(exc) * (isTempered ? 0.95f : 0.72f);
                buffer[startSample + i] += s * baseGain;
            }

            // 静止直前のごく微小な低Q停止タップ（コッ／チッ）を1発だけ添える
            int stopSample = startSample + (int)(len * 0.82f);
            if (stopSample < buffer.Length - 24)
            {
                AddFilteredBurst(buffer, sampleRate, stopSample, fHigh * rng.Range(0.75f, 1.05f), 1.5f, 0.0045f, baseGain * 0.14f, ref rng);
            }
        }

        private static void AddFilteredBurst(
            float[] buffer,
            int sampleRate,
            int startSample,
            float centerHz,
            float q,
            float durationSec,
            float gain,
            ref FastDeterministicRng rng)
        {
            int len = Math.Min(buffer.Length - startSample, Math.Max(8, (int)(durationSec * sampleRate)));
            if (len <= 4) return;

            var bp = new DebrisBiquad();
            bp.SetBandPass(centerHz, q, sampleRate);
            float invSr = 1.0f / sampleRate;
            float decayRate = 5.5f / Math.Max(0.002f, durationSec);
            double expStep = Math.Exp(-decayRate * invSr);
            double expEnv = 1.0;

            float qGainComp = (1.4f + Math.Min(q, 8.0f) * 0.42f) * 3.8f;
            float totalGain = gain * qGainComp;
            for (int i = 0; i < len; i++)
            {
                float t = i * invSr;
                float env = MathEx.Clamp01(t / 0.00035f) * (float)expEnv;
                expEnv *= expStep;
                float exc = (i < 4 ? rng.Range(1.4f, 2.4f) : rng.NextGaussian()) * env;
                buffer[startSample + i] += bp.Process(exc) * totalGain;
            }
        }
    }
}
