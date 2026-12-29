using System;
using System.Runtime.CompilerServices;

namespace PhysSE.Core
{
    /// <summary>
    /// 汎用燃焼 (FlameCombustion) および破裂 (BalloonBurst) 用の物理ベース決定論的音響合成器。
    /// - BalloonBurst: サイン波（ビープ/キック感）を排し、超急峻な非対称 N波/Friedlander 衝撃波＋
    ///   広帯域インパルス破裂クラック＋極短の空気圧解放パフで自然な「パーン！」を合成する。
    /// - FlameCombustion: 単発爆発、ランダム焚き火（暖色ランブル＋極短パチパチ）、および
    ///   準周期エンジン燃焼（倍音豊かな圧力パルス列＋低域うねり）を不要なホワイトノイズなしで合成する。
    /// </summary>
    public static class CombustionSynthesizer
    {
        private const float DenormalGuard = 1e-24f;

        public static bool IsSingleShot(PhenomenonId phenomenon, CombustionParams parameters)
        {
            if (phenomenon == PhenomenonId.BalloonBurst) return true;
            if (parameters == null) return true;

            float rStart = MathEx.Sanitize(parameters.PulseRateStartHz, 0f);
            float rEnd = MathEx.Sanitize(parameters.PulseRateEndHz, 0f);
            return rStart <= 0.01f && rEnd <= 0.01f;
        }

        public static float EstimateSingleShotDurationSec(PhenomenonId phenomenon, CombustionParams parameters)
        {
            CombustionParams p = parameters ?? new CombustionParams();
            float energyJ = MathEx.Clamp(MathEx.Sanitize(p.ReleaseEnergyJ, 120f), 0.1f, 1e6f);
            float expansionMs = MathEx.Clamp(MathEx.Sanitize(p.ExpansionMs, 18f), 0.5f, 500f);
            float turbMix = MathEx.Clamp01(MathEx.Sanitize(p.TurbulenceMix, 0.35f));

            float energyScale = MathEx.Clamp((float)Math.Pow(energyJ / 120.0, 0.16), 0.55f, 2.4f);
            float expSec = expansionMs * 0.001f;

            if (phenomenon == PhenomenonId.BalloonBurst)
            {
                // 風船破裂のドライ衝撃＋短い空気解放パフ（余韻は後段 RoomAcoustics に委ねる）
                float tail = 0.14f + expSec * 2.0f;
                return MathEx.Clamp(tail * MathEx.Clamp(energyScale, 0.75f, 1.4f), 0.22f, 0.85f);
            }

            float flameTail = 0.35f + expSec * 7.5f + turbMix * 0.75f * energyScale;
            return MathEx.Clamp(flameTail, 0.45f, 5.0f);
        }

        public static void Synthesize(
            float[] monoBuffer,
            int sampleRate,
            PhenomenonId phenomenon,
            CombustionParams parameters,
            int seed,
            float resonanceSuppression = 0f)
        {
            if (monoBuffer == null || monoBuffer.Length == 0) return;

            int sr = MathEx.Clamp(sampleRate, 8000, 192000);
            CombustionParams p = parameters ?? new CombustionParams();
            float resSup = MathEx.Clamp01(MathEx.Sanitize(resonanceSuppression, 0f));

            float energyJRaw = MathEx.Clamp(MathEx.Sanitize(p.ReleaseEnergyJ, 120f), 1e-6f, 1e6f);
            float energyJ = Math.Max(0.1f, energyJRaw);
            float expansionMs = MathEx.Clamp(MathEx.Sanitize(p.ExpansionMs, 18f), 0.5f, 500f);
            float turbMix = MathEx.Clamp01(MathEx.Sanitize(p.TurbulenceMix, 0.35f));
            float pulseMix = MathEx.Clamp01(MathEx.Sanitize(p.PulseMix, 1.0f));
            float crackleMix = MathEx.Clamp01(MathEx.Sanitize(p.CrackleMix, 1.0f));
            float regularity = MathEx.Clamp01(MathEx.Sanitize(p.Regularity, 0f));
            float rateStart = MathEx.Clamp(MathEx.Sanitize(p.PulseRateStartHz, 0f), 0f, 300f);
            float rateEnd = MathEx.Clamp(MathEx.Sanitize(p.PulseRateEndHz, 0f), 0f, 300f);

            float energyFreqScale = MathEx.Clamp((float)Math.Pow(120.0 / energyJ, 0.22), 0.22f, 3.4f);
            float energyAmp = energyJRaw >= 0.1f
                ? MathEx.Clamp((float)Math.Pow(energyJRaw / 120.0, 0.18), 0.32f, 2.1f)
                : 0.32f * (float)Math.Pow(energyJRaw / 0.1f, 0.38);

            var rng = new DeterministicRng(seed ^ (int)phenomenon * 7919 + 1337);

            if (phenomenon == PhenomenonId.BalloonBurst)
            {
                SynthesizeBalloonBurst(monoBuffer, sr, energyFreqScale, energyAmp, expansionMs, resSup, rng);
            }
            else if (IsSingleShot(phenomenon, p))
            {
                SynthesizeExplosionSingleShot(monoBuffer, sr, energyFreqScale, energyAmp, expansionMs, turbMix, pulseMix, crackleMix, resSup, rng);
            }
            else
            {
                SynthesizeContinuous(monoBuffer, sr, energyFreqScale, energyAmp, rateStart, rateEnd, regularity, expansionMs, turbMix, pulseMix, crackleMix, resSup, rng);
            }
        }

        /// <summary>
        /// 風船破裂専用の物理衝撃波合成：
        /// サイン波共振（キック/ビープ感）を完全に排除し、
        /// ①超急峻な N波/Friedlander 衝撃波（0.05〜0.12ms 立ち上がり、正圧＋負圧オーバーシュート）
        /// ②ゴム膜裂開の広帯域ショートクラック（1.5〜4.5ms 指数減衰、自然な高域ロールオフ）
        /// ③内部空気圧解放の極短・過減衰低域パフ（10〜25ms、ホワイトノイズ尾なし）
        /// ④初期の微細な地面/周囲スラップ反射（破裂の「パーン！」という空間的抜け感）
        /// を合成する。
        /// </summary>
        private static void SynthesizeBalloonBurst(
            float[] buffer,
            int sr,
            float energyFreqScale,
            float energyAmp,
            float expansionMs,
            float resSup,
            DeterministicRng rng)
        {
            int n = buffer.Length;
            float invSr = 1.0f / sr;
            int startSample = Math.Min(n / 8, (int)(0.002f * sr));
            int activeLen = n - startSample;
            if (activeLen <= 0) return;

            float expSec = MathEx.Clamp(expansionMs * 0.001f, 0.001f, 0.050f);

            // 1. N波 / Friedlander 衝撃波（正圧パルス幅 ~0.5..1.8ms、超急峻立ち上がり）
            float tPlus = MathEx.Clamp(expSec * 0.16f / MathEx.Clamp(energyFreqScale, 0.5f, 1.8f), 0.00035f, 0.0024f);
            float riseSec = MathEx.Clamp(tPlus * 0.08f, 0.00004f, 0.00018f);
            float decayB = 2.6f;

            // 2. 広帯域ショッククラック（高域を自然に丸めた2次LPF、2〜5msでスパッと消える）
            float crackDecaySec = MathEx.Clamp(0.0014f + expSec * 0.22f, 0.0014f, 0.0065f);
            float crackLpHz = MathEx.Clamp(6800f * MathEx.Lerp(1.0f, 0.72f, resSup), 2400f, sr * 0.40f);
            var crackLp = new SvfFilter();
            crackLp.SetCoefficients(crackLpHz, 0.65f, sr);

            // 3. 内部空気の瞬間解放パフ（過減衰低域バンド、ホワイトノイズ尾を一切残さない）
            float puffDecaySec = MathEx.Clamp(0.008f + expSec * 1.4f, 0.008f, 0.032f);
            float puffLpHz = MathEx.Clamp(380f * energyFreqScale, 120f, 950f);
            var puffLp = new SvfFilter();
            puffLp.SetCoefficients(puffLpHz, 0.58f, sr);

            // 4. 破裂直後の極めて短い初期反射タップ（ドライ単発のクリック感を「パンッ！」にする）
            int tap1Delay = Math.Max(1, (int)(0.0038f * sr));
            int tap2Delay = Math.Max(1, (int)(0.0082f * sr));
            int tap3Delay = Math.Max(1, (int)(0.0145f * sr));
            var dryScratch = new float[activeLen];

            float dcAlpha = DspPrimitives.ComputeOnePoleAlpha(22f, sr);
            float dcState = 0f;

            float shockGain = 1.15f * energyAmp;
            float crackGain = 0.82f * energyAmp;
            float puffGain = 0.45f * energyAmp;

            for (int i = 0; i < activeLen; i++)
            {
                float t = i * invSr;
                float white = rng.NextGaussian();

                // (A) 超急峻 Friedlander 衝撃波（主衝撃）
                float shock = 0f;
                if (t < tPlus * 9.0f)
                {
                    float atk = t < riseSec ? (t / Math.Max(1e-6f, riseSec)) : 1.0f;
                    float tau = t / tPlus;
                    // 非対称衝撃波：急峻な正圧＋やや緩やかな負圧引き戻し
                    shock = atk * (1.0f - tau) * (float)Math.Exp(-decayB * tau);
                }

                // (B) 広帯域裂開クラック（サイン波なし・広帯域インパルスのみ）
                float crack = 0f;
                if (t < crackDecaySec * 8.0f)
                {
                    float cEnv = (float)Math.Exp(-t / crackDecaySec);
                    // 最初の 0.35ms に鋭い非線形スナップインパルスを重畳
                    float initialSnap = t < 0.00035f ? (1.0f - t / 0.00035f) * (0.5f + 0.5f * white) : 0f;
                    float filteredNoise = crackLp.ProcessLowPass(white);
                    crack = (filteredNoise * 0.85f + initialSnap * 0.65f) * cEnv;
                }

                // (C) 過減衰の空気圧解放パフ（サイン波ではなく低域フィルタ済みインパルス）
                float puff = 0f;
                if (t < puffDecaySec * 7.0f)
                {
                    float pEnv = (float)Math.Exp(-t / puffDecaySec);
                    float nPuff = rng.NextGaussian();
                    puff = puffLp.ProcessLowPass(nPuff) * pEnv;
                }

                float s = shock * shockGain + crack * crackGain + puff * puffGain;
                // 衝撃波のわずかな非線形空気飽和（大音圧のパリッとした質感）
                s = (float)Math.Tanh(s * 0.85f) * 1.18f;

                dcState += dcAlpha * (s - dcState);
                if (Math.Abs(dcState) < DenormalGuard) dcState = 0f;
                s -= dcState;

                dryScratch[i] = MathEx.IsFinite(s) ? s : 0f;
            }

            // 微細な空間初期スラップを重ねて「パンッ！」の自然な実在感を付与
            float reflLpAlpha = DspPrimitives.ComputeOnePoleAlpha(3200f, sr);
            float reflLp = 0f;
            for (int i = 0; i < activeLen; i++)
            {
                float s = dryScratch[i];
                float refl = 0f;
                if (i >= tap1Delay) refl += dryScratch[i - tap1Delay] * 0.22f;
                if (i >= tap2Delay) refl -= dryScratch[i - tap2Delay] * 0.14f;
                if (i >= tap3Delay) refl += dryScratch[i - tap3Delay] * 0.08f;

                reflLp += reflLpAlpha * (refl - reflLp);
                if (Math.Abs(reflLp) < DenormalGuard) reflLp = 0f;

                buffer[startSample + i] += s + reflLp;
            }
        }

        /// <summary>
        /// FlameCombustion 単発（爆発・着火）合成。
        /// 背景のホワイトノイズ感を抑えるため、テイルは 2 次ローパス（-12dB/oct）で温かく整形する。
        /// </summary>
        private static void SynthesizeExplosionSingleShot(
            float[] buffer,
            int sr,
            float energyFreqScale,
            float energyAmp,
            float expansionMs,
            float turbMix,
            float pulseMix,
            float crackleMix,
            float resSup,
            DeterministicRng rng)
        {
            int n = buffer.Length;
            float invSr = 1.0f / sr;
            int startSample = Math.Min(n / 8, (int)(0.002f * sr));
            int activeLen = n - startSample;
            if (activeLen <= 0) return;

            float expSec = expansionMs * 0.001f;
            float tPlus = MathEx.Clamp(expSec * 0.85f, 0.0015f, 0.22f);
            float riseSec = MathEx.Clamp(tPlus * 0.14f, 0.00015f, 0.0035f);
            float friedlanderDecayB = 1.75f;

            // 低域膨張衝撃
            float thumpBaseHz = MathEx.Clamp(70f * (18f / Math.Max(2f, expansionMs)) * energyFreqScale, 24f, 220f);
            float thumpDecaySec = MathEx.Clamp(tPlus * 5.2f * MathEx.Lerp(1.0f, 0.55f, resSup), 0.018f, 0.45f);
            float thumpPhase = 0f;

            // 初期クラック（2次LPFで耳障りな超高域ホワイトノイズを抑制）
            float crackDecaySec = MathEx.Clamp(0.005f + expSec * 0.30f, 0.003f, 0.045f);
            float crackCutHz = MathEx.Clamp(2200f * energyFreqScale, 550f, Math.Min(5500f, sr * 0.36f));
            var crackFilter = new SvfFilter();
            crackFilter.SetCoefficients(crackCutHz, 0.70f, sr);

            // 乱流燃焼テイル（2次LPF＋中域ローストで「サーッ」という白雑音を排除）
            float tailDecaySec = MathEx.Clamp(0.08f + expSec * 4.5f + turbMix * 0.52f / Math.Max(0.35f, energyFreqScale), 0.08f, 2.2f);
            float tailAttackSec = MathEx.Clamp(tPlus * 0.5f, 0.002f, 0.035f);

            var rumbleSvf = new SvfFilter();
            rumbleSvf.SetCoefficients(MathEx.Clamp(180f * energyFreqScale, 50f, sr * 0.25f), 0.68f, sr);
            var roarSvf = new SvfFilter();
            roarSvf.SetCoefficients(MathEx.Clamp(480f * energyFreqScale, 140f, sr * 0.30f), 0.80f, sr);

            float modAlpha = DspPrimitives.ComputeOnePoleAlpha(5.2f, sr);
            float modState = 0f;

            float dcAlpha = DspPrimitives.ComputeOnePoleAlpha(18f, sr);
            float dcState = 0f;

            float friedlanderGain = 0.78f * energyAmp * pulseMix;
            float thumpGain = 0.56f * energyAmp * MathEx.Lerp(1.0f, 0.72f, resSup) * pulseMix;
            float crackGain = 0.38f * energyAmp * crackleMix;
            float tailGain = 0.52f * turbMix * energyAmp;

            for (int i = 0; i < activeLen; i++)
            {
                float t = i * invSr;
                float white = rng.NextGaussian();

                float friedlander = 0f;
                if (t < tPlus * 10.0f)
                {
                    float attack = t < riseSec ? (0.5f - 0.5f * (float)Math.Cos(Math.PI * t / Math.Max(1e-6f, riseSec))) : 1.0f;
                    float tau = t / tPlus;
                    friedlander = attack * (1.0f - tau) * (float)Math.Exp(-friedlanderDecayB * tau);
                }

                float thump = 0f;
                if (t < thumpDecaySec * 8.0f)
                {
                    float env = (float)Math.Exp(-t / thumpDecaySec);
                    float instHz = thumpBaseHz * (0.46f + 0.54f * env);
                    thumpPhase += 2.0f * (float)Math.PI * instHz * invSr;
                    if (thumpPhase > 2.0f * (float)Math.PI) thumpPhase -= 2.0f * (float)Math.PI;
                    thump = (float)Math.Sin(thumpPhase) * env;
                }

                float crack = 0f;
                if (t < crackDecaySec * 8.0f)
                {
                    float cEnv = (float)Math.Exp(-t / crackDecaySec);
                    crack = crackFilter.ProcessBandPass(white) * cEnv * 1.2f;
                }

                float tail = 0f;
                if (tailGain > 1e-4f && t < tailDecaySec * 8.5f)
                {
                    float tAtk = t < tailAttackSec ? (t / tailAttackSec) : 1.0f;
                    float tEnv = tAtk * (float)Math.Exp(-t / tailDecaySec);

                    float n2 = rng.NextGaussian();
                    float rumble = rumbleSvf.ProcessLowPass(n2);
                    float roar = roarSvf.ProcessBandPass(n2);

                    modState += modAlpha * (rng.NextGaussian() - modState);
                    if (Math.Abs(modState) < DenormalGuard) modState = 0f;
                    float flutter = MathEx.Clamp(1.0f + modState * 1.15f, 0.35f, 1.85f);

                    tail = (rumble * 1.45f + roar * 0.55f) * tEnv * flutter;
                }

                float sample = friedlander * friedlanderGain
                             + thump * thumpGain
                             + crack * crackGain
                             + tail * tailGain;

                dcState += dcAlpha * (sample - dcState);
                if (Math.Abs(dcState) < DenormalGuard) dcState = 0f;
                sample -= dcState;

                buffer[startSample + i] += MathEx.IsFinite(sample) ? sample : 0f;
            }
        }

        private static void SynthesizeContinuous(
            float[] buffer,
            int sr,
            float energyFreqScale,
            float energyAmp,
            float rateStart,
            float rateEnd,
            float regularity,
            float expansionMs,
            float turbMix,
            float pulseMix,
            float crackleMix,
            float resSup,
            DeterministicRng rng)
        {
            int n = buffer.Length;
            float invSr = 1.0f / sr;
            float durationSec = n * invSr;

            // 1. パルス列スケジューリング（Regularity: 0=ポアソン焚き火 -> 1=準周期エンジン燃焼）
            float expSec = expansionMs * 0.001f;
            float tCur = 0.002f;
            int safetyLimit = Math.Min(120000, Math.Max(256, (int)(Math.Max(rateStart, rateEnd) * durationSec * 3.0f) + 256));
            int eventCount = 0;

            float ampJitter = MathEx.Lerp(0.72f, 0.09f, regularity);
            float widthJitter = MathEx.Lerp(0.45f, 0.06f, regularity);
            float timingJitterStd = MathEx.Lerp(0.28f, 0.016f, regularity);
            float periodicBlend = (float)Math.Pow(regularity, 0.7);

            while (tCur < durationSec && eventCount < safetyLimit)
            {
                float u = durationSec > 1e-6f ? MathEx.Clamp01(tCur / durationSec) : 0f;
                float instRate = MathEx.Lerp(rateStart, rateEnd, u);
                float safeRate = Math.Max(0.25f, instRate);
                float rateEnv = instRate < 0.5f ? MathEx.Clamp01(instRate / 0.5f) : 1.0f;

                if (rateEnv > 0.01f)
                {
                    float periodSec = 1.0f / safeRate;
                    float maxPulseTPlus = MathEx.Clamp(periodSec * 0.42f, 0.0005f, 0.08f);
                    float pulseTPlus = Math.Min(MathEx.Clamp(expSec * 0.55f, 0.0006f, 0.08f), maxPulseTPlus);
                    pulseTPlus *= MathEx.Clamp(1.0f + rng.Range(-widthJitter, widthJitter), 0.45f, 1.65f);

                    float pulseAmp = MathEx.Clamp(1.0f + rng.Range(-ampJitter, ampJitter), 0.2f, 1.85f) * rateEnv;
                    float densityNorm = 1.0f / (float)Math.Sqrt(Math.Max(1.0, safeRate * 0.12));
                    float finalPulseAmp = pulseAmp * energyAmp * MathEx.Clamp(densityNorm, 0.24f, 1.0f);

                    int startIdx = (int)(tCur * sr);
                    if (pulseMix > 1e-4f || crackleMix > 1e-4f) AddCombustionPulse(buffer, sr, startIdx, pulseTPlus, finalPulseAmp, energyFreqScale, regularity, pulseMix, crackleMix, resSup, rng);
                }

                float uRand = Math.Max(1e-6f, 1.0f - rng.NextFloat());
                float dtPoisson = (float)(-Math.Log(uRand) / safeRate);
                float dtPeriodic = (1.0f / safeRate) * MathEx.Clamp(1.0f + rng.NextGaussian() * timingJitterStd, 0.70f, 1.30f);
                float dt = MathEx.Lerp(dtPoisson, dtPeriodic, periodicBlend);
                dt = Math.Max(0.0012f, dt);

                tCur += dt;
                eventCount++;
            }

            // 2. 連続乱流燃焼ノイズ（高域のホワイトノイズ感を抑え、暖かい低〜中域火炎ランブル主体へ）
            if (turbMix > 1e-4f)
            {
                // 2次 SVF を直列・並列で使い、2kHz 以上の不要な「サーッ」白雑音を急峻にカット
                var prePinkLp = new SvfFilter();
                prePinkLp.SetCoefficients(MathEx.Clamp(780f * energyFreqScale, 240f, 1800f), 0.62f, sr);

                var rumbleSvf = new SvfFilter();
                rumbleSvf.SetCoefficients(MathEx.Clamp(155f * energyFreqScale, 48f, 420f), 0.72f, sr);

                var midSvf = new SvfFilter();
                midSvf.SetCoefficients(MathEx.Clamp(420f * energyFreqScale, 140f, 1100f), 0.95f, sr);

                float slowModAlpha = DspPrimitives.ComputeOnePoleAlpha(MathEx.Lerp(1.5f, 4.2f, regularity), sr);
                float fastModAlpha = DspPrimitives.ComputeOnePoleAlpha(MathEx.Lerp(6.5f, 15.0f, regularity), sr);
                float slowMod = 0f;
                float fastMod = 0f;
                float modDepth = MathEx.Lerp(0.62f, 0.14f, regularity);

                // 焚き火（低規則性）は背景のゴロゴロした超低域ランブルを抑え、軽い上昇気流・炎のゆらぎ主体にする
                float regularityNoiseAtten = MathEx.Lerp(1.0f, 0.42f, regularity);
                float turbGain = MathEx.Lerp(0.15f, 0.24f, regularity) * turbMix * energyAmp * regularityNoiseAtten;
                float rumbleWeight = MathEx.Lerp(0.35f, 1.35f, regularity);
                float midWeight = MathEx.Lerp(0.55f, 0.38f, regularity);
                float turbHpAlpha = DspPrimitives.ComputeOnePoleAlpha(MathEx.Lerp(95f, 28f, regularity), sr);
                float turbHpState = 0f;

                for (int i = 0; i < n; i++)
                {
                    float u = n > 1 ? (float)i / (n - 1) : 0f;
                    float instRate = MathEx.Lerp(rateStart, rateEnd, u);
                    float rateBoost = MathEx.Clamp(0.75f + (float)Math.Sqrt(Math.Max(0.0, instRate)) * 0.06f, 0.75f, 1.35f);

                    float white = rng.NextGaussian();
                    // まず 2 次 LPF でホワイトノイズを暖色化（-12dB/oct）
                    float warm = prePinkLp.ProcessLowPass(white);
                    float rumble = rumbleSvf.ProcessLowPass(warm);
                    float mid = midSvf.ProcessBandPass(warm);

                    slowMod += slowModAlpha * (rng.NextGaussian() - slowMod);
                    fastMod += fastModAlpha * (rng.NextGaussian() - fastMod);
                    if (Math.Abs(slowMod) < DenormalGuard) slowMod = 0f;
                    if (Math.Abs(fastMod) < DenormalGuard) fastMod = 0f;

                    float envMod = MathEx.Clamp(1.0f + (slowMod * 2.4f + fastMod * 0.9f) * modDepth, 0.22f, 2.0f);
                    float turbSample = (rumble * rumbleWeight + mid * midWeight) * envMod * rateBoost * turbGain;
                    turbHpState += turbHpAlpha * (turbSample - turbHpState);
                    if (Math.Abs(turbHpState) < DenormalGuard) turbHpState = 0f;
                    turbSample -= turbHpState;

                    buffer[i] += MathEx.IsFinite(turbSample) ? turbSample : 0f;
                }
            }

            // 3. 連続出力全体の DC/超低域除去（焚き火は75Hz以下を軽く整理してゴロゴロ感を排除、エンジンは18Hzまで残す）と微小エッジフェード
            float dcAlpha = DspPrimitives.ComputeOnePoleAlpha(MathEx.Lerp(78f, 18f, regularity), sr);
            float dcState = 0f;
            int fadeSamples = Math.Min(n / 8, (int)(0.010f * sr));
            for (int i = 0; i < n; i++)
            {
                float s = buffer[i];
                dcState += dcAlpha * (s - dcState);
                if (Math.Abs(dcState) < DenormalGuard) dcState = 0f;
                s -= dcState;

                if (i < fadeSamples)
                {
                    s *= (float)i / Math.Max(1, fadeSamples);
                }
                else if (i >= n - fadeSamples)
                {
                    s *= (float)(n - 1 - i) / Math.Max(1, fadeSamples);
                }

                buffer[i] = MathEx.IsFinite(s) ? s : 0f;
            }
        }

        private static void AddCombustionPulse(
            float[] buffer,
            int sr,
            int startIdx,
            float tPlus,
            float amp,
            float energyFreqScale,
            float regularity,
            float pulseMix,
            float crackleMix,
            float resSup,
            DeterministicRng rng)
        {
            if (startIdx < 0 || startIdx >= buffer.Length) return;

            float invSr = 1.0f / sr;
            float riseSec = MathEx.Clamp(tPlus * 0.16f, 0.00014f, 0.0025f);
            float decayB = MathEx.Lerp(2.75f, 1.65f, regularity);
            float pulseDur = Math.Min(tPlus * 7.5f, 0.35f);
            int len = Math.Min(buffer.Length - startIdx, Math.Max(4, (int)(pulseDur * sr)));

            // 焚き火は極短の乾いたパチッ音（0.4〜2.5ms）、エンジンは高域ノイズを絞って太い低中域燃焼パルス主体へ
            float crackDecay = regularity < 0.45f
                ? MathEx.Clamp(tPlus * 0.18f, 0.0004f, 0.0032f)
                : MathEx.Clamp(tPlus * 0.25f, 0.0005f, 0.0055f);
            float crackCenterHz = regularity < 0.45f
                ? MathEx.Clamp(2600f * energyFreqScale * rng.Range(0.70f, 1.35f), 700f, sr * 0.34f)
                : MathEx.Clamp(950f * energyFreqScale * rng.Range(0.85f, 1.15f), 260f, sr * 0.28f);
            var crackBp = new SvfFilter();
            crackBp.SetCoefficients(crackCenterHz, regularity < 0.45f ? 1.4f : 1.1f, sr);

            // 焚き火のパチパチは全パルスではなく一部に鋭く乗せることで白雑音化を防ぐ
            bool emitSharpCrackle = regularity >= 0.45f || rng.NextFloat() < 0.42f;
            float crackWeight = emitSharpCrackle ? MathEx.Lerp(0.68f, 0.09f, regularity) * crackleMix : 0f;

            // パルス低中域ボディ（基本波＋2次倍音でエンジンらしい厚みと唸りを出す）
            float bodyHz = MathEx.Clamp((0.68f / Math.Max(0.0015f, tPlus)) * energyFreqScale * 0.45f, 38f, 260f);
            float bodyWeight = MathEx.Lerp(0.06f, 0.48f, regularity) * MathEx.Lerp(1.0f, 0.68f, resSup);
            float bodyPhase = 0f;

            for (int k = 0; k < len; k++)
            {
                float t = k * invSr;
                float tau = t / tPlus;
                float attack = t < riseSec ? (0.5f - 0.5f * (float)Math.Cos(Math.PI * t / Math.Max(1e-6f, riseSec))) : 1.0f;
                float friedlander = attack * (1.0f - tau) * (float)Math.Exp(-decayB * tau);

                float bodyEnv = (float)Math.Exp(-t / Math.Max(0.002f, tPlus * 2.3f));
                bodyPhase += 2.0f * (float)Math.PI * bodyHz * invSr;
                if (bodyPhase > 2.0f * (float)Math.PI) bodyPhase -= 2.0f * (float)Math.PI;
                // 準周期モードでは 2 次倍音を少し加えて気筒燃焼の太い唸りを補強
                float body = ((float)Math.Sin(bodyPhase) + regularity * 0.32f * (float)Math.Sin(bodyPhase * 2.0f)) * bodyEnv * bodyWeight;

                float crack = 0f;
                if (crackWeight > 1e-4f && t < crackDecay * 6.5f)
                {
                    float w = rng.NextGaussian();
                    crack = crackBp.ProcessBandPass(w) * (float)Math.Exp(-t / crackDecay) * crackWeight;
                }

                float s = ((friedlander * 0.72f + body) * pulseMix + crack) * amp;
                if (MathEx.IsFinite(s))
                {
                    buffer[startIdx + k] += s;
                }
            }
        }

    }

    /// <summary>
    /// 連続燃焼（ランダム焚き火・準周期燃焼等）をスライダー連続操作に遅延ゼロで追従させる
    /// 純粋 C# リアルタイムストリーマー（GC ゼロ・ロックフリー・ゼロバイアス汎用物理モデル）。
    /// <see cref="CombustionSynthesizer"/> の連続モデル（Friedlander 圧力パルス＋減衰ボディ＋
    /// バンドパス鋭クラックル＋2 次 SVF 乱流燃焼ノイズ＋DC 除去）と同一の物理方程式を
    /// 毎サンプル指数スムージング付きでブロック合成する。
    /// </summary>
    public sealed class RealtimeCombustionStreamer
    {
        private const float DenormalGuard = 1e-24f;
        private const float NominalOutputScale = 0.54f;

        private struct PulseVoice
        {
            public bool Active;
            public int SampleIndex;
            public int LengthSamples;
            public float TPlus;
            public float RiseSec;
            public float DecayB;
            public float Amp;
            public float GainL;
            public float GainR;
            public float PulseMix;
            public float Regularity;
            public float BodyHz;
            public float BodyWeight;
            public float BodyPhase;
            public float CrackWeight;
            public float CrackDecay;
            public SvfFilter CrackBp;
            public FastDeterministicRng Rng;
        }

        private readonly PulseVoice[] _voices;
        private FastDeterministicRng _rng;
        private int _sampleRate;
        private double _samplesUntilNextPulse;
        private double _cycleTimeSec;
        private int _filterUpdateCountdown;
        private float _slowModAlpha;
        private float _fastModAlpha;
        private float _turbHpAlpha;
        private float _dcAlpha;
        private float _startupGain;
        private bool _smoothingInitialized;

        // 乱流燃焼ベッド用フィルタ・変調器（ステレオ L/R 2 系統）
        private SvfFilter _prePinkLpL;
        private SvfFilter _prePinkLpR;
        private SvfFilter _rumbleSvfL;
        private SvfFilter _rumbleSvfR;
        private SvfFilter _midSvfL;
        private SvfFilter _midSvfR;
        private float _slowModL;
        private float _slowModR;
        private float _fastModL;
        private float _fastModR;
        private float _turbHpStateL;
        private float _turbHpStateR;
        private float _dcStateL;
        private float _dcStateR;

        // UI スレッドからロックフリーで書き込む目標物理パラメータ
        private volatile float _targetEnergyJ = 28f;
        private volatile float _targetRateStartHz = 5.5f;
        private volatile float _targetRateEndHz = 6.5f;
        private volatile float _targetRegularity = 0f;
        private volatile float _targetExpansionMs = 14f;
        private volatile float _targetTurbulenceMix = 0.62f;
        private volatile float _targetPulseMix = 0.65f;
        private volatile float _targetCrackleMix = 0.65f;
        private volatile float _targetResSup = 0f;
        private volatile float _targetStereoWidth = 0.85f;
        private volatile float _targetMasterGain = 1.0f;
        private volatile float _targetCycleDurationSec = 6.0f;

        // オーディオスレッド専有の平滑化済みパラメータ（ジッパーノイズ防止）
        private float _sEnergyJ;
        private float _sRateStartHz;
        private float _sRateEndHz;
        private float _sRegularity;
        private float _sExpansionMs;
        private float _sTurbulenceMix;
        private float _sPulseMix;
        private float _sCrackleMix;
        private float _sResSup;
        private float _sStereoWidth;
        private float _sMasterGain;

        public bool IsReady => true;
        public int ActiveVoiceCount { get; private set; }

        public RealtimeCombustionStreamer(int seed, int initialSampleRate = 48000, int maxVoices = 48)
        {
            _voices = new PulseVoice[MathEx.Clamp(maxVoices, 8, 96)];
            _sampleRate = MathEx.Clamp(initialSampleRate, 8000, 192000);
            ResetState(seed);
        }

        public void ResetState(int seed)
        {
            _rng = new FastDeterministicRng(seed ^ 0x2F6E2B1);
            for (int i = 0; i < _voices.Length; i++)
                _voices[i].Active = false;

            _samplesUntilNextPulse = Math.Max(32.0, 0.008 * _sampleRate);
            _cycleTimeSec = 0.0;
            _filterUpdateCountdown = 0;
            _slowModAlpha = _fastModAlpha = _turbHpAlpha = _dcAlpha = 0f;
            _startupGain = 0f;
            _smoothingInitialized = false;

            _prePinkLpL = default;
            _prePinkLpR = default;
            _rumbleSvfL = default;
            _rumbleSvfR = default;
            _midSvfL = default;
            _midSvfR = default;
            _slowModL = _slowModR = 0f;
            _fastModL = _fastModR = 0f;
            _turbHpStateL = _turbHpStateR = 0f;
            _dcStateL = _dcStateR = 0f;
            ActiveVoiceCount = 0;
        }

        /// <summary>
        /// UI スレッドからロックフリーで連続燃焼パラメータを更新する。
        /// </summary>
        public void UpdateParams(
            CombustionParams parameters,
            float resonanceSuppression,
            float stereoWidth,
            float masterGain,
            float cycleDurationSec = 6.0f)
        {
            CombustionParams p = parameters ?? new CombustionParams();
            _targetEnergyJ = MathEx.Clamp(MathEx.Sanitize(p.ReleaseEnergyJ, 28f), 0.1f, 1e6f);
            _targetRateStartHz = MathEx.Clamp(MathEx.Sanitize(p.PulseRateStartHz, 5.5f), 0.25f, 300f);
            _targetRateEndHz = MathEx.Clamp(MathEx.Sanitize(p.PulseRateEndHz, _targetRateStartHz), 0.25f, 300f);
            _targetRegularity = MathEx.Clamp01(MathEx.Sanitize(p.Regularity, 0f));
            _targetExpansionMs = MathEx.Clamp(MathEx.Sanitize(p.ExpansionMs, 14f), 0.5f, 500f);
            _targetTurbulenceMix = MathEx.Clamp01(MathEx.Sanitize(p.TurbulenceMix, 0.62f));
            _targetPulseMix = MathEx.Clamp01(MathEx.Sanitize(p.PulseMix, 0.65f));
            _targetCrackleMix = MathEx.Clamp01(MathEx.Sanitize(p.CrackleMix, 0.65f));
            _targetResSup = MathEx.Clamp01(MathEx.Sanitize(resonanceSuppression, 0f));
            _targetStereoWidth = MathEx.Clamp01(MathEx.Sanitize(stereoWidth, 0.85f));
            _targetMasterGain = MathEx.Clamp(MathEx.Sanitize(masterGain, 1.0f), 0f, 4.0f);
            _targetCycleDurationSec = MathEx.Clamp(MathEx.Sanitize(cycleDurationSec, 6.0f), 0.5f, 60.0f);
        }

        public void RenderBlock(Span<float> interleavedOutput, int channels, int sampleRate)
        {
            if (interleavedOutput.Length == 0 || channels <= 0) return;

            int sr = MathEx.Clamp(sampleRate, 8000, 192000);
            if (sr != _sampleRate)
            {
                _sampleRate = sr;
                _filterUpdateCountdown = 0;
            }

            int frames = interleavedOutput.Length / channels;
            if (frames <= 0) return;

            // ロックフリーで目標値をスナップショット
            float tEnergyJ = _targetEnergyJ;
            float tRateStart = _targetRateStartHz;
            float tRateEnd = _targetRateEndHz;
            float tReg = _targetRegularity;
            float tExpMs = _targetExpansionMs;
            float tTurbMix = _targetTurbulenceMix;
            float tPulseMix = _targetPulseMix;
            float tCrackMix = _targetCrackleMix;
            float tResSup = _targetResSup;
            float tStereoWidth = channels >= 2 ? _targetStereoWidth : 0f;
            float tMasterGain = _targetMasterGain;
            float cycleDur = _targetCycleDurationSec;

            if (!_smoothingInitialized)
            {
                _sEnergyJ = tEnergyJ;
                _sRateStartHz = tRateStart;
                _sRateEndHz = tRateEnd;
                _sRegularity = tReg;
                _sExpansionMs = tExpMs;
                _sTurbulenceMix = tTurbMix;
                _sPulseMix = tPulseMix;
                _sCrackleMix = tCrackMix;
                _sResSup = tResSup;
                _sStereoWidth = tStereoWidth;
                _sMasterGain = tMasterGain;
                _smoothingInitialized = true;
                _filterUpdateCountdown = 0;
            }

            float invSr = 1.0f / sr;
            float paramSmooth = 1.0f - (float)Math.Exp(-1.0 / (0.015 * sr));
            float startupStep = 1.0f / Math.Max(1f, 0.012f * sr);

            for (int f = 0; f < frames; f++)
            {
                _sEnergyJ += paramSmooth * (tEnergyJ - _sEnergyJ);
                _sRateStartHz += paramSmooth * (tRateStart - _sRateStartHz);
                _sRateEndHz += paramSmooth * (tRateEnd - _sRateEndHz);
                _sRegularity += paramSmooth * (tReg - _sRegularity);
                _sExpansionMs += paramSmooth * (tExpMs - _sExpansionMs);
                _sTurbulenceMix += paramSmooth * (tTurbMix - _sTurbulenceMix);
                _sPulseMix += paramSmooth * (tPulseMix - _sPulseMix);
                _sCrackleMix += paramSmooth * (tCrackMix - _sCrackleMix);
                _sResSup += paramSmooth * (tResSup - _sResSup);
                _sStereoWidth += paramSmooth * (tStereoWidth - _sStereoWidth);
                _sMasterGain += paramSmooth * (tMasterGain - _sMasterGain);

                if (_startupGain < 1.0f)
                {
                    _startupGain += startupStep;
                    if (_startupGain > 1.0f) _startupGain = 1.0f;
                }

                float energyFreqScale = MathEx.Clamp((float)Math.Pow(120.0 / Math.Max(0.1f, _sEnergyJ), 0.22), 0.22f, 2.8f);
                // 物理エネルギー（熱放出率）の平方根則 (p ∝ √E) で乱流・過渡パルスを同一比率スケーリング
                float energyAmp = MathEx.Clamp((float)Math.Pow(Math.Max(0.1f, _sEnergyJ) / 120.0, 0.50), 0.20f, 2.4f);

                _cycleTimeSec += invSr;
                if (_cycleTimeSec >= cycleDur) _cycleTimeSec -= cycleDur;
                float cycleU = 0.5f - 0.5f * (float)Math.Cos(2.0 * Math.PI * (_cycleTimeSec / Math.Max(0.5f, cycleDur)));
                float instRate = MathEx.Lerp(_sRateStartHz, _sRateEndHz, cycleU);
                float safeRate = Math.Max(0.25f, instRate);

                // 急激にレートを上げた場合も次パルス待機を即座に追従させる
                double maxWaitSamples = (2.5 / safeRate) * sr;
                if (_samplesUntilNextPulse > maxWaitSamples)
                    _samplesUntilNextPulse = maxWaitSamples;

                _samplesUntilNextPulse -= 1.0;
                if (_samplesUntilNextPulse <= 0.0)
                {
                    if (_sPulseMix > 1e-4f || _sCrackleMix > 1e-4f)
                    {
                        SpawnPulseVoice(
                            sr,
                            safeRate,
                            energyFreqScale,
                            energyAmp,
                            _sRegularity,
                            _sExpansionMs * 0.001f,
                            _sPulseMix,
                            _sCrackleMix,
                            _sResSup,
                            _sStereoWidth);
                    }

                    float timingJitterStd = MathEx.Lerp(0.28f, 0.016f, _sRegularity);
                    float periodicBlend = (float)Math.Pow(_sRegularity, 0.7);
                    float uRand = Math.Max(1e-6f, 1.0f - _rng.NextFloat());
                    float dtPoisson = (float)(-Math.Log(uRand) / safeRate);
                    float dtPeriodic = (1.0f / safeRate) * MathEx.Clamp(1.0f + _rng.NextGaussian() * timingJitterStd, 0.70f, 1.30f);
                    float dt = Math.Max(0.0014f, MathEx.Lerp(dtPoisson, dtPeriodic, periodicBlend));
                    _samplesUntilNextPulse = dt * sr;
                }

                // 1. アクティブな燃焼パルス・クラックルボイスを加算
                float sumL = 0f;
                float sumR = 0f;
                int activeCount = 0;
                for (int v = 0; v < _voices.Length; v++)
                {
                    if (!_voices[v].Active) continue;
                    activeCount++;
                    float vs = StepPulseVoice(ref _voices[v], invSr);
                    sumL += vs * _voices[v].GainL;
                    sumR += vs * _voices[v].GainR;
                }
                ActiveVoiceCount = activeCount;

                // 2. 連続乱流燃焼ベッドと DC 除去のフィルタ係数を 32 サンプルごとに更新
                if (_filterUpdateCountdown <= 0)
                {
                    _filterUpdateCountdown = 32;
                    float preHz = MathEx.Clamp(780f * energyFreqScale, 240f, 1800f);
                    float rumHz = MathEx.Clamp(155f * energyFreqScale, 48f, 420f);
                    float midHz = MathEx.Clamp(420f * energyFreqScale, 140f, 1100f);
                    _prePinkLpL.SetCoefficients(preHz, 0.62f, sr);
                    _prePinkLpR.SetCoefficients(preHz, 0.62f, sr);
                    _rumbleSvfL.SetCoefficients(rumHz, 0.72f, sr);
                    _rumbleSvfR.SetCoefficients(rumHz, 0.72f, sr);
                    _midSvfL.SetCoefficients(midHz, 0.95f, sr);
                    _midSvfR.SetCoefficients(midHz, 0.95f, sr);
                    _slowModAlpha = DspPrimitives.ComputeOnePoleAlpha(MathEx.Lerp(1.5f, 4.2f, _sRegularity), sr);
                    _fastModAlpha = DspPrimitives.ComputeOnePoleAlpha(MathEx.Lerp(6.5f, 15.0f, _sRegularity), sr);
                    _turbHpAlpha = DspPrimitives.ComputeOnePoleAlpha(MathEx.Lerp(95f, 28f, _sRegularity), sr);
                    _dcAlpha = DspPrimitives.ComputeOnePoleAlpha(MathEx.Lerp(78f, 18f, _sRegularity), sr);
                }
                _filterUpdateCountdown--;

                if (_sTurbulenceMix > 1e-4f)
                {
                    float modDepth = MathEx.Lerp(0.62f, 0.14f, _sRegularity);
                    float regularityNoiseAtten = MathEx.Lerp(1.0f, 0.42f, _sRegularity);
                    float turbGain = MathEx.Lerp(0.15f, 0.24f, _sRegularity) * _sTurbulenceMix * energyAmp * regularityNoiseAtten;
                    float rumbleWeight = MathEx.Lerp(0.35f, 1.35f, _sRegularity);
                    float midWeight = MathEx.Lerp(0.55f, 0.38f, _sRegularity);
                    float rateBoost = MathEx.Clamp(0.75f + (float)Math.Sqrt(Math.Max(0.0, instRate)) * 0.06f, 0.75f, 1.35f);

                    float wCommon = _rng.NextGaussian();
                    float wSide = _rng.NextGaussian();
                    float sideAmt = _sStereoWidth * 0.42f;
                    float commonAmt = (float)Math.Sqrt(Math.Max(0.1, 1.0 - sideAmt * sideAmt));
                    float wL = wCommon * commonAmt + wSide * sideAmt;
                    float wR = wCommon * commonAmt - wSide * sideAmt;

                    float warmL = _prePinkLpL.ProcessLowPass(wL);
                    float rumL = _rumbleSvfL.ProcessLowPass(warmL);
                    float midL = _midSvfL.ProcessBandPass(warmL);

                    float warmR = _prePinkLpR.ProcessLowPass(wR);
                    float rumR = _rumbleSvfR.ProcessLowPass(warmR);
                    float midR = _midSvfR.ProcessBandPass(warmR);

                    float smInL = _rng.NextGaussian();
                    float fmInL = _rng.NextGaussian();
                    float smInR = MathEx.Lerp(smInL, _rng.NextGaussian(), _sStereoWidth * 0.55f);
                    float fmInR = MathEx.Lerp(fmInL, _rng.NextGaussian(), _sStereoWidth * 0.55f);

                    _slowModL += _slowModAlpha * (smInL - _slowModL);
                    _fastModL += _fastModAlpha * (fmInL - _fastModL);
                    _slowModR += _slowModAlpha * (smInR - _slowModR);
                    _fastModR += _fastModAlpha * (fmInR - _fastModR);
                    if (Math.Abs(_slowModL) < DenormalGuard) _slowModL = 0f;
                    if (Math.Abs(_fastModL) < DenormalGuard) _fastModL = 0f;
                    if (Math.Abs(_slowModR) < DenormalGuard) _slowModR = 0f;
                    if (Math.Abs(_fastModR) < DenormalGuard) _fastModR = 0f;

                    float envModL = MathEx.Clamp(1.0f + (_slowModL * 2.4f + _fastModL * 0.9f) * modDepth, 0.22f, 2.0f);
                    float envModR = MathEx.Clamp(1.0f + (_slowModR * 2.4f + _fastModR * 0.9f) * modDepth, 0.22f, 2.0f);

                    float tL = (rumL * rumbleWeight + midL * midWeight) * envModL * rateBoost * turbGain;
                    float tR = (rumR * rumbleWeight + midR * midWeight) * envModR * rateBoost * turbGain;

                    _turbHpStateL += _turbHpAlpha * (tL - _turbHpStateL);
                    _turbHpStateR += _turbHpAlpha * (tR - _turbHpStateR);
                    if (Math.Abs(_turbHpStateL) < DenormalGuard) _turbHpStateL = 0f;
                    if (Math.Abs(_turbHpStateR) < DenormalGuard) _turbHpStateR = 0f;

                    sumL += tL - _turbHpStateL;
                    sumR += tR - _turbHpStateR;
                }

                // 3. DC / 超低域除去・ゲイン適用・滑らかなソフトリミッター（クリップ完全防止）
                _dcStateL += _dcAlpha * (sumL - _dcStateL);
                _dcStateR += _dcAlpha * (sumR - _dcStateR);
                if (Math.Abs(_dcStateL) < DenormalGuard) _dcStateL = 0f;
                if (Math.Abs(_dcStateR) < DenormalGuard) _dcStateR = 0f;

                float scale = NominalOutputScale * _sMasterGain * _startupGain;
                float outL = SoftLimit((sumL - _dcStateL) * scale);
                float outR = SoftLimit((sumR - _dcStateR) * scale);

                if (channels == 1)
                {
                    interleavedOutput[f] = 0.5f * (outL + outR);
                }
                else
                {
                    int idx = f * channels;
                    interleavedOutput[idx] = outL;
                    interleavedOutput[idx + 1] = outR;
                    for (int c = 2; c < channels; c++)
                        interleavedOutput[idx + c] = 0f;
                }
            }
        }

        private void SpawnPulseVoice(
            int sr,
            float safeRate,
            float energyFreqScale,
            float energyAmp,
            float regularity,
            float expSec,
            float pulseMix,
            float crackleMix,
            float resSup,
            float stereoWidth)
        {
            int slot = -1;
            int oldestIdx = 0;
            int oldestAge = -1;
            for (int i = 0; i < _voices.Length; i++)
            {
                if (!_voices[i].Active)
                {
                    slot = i;
                    break;
                }
                if (_voices[i].SampleIndex > oldestAge)
                {
                    oldestAge = _voices[i].SampleIndex;
                    oldestIdx = i;
                }
            }
            if (slot < 0) slot = oldestIdx;

            float ampJitter = MathEx.Lerp(0.72f, 0.09f, regularity);
            float widthJitter = MathEx.Lerp(0.45f, 0.06f, regularity);
            float periodSec = 1.0f / safeRate;
            float maxPulseTPlus = MathEx.Clamp(periodSec * 0.42f, 0.0005f, 0.08f);
            float tPlus = Math.Min(MathEx.Clamp(expSec * 0.55f, 0.0006f, 0.08f), maxPulseTPlus);
            tPlus *= MathEx.Clamp(1.0f + _rng.Range(-widthJitter, widthJitter), 0.45f, 1.65f);

            float pulseAmp = MathEx.Clamp(1.0f + _rng.Range(-ampJitter, ampJitter), 0.2f, 1.85f);
            float densityNorm = 1.0f / (float)Math.Sqrt(Math.Max(1.0, safeRate * 0.12));
            float finalAmp = pulseAmp * energyAmp * MathEx.Clamp(densityNorm, 0.24f, 1.0f);

            float pan = _rng.Range(-1f, 1f) * stereoWidth * MathEx.Lerp(0.75f, 0.20f, regularity);
            float angle = (pan * 0.5f + 0.5f) * (float)(Math.PI * 0.5);
            float gainL = (float)Math.Cos(angle) * 1.41421356f;
            float gainR = (float)Math.Sin(angle) * 1.41421356f;

            float crackDecay = regularity < 0.45f
                ? MathEx.Clamp(tPlus * 0.18f, 0.0004f, 0.0032f)
                : MathEx.Clamp(tPlus * 0.25f, 0.0005f, 0.0055f);
            float crackCenterHz = regularity < 0.45f
                ? MathEx.Clamp(2600f * energyFreqScale * _rng.Range(0.70f, 1.35f), 700f, sr * 0.34f)
                : MathEx.Clamp(950f * energyFreqScale * _rng.Range(0.85f, 1.15f), 260f, sr * 0.28f);

            bool emitSharpCrackle = regularity >= 0.45f || _rng.NextFloat() < 0.42f;
            float crackWeight = emitSharpCrackle ? MathEx.Lerp(0.68f, 0.09f, regularity) * crackleMix : 0f;

            float bodyHz = MathEx.Clamp((0.68f / Math.Max(0.0015f, tPlus)) * energyFreqScale * 0.45f, 38f, 260f);
            float bodyWeight = MathEx.Lerp(0.06f, 0.48f, regularity) * MathEx.Lerp(1.0f, 0.68f, resSup);

            float pulseDur = Math.Min(tPlus * 7.5f, 0.35f);
            int lenSamples = Math.Max(8, (int)(pulseDur * sr));

            ref PulseVoice voice = ref _voices[slot];
            voice.Active = true;
            voice.SampleIndex = 0;
            voice.LengthSamples = lenSamples;
            voice.TPlus = tPlus;
            voice.RiseSec = MathEx.Clamp(tPlus * 0.18f, 0.00022f, 0.0025f);
            voice.DecayB = MathEx.Lerp(2.75f, 1.65f, regularity);
            voice.Amp = finalAmp;
            voice.GainL = gainL;
            voice.GainR = gainR;
            voice.PulseMix = pulseMix;
            voice.Regularity = regularity;
            voice.BodyHz = bodyHz;
            voice.BodyWeight = bodyWeight;
            voice.BodyPhase = 0f;
            voice.CrackWeight = crackWeight;
            voice.CrackDecay = crackDecay;
            voice.CrackBp = default;
            voice.CrackBp.SetCoefficients(crackCenterHz, regularity < 0.45f ? 1.4f : 1.1f, sr);
            voice.Rng = new FastDeterministicRng((int)(_rng.NextFloat() * 1e7f) ^ (slot * 7919 + 31337));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float StepPulseVoice(ref PulseVoice voice, float invSr)
        {
            int k = voice.SampleIndex;
            if (k >= voice.LengthSamples)
            {
                voice.Active = false;
                return 0f;
            }
            voice.SampleIndex = k + 1;

            float t = k * invSr;
            float tau = t / voice.TPlus;
            float attack = t < voice.RiseSec
                ? (0.5f - 0.5f * (float)Math.Cos(Math.PI * t / Math.Max(1e-6f, voice.RiseSec)))
                : 1.0f;
            float friedlander = attack * (1.0f - tau) * (float)Math.Exp(-voice.DecayB * tau);

            float bodyEnv = (float)Math.Exp(-t / Math.Max(0.002f, voice.TPlus * 2.3f));
            voice.BodyPhase += 2.0f * (float)Math.PI * voice.BodyHz * invSr;
            if (voice.BodyPhase > 2.0f * (float)Math.PI) voice.BodyPhase -= 2.0f * (float)Math.PI;
            float body = ((float)Math.Sin(voice.BodyPhase) + voice.Regularity * 0.32f * (float)Math.Sin(voice.BodyPhase * 2.0f)) * bodyEnv * voice.BodyWeight;

            float crack = 0f;
            if (voice.CrackWeight > 1e-4f && t < voice.CrackDecay * 6.5f)
            {
                // 0.45ms のコサイン立ち上がりで乾燥したパチッ感を保ちつつ不連続スパイクを完全防止
                float cAtk = t < 0.00045f ? (0.5f - 0.5f * (float)Math.Cos(Math.PI * t / 0.00045f)) : 1.0f;
                float w = voice.Rng.NextGaussian();
                crack = voice.CrackBp.ProcessBandPass(w) * cAtk * (float)Math.Exp(-t / voice.CrackDecay) * voice.CrackWeight;
            }

            float s = ((friedlander * 0.72f + body) * voice.PulseMix + crack) * voice.Amp;
            return MathEx.IsFinite(s) ? s : 0f;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float SoftLimit(float x)
        {
            if (!MathEx.IsFinite(x)) return 0f;
            const float knee = 0.72f;
            const float range = 0.17f; // 天井 0.89f (-1.01 dBFS)
            float ax = x < 0f ? -x : x;
            if (ax <= knee) return x;
            float excess = (ax - knee) / range;
            float limited = knee + range * (float)Math.Tanh(excess);
            return x < 0f ? -limited : limited;
        }
    }
}
