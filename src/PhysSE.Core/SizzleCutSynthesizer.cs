using System;
using System.Runtime.CompilerServices;

namespace PhysSE.Core
{
    /// <summary>
    /// 油ハネ・蒸気ジュージュー音および脆性繊維切断 (SizzleCut) の物理ベース決定論的合成器。
    /// 以下の 4 要素を独立して（単体でも合成でも）生成可能：
    /// 1. 油ハネ・マイクロ気泡破裂 (SizzleMix): 高密度・極短パチパチ気泡（魚を焼く・揚げ物）
    /// 2. 蒸気シュー音 (SteamMix): 緩やかに揺らぐ中高域の蒸発気流
    /// 3. 繊維マイクロ破断 (CutMix): 野菜・食材の細胞壁を刃が断ち切る「ザクッ・シャキッ」
    /// 4. まな板インパクト (BoardImpactMix): 切断直後に刃が木製まな板に当たる「トンッ」
    /// </summary>
    public static class SizzleCutSynthesizer
    {
        private const float DenormalGuard = 1e-24f;

        public static void Synthesize(
            float[] monoBuffer,
            int sampleRate,
            SizzleCutParams parameters,
            int seed,
            float resonanceSuppression = 0f)
        {
            if (monoBuffer == null || monoBuffer.Length == 0) return;

            int sr = MathEx.Clamp(sampleRate, 8000, 192000);
            SizzleCutParams p = parameters ?? new SizzleCutParams();
            float resSup = MathEx.Clamp01(MathEx.Sanitize(resonanceSuppression, 0f));

            float intensity = MathEx.Clamp01(MathEx.Sanitize(p.Intensity, 0.7f));
            float crispness = MathEx.Clamp01(MathEx.Sanitize(p.Crispness, 0.65f));
            float popRateHz = MathEx.Clamp(MathEx.Sanitize(p.PopRateHz, 85f), 0f, 350f);
            int chopCount = MathEx.Clamp(p.ChopCount, 1, 16);
            float tempo = MathEx.Clamp(MathEx.Sanitize(p.TempoScale, 1.0f), 0.35f, 3.0f);

            float sizzleMix = MathEx.Clamp01(MathEx.Sanitize(p.SizzleMix, 0f));
            float steamMix = MathEx.Clamp01(MathEx.Sanitize(p.SteamMix, 0f));
            float cutMix = MathEx.Clamp01(MathEx.Sanitize(p.CutMix, 0f));
            float boardMix = MathEx.Clamp01(MathEx.Sanitize(p.BoardImpactMix, 0f));

            if (sizzleMix <= 1e-4f && steamMix <= 1e-4f && cutMix <= 1e-4f && boardMix <= 1e-4f) return;

            int n = monoBuffer.Length;
            float invSr = 1.0f / sr;
            float durationSec = n * invSr;

            // --- 1. 油ハネ・マイクロ気泡破裂（魚を焼くパチパチ・ジュージュー） ---
            if (sizzleMix > 1e-4f && popRateHz > 0.5f)
            {
                var sizzleRng = new DeterministicRng(unchecked(seed ^ 0x6C83A1B9));
                float tCur = 0.003f;
                int maxPops = Math.Min(60000, Math.Max(32, (int)(popRateHz * durationSec * 2.5f) + 64));
                int count = 0;

                while (tCur < durationSec - 0.005f && count < maxPops)
                {
                    int idx = (int)(tCur * sr);
                    bool isBigPop = sizzleRng.NextFloat() < (0.10f + 0.08f * intensity);
                    float popFreq = isBigPop
                        ? MathEx.Clamp(sizzleRng.Range(1800f, 4200f) * (0.85f + 0.3f * crispness), 1200f, sr * 0.40f)
                        : MathEx.Clamp(sizzleRng.Range(3500f, 8200f) * (0.85f + 0.3f * crispness), 2000f, sr * 0.42f);
                    float popDecay = isBigPop ? sizzleRng.Range(0.0012f, 0.0034f) : sizzleRng.Range(0.00025f, 0.00095f);
                    float popAmp = (isBigPop ? sizzleRng.Range(0.55f, 1.15f) : sizzleRng.Range(0.14f, 0.48f)) * (0.55f + 0.65f * intensity) * sizzleMix;

                    AddMicroBubblePop(monoBuffer, sr, idx, popFreq, popDecay, popAmp, sizzleRng);

                    float u = Math.Max(1e-6f, 1.0f - sizzleRng.NextFloat());
                    float dt = (float)(-Math.Log(u) / Math.Max(1.0f, popRateHz));
                    tCur += Math.Max(0.0003f, dt);
                    count++;
                }
            }

            // --- 2. 蒸発・加熱蒸気シュー音（焼き魚のジュワァァ下地） ---
            if (steamMix > 1e-4f)
            {
                var steamRng = new DeterministicRng(unchecked(seed ^ 0x3A91C4D7));
                var hp = new SvfFilter();
                var bp1 = new SvfFilter();
                var bp2 = new SvfFilter();
                hp.SetCoefficients(1600f, 0.65f, sr);
                bp1.SetCoefficients(MathEx.Clamp(3200f * (0.8f + 0.4f * crispness), 1800f, sr * 0.38f), 0.95f, sr);
                bp2.SetCoefficients(MathEx.Clamp(5800f * (0.85f + 0.3f * crispness), 2800f, sr * 0.41f), 1.15f, sr);

                float modAlpha = DspPrimitives.ComputeOnePoleAlpha(2.8f, sr);
                float modState = 0f;
                int fadeSamples = Math.Min(n / 8, (int)(0.025f * sr));

                for (int i = 0; i < n; i++)
                {
                    modState += modAlpha * (steamRng.NextGaussian() - modState);
                    if (Math.Abs(modState) < DenormalGuard) modState = 0f;
                    float env = MathEx.Clamp(0.85f + modState * 0.65f, 0.35f, 1.45f);
                    if (i < fadeSamples) env *= (float)i / Math.Max(1, fadeSamples);
                    else if (i >= n - fadeSamples) env *= (float)(n - 1 - i) / Math.Max(1, fadeSamples);

                    float w = steamRng.NextGaussian();
                    float h = hp.ProcessHighPass(w);
                    float s = (bp1.ProcessBandPass(h) * 0.65f + bp2.ProcessBandPass(h) * 0.50f) * env * (0.14f + 0.14f * intensity) * steamMix;
                    if (MathEx.IsFinite(s)) monoBuffer[i] += s;
                }
            }

            // --- 3 & 4. 脆性繊維の切断（包丁で野菜を切る「ザクッ」）＋ まな板着地（「トンッ」） ---
            // ステム合算と丸め順を揃えるため、切断音とまな板音は DC 除去後に加算する。
            float[] boardBuffer = cutMix > 1e-4f && boardMix > 1e-4f ? new float[n] : monoBuffer;
            if (cutMix > 1e-4f || boardMix > 1e-4f)
            {
                var chopSchedRng = new DeterministicRng(unchecked(seed ^ 0x51F4B2C3));
                Span<float> chopTimes = stackalloc float[chopCount];
                Span<float> sliceDurations = stackalloc float[chopCount];
                float targetSpacing = MathEx.Clamp(0.34f / tempo, 0.08f, 1.2f);
                float maxUsable = Math.Max(0.12f, durationSec - 0.08f);
                float spacing = chopCount > 1 ? Math.Min(targetSpacing, maxUsable / chopCount) : 0f;
                float latestChop = Math.Max(0f, durationSec - 0.08f);

                for (int c = 0; c < chopCount; c++)
                {
                    float scheduledTime = chopCount == 1
                        ? 0.02f
                        : 0.02f + c * spacing + chopSchedRng.Range(-spacing * 0.08f, spacing * 0.08f);
                    chopTimes[c] = MathEx.Clamp(scheduledTime, Math.Min(0.008f, latestChop), latestChop);
                    sliceDurations[c] = MathEx.Clamp(0.048f / tempo * chopSchedRng.Range(0.82f, 1.18f), 0.018f, 0.12f);
                }

                for (int c = 0; c < chopCount; c++)
                {
                    float tChop = chopTimes[c];
                    float sliceDur = sliceDurations[c];

                    // 3. 繊維の連続マイクロ破断（ザクッ・シャキッ）
                    if (cutMix > 1e-4f)
                    {
                        int sliceStart = (int)(tChop * sr);
                        var cutRng = new DeterministicRng(unchecked(seed ^ 0x19E7A621 ^ (c * (int)0x9E3779B1)));
                        SynthesizeFibrousSlice(monoBuffer, sr, sliceStart, sliceDur, crispness, intensity, cutMix, cutRng);
                    }

                    // 4. まな板（硬木）への刃の着地インパクト（トンッ）
                    if (boardMix > 1e-4f)
                    {
                        int boardIdx = (int)((tChop + sliceDur * 0.88f) * sr);
                        var boardRng = new DeterministicRng(unchecked(seed ^ 0x4D28F913 ^ (c * (int)0x85EBCA6B)));
                        SynthesizeCuttingBoardThud(boardBuffer, sr, boardIdx, intensity, boardMix, resSup, boardRng);
                    }
                }
            }

            // DC 除去
            float dcAlpha = DspPrimitives.ComputeOnePoleAlpha(22f, sr);
            RemoveDc(monoBuffer, dcAlpha);
            if (boardBuffer != monoBuffer)
            {
                RemoveDc(boardBuffer, dcAlpha);
                for (int i = 0; i < n; i++) monoBuffer[i] += boardBuffer[i];
            }
        }

        private static void RemoveDc(float[] monoBuffer, float dcAlpha)
        {
            float dcState = 0f;
            for (int i = 0; i < monoBuffer.Length; i++)
            {
                float s = monoBuffer[i];
                dcState += dcAlpha * (s - dcState);
                if (Math.Abs(dcState) < DenormalGuard) dcState = 0f;
                monoBuffer[i] = MathEx.IsFinite(s - dcState) ? (s - dcState) : 0f;
            }
        }

        private static void AddMicroBubblePop(
            float[] buffer,
            int sr,
            int startIdx,
            float freqHz,
            float decaySec,
            float amp,
            DeterministicRng rng)
        {
            if (startIdx < 0 || startIdx >= buffer.Length) return;
            float invSr = 1.0f / sr;
            int len = Math.Min(buffer.Length - startIdx, Math.Max(4, (int)(decaySec * 6.5f * sr)));
            float ph = 0f;
            float w = 2f * (float)Math.PI * freqHz * invSr;
            float lpAlpha = DspPrimitives.ComputeOnePoleAlpha(MathEx.Clamp(freqHz * 1.45f, 1800f, sr * 0.25f), sr);
            float nLp = 0f;
            for (int i = 0; i < len; i++)
            {
                float t = i * invSr;
                float env = (float)Math.Exp(-t / decaySec);
                int atk = Math.Max(4, (int)(0.00010f * sr));
                if (i < atk) env *= (float)(i + 1) / atk;
                // 気泡破裂の鋭い正圧スパイク＋高域リンギング
                nLp += lpAlpha * (rng.NextGaussian() - nLp);
                float s = ((float)Math.Sin(ph) * 0.55f + nLp * 0.45f) * env * amp * 0.36f;
                ph += w;
                if (MathEx.IsFinite(s)) buffer[startIdx + i] += s;
            }
        }

        private static void SynthesizeFibrousSlice(
            float[] buffer,
            int sr,
            int startIdx,
            float sliceDurSec,
            float crispness,
            float intensity,
            float cutMix,
            DeterministicRng rng)
        {
            if (startIdx < 0 || startIdx >= buffer.Length) return;
            float invSr = 1.0f / sr;
            int len = Math.Min(buffer.Length - startIdx, Math.Max(16, (int)(sliceDurSec * sr)));

            // 野菜の細胞壁が次々に裂ける 18〜36 発のマイクロ破断クラスタ
            int microSnaps = (int)Math.Round(MathEx.Lerp(16f, 34f, crispness));
            for (int k = 0; k < microSnaps; k++)
            {
                float u = (float)k / Math.Max(1, microSnaps - 1);
                // 刃が食い込む中盤が最も密で強い
                float pos = MathEx.Clamp01(u + rng.Range(-0.04f, 0.04f));
                int idx = startIdx + (int)(pos * len);
                float env = (float)Math.Sin(Math.PI * pos);
                float fHz = MathEx.Clamp(rng.Range(1400f, 4800f) * (0.75f + 0.5f * crispness), 900f, sr * 0.40f);
                float dec = rng.Range(0.0004f, 0.0014f);
                float amp = (0.35f + 0.65f * env) * rng.Range(0.6f, 1.3f) * (0.6f + 0.6f * intensity) * cutMix;
                AddMicroBubblePop(buffer, sr, idx, fHz, dec, amp * 1.35f, rng);
            }

            // 刃が食材を押し切る短い高域スワイプ（「シャッ」）
            var bp = new SvfFilter();
            bp.SetCoefficients(MathEx.Clamp(2200f + crispness * 1800f, 1200f, sr * 0.38f), 1.35f, sr);
            for (int i = 0; i < len; i++)
            {
                float u = (float)i / Math.Max(1, len - 1);
                float env = (float)Math.Sin(Math.PI * u);
                float s = bp.ProcessBandPass(rng.NextGaussian()) * env * 0.24f * (0.6f + 0.6f * intensity) * cutMix;
                if (MathEx.IsFinite(s)) buffer[startIdx + i] += s;
            }
        }

        private static void SynthesizeCuttingBoardThud(
            float[] buffer,
            int sr,
            int startIdx,
            float intensity,
            float boardMix,
            float resSup,
            DeterministicRng rng)
        {
            if (startIdx < 0 || startIdx >= buffer.Length) return;
            float tSec = (float)startIdx / sr;
            var blade = new BodyParams
            {
                Material = MaterialId.Steel,
                Shape = ShapeKind.Plate,
                Size = 0.16f,
                Hardness = 0.85f,
                Resonance = 0.08f,
                Roughness = 0.25f
            };
            var board = new BodyParams
            {
                Material = MaterialId.HollowWoodBox,
                Shape = ShapeKind.Plate,
                Size = 0.34f,
                Hardness = 0.76f,
                Resonance = 0.28f,
                Roughness = 0.42f,
                IsStatic = true
            };
            float amp = (0.65f + 0.55f * intensity) * boardMix;
            // 繊維切断音と 1:1 で明瞭に「ザクッ・トン！」と聴こえる実物理まな板インパクト
            var ev = new ImpactEvent(tSec, Vec3.Zero, Vec3.UnitY, 8.2f * amp, 0.3f, 0.36f * amp);
            ModalSynthesizer.SynthesizeImpactPair(buffer, sr, ev, blade, board, (int)(rng.NextFloat() * 999999f) + 1, MathEx.Clamp01(Math.Max(resSup, 0.45f)));

            // 木製まな板の乾いた低中域コツン（広帯域フィルタ済みインパルス、サイン波なし）
            int thudLen = Math.Min(buffer.Length - startIdx, Math.Max(16, (int)(0.055f * sr)));
            float invSr = 1.0f / sr;
            var woodBp = new SvfFilter();
            woodBp.SetCoefficients(320f * rng.Range(0.92f, 1.08f), 1.45f, sr);
            for (int i = 0; i < thudLen; i++)
            {
                float t = i * invSr;
                float env = (float)Math.Exp(-t / 0.011f);
                float imp = t < 0.0006f ? (float)Math.Sin(Math.PI * t / 0.0006f) * 1.4f : 0f;
                float w = woodBp.ProcessBandPass(imp + rng.NextGaussian() * 0.45f * env) * env * 0.58f * amp;
                if (MathEx.IsFinite(w)) buffer[startIdx + i] += w;
            }
        }

    }
}
