using System;
using System.Runtime.CompilerServices;

namespace PhysSE.Core
{
    /// <summary>
    /// 薄板・紙 (PaperSheet) の物理ベース決定論的合成器。
    /// 「ゆっくり1枚ページをめくる音」に特化した3フェーズ物理モデルを実装する：
    /// (a) 0.00〜0.28u: 指先が紙端を持ち上げ隣の紙から離れる繊細な摩擦（「スッ…」）
    /// (b) 0.25〜0.72u: 紙面全体のゆっくりした弧状の空気移動（「サァァ…フワッ」）と自然な1回のしなり返し
    /// (c) 0.72〜1.00u: 反対側ページ束へのスクイーズフィルム空気クッション着地（「フサッ・パタッ」）＋着地摩擦
    /// </summary>
    public static class PaperSheetSynthesizer
    {
        private const float DenormalGuard = 1e-24f;

        public static void Synthesize(
            float[] monoBuffer,
            int sampleRate,
            PaperSheetParams parameters,
            int seed,
            float resonanceSuppression = 0f)
        {
            if (monoBuffer == null || monoBuffer.Length == 0) return;

            int sr = MathEx.Clamp(sampleRate, 8000, 192000);
            PaperSheetParams p = parameters ?? new PaperSheetParams();
            float resSup = MathEx.Clamp01(MathEx.Sanitize(resonanceSuppression, 0f));

            float thicknessMm = MathEx.Clamp(MathEx.Sanitize(p.ThicknessMm, 0.12f), 0.03f, 2.0f);
            float stiffness = MathEx.Clamp01(MathEx.Sanitize(p.Stiffness, 0.55f));
            float speed = MathEx.Clamp(MathEx.Sanitize(p.GestureSpeed, 1.0f), 0.2f, 3.0f);
            int flipCount = MathEx.Clamp(p.EventCount, 1, 16);

            float frictionMix = MathEx.Clamp01(MathEx.Sanitize(p.FrictionMix, 1.0f));
            float snapMix = MathEx.Clamp01(MathEx.Sanitize(p.SnapMix, 1.0f));
            float flutterMix = MathEx.Clamp01(MathEx.Sanitize(p.FlutterMix, 1.0f));

            if (frictionMix <= 1e-4f && snapMix <= 1e-4f && flutterMix <= 1e-4f) return;

            int n = monoBuffer.Length;
            float invSr = 1.0f / sr;
            float durationSec = n * invSr;

            // 厚みスケーリング（薄い紙ほど高域寄り、厚い紙ほど低域寄り）
            float thickScale = (float)Math.Pow(0.12 / thicknessMm, 0.28);

            if (flipCount == 1)
            {
                var eventRng = new DeterministicRng(unchecked(seed ^ 0x51A7E291));
                float tStart = Math.Min(0.03f, durationSec * 0.05f);
                float maxAvail = Math.Max(0.12f, durationSec - tStart - 0.015f);
                float baseDur = (0.68f / speed) * eventRng.Range(0.95f, 1.05f);
                float gestureDur = MathEx.Clamp(baseDur, 0.12f, Math.Min(1.45f, maxAvail));

                int startIdx = (int)(tStart * sr);
                int len = Math.Min(n - startIdx, Math.Max(32, (int)(gestureDur * sr)));
                if (len > 32)
                {
                    SynthesizeSlowPageTurn(
                        monoBuffer, sr, startIdx, len,
                        thickScale, stiffness, speed,
                        frictionMix, snapMix, flutterMix, resSup, eventRng);
                }
            }
            else
            {
                // 各ページのノイズ生成量が次のページの開始時刻や長さに影響しないようにする。
                var schedRng = new DeterministicRng(unchecked(seed ^ 0x2C74B5D3));
                float targetSpacing = MathEx.Clamp(0.48f / speed, 0.14f, 1.5f);
                float maxUsable = Math.Max(0.18f, durationSec - 0.08f);
                float spacing = Math.Min(targetSpacing, maxUsable / flipCount);
                for (int e = 0; e < flipCount; e++)
                {
                    float tStart = MathEx.Clamp(
                        0.025f + e * spacing + schedRng.Range(-spacing * 0.07f, spacing * 0.07f),
                        0.01f,
                        Math.Max(0.015f, durationSec - 0.14f));
                    float maxAvail = Math.Max(0.10f, durationSec - tStart - 0.01f);
                    float baseDur = (0.52f / speed) * schedRng.Range(0.92f, 1.08f);
                    float gestureDur = MathEx.Clamp(baseDur, 0.10f, Math.Min(0.90f, Math.Min(maxAvail, spacing * 1.08f)));

                    int startIdx = (int)(tStart * sr);
                    int len = Math.Min(n - startIdx, Math.Max(32, (int)(gestureDur * sr)));
                    if (len <= 32) continue;

                    var eventRng = new DeterministicRng(unchecked(seed ^ 0x51A7E291 ^ (e * (int)0x9E3779B1)));
                    SynthesizeSlowPageTurn(
                        monoBuffer, sr, startIdx, len,
                        thickScale, stiffness, speed,
                        frictionMix, snapMix, flutterMix, resSup, eventRng);
                }
            }

            // 最終 DC ブロック（20Hz 1次ハイパス）
            float dcAlpha = DspPrimitives.ComputeOnePoleAlpha(20f, sr);
            float dcState = 0f;
            for (int i = 0; i < n; i++)
            {
                float s = monoBuffer[i];
                dcState += dcAlpha * (s - dcState);
                if (Math.Abs(dcState) < DenormalGuard) dcState = 0f;
                float outVal = s - dcState;
                monoBuffer[i] = MathEx.IsFinite(outVal) ? outVal : 0f;
            }
        }

        private static void SynthesizeSlowPageTurn(
            float[] buffer,
            int sr,
            int startIdx,
            int len,
            float thickScale,
            float stiffness,
            float speed,
            float frictionMix,
            float snapMix,
            float flutterMix,
            float resSup,
            DeterministicRng eventRng)
        {
            float invSr = 1.0f / sr;
            float speedAmp = MathEx.Clamp((float)Math.Pow(speed, 0.45), 0.55f, 1.55f);
            float resAirScale = MathEx.Lerp(1.0f, 0.72f, resSup);

            // 多段ピンクノイズ＋ブラウニアン空気移動ノイズ生成器（粗い白色ノイズ・粒状感の排除）
            var pinkFriction = new PinkNoiseFilter();
            var pinkAir = new PinkNoiseFilter();
            float brownState = 0f;
            float brownLeakAlpha = DspPrimitives.ComputeOnePoleAlpha(48f, sr);
            float brownDcState = 0f;
            float brownDcAlpha = DspPrimitives.ComputeOnePoleAlpha(18f, sr);

            // 指と紙繊維の接触圧ゆらぎ用・超滑らかランダムウォーク（急激なAM変調を避けるため 24Hz LPF）
            float microWalkState = 0f;
            float microWalkAlpha = DspPrimitives.ComputeOnePoleAlpha(24f, sr);

            // 摩擦用 4次滑らか帯域整形フィルタ（狭いBPFを避け、低Qの2段HPF+2段LPF＋広帯域傾斜）
            var fricHp1 = new SvfFilter();
            var fricHp2 = new SvfFilter();
            var fricLp1 = new SvfFilter();
            var fricLp2 = new SvfFilter();
            var fricTilt = new SvfFilter();

            // 空中移動＋スクイーズフィルム空気クッション用・低Q滑らかフィルタ
            var airHp = new SvfFilter();
            var airLp1 = new SvfFilter();
            var airLp2 = new SvfFilter();
            var squeezeHp = new SvfFilter();
            var squeezeLp = new SvfFilter();

            // 1回の自然な紙のしなり返し (0.48〜0.66u) の減衰曲げモード＋紙面緊張シフト
            float flexCenterU = eventRng.Range(0.53f, 0.59f);
            float flexHalfDurSec = MathEx.Clamp(0.011f + (1.0f - stiffness) * 0.007f, 0.008f, 0.022f);
            float flexFreqHz = MathEx.Clamp((98f + 78f * stiffness) * thickScale, 65f, 250f);
            var flexMode = new DampedMode();
            flexMode.Configure(flexFreqHz, MathEx.Lerp(0.32f, 0.44f, 1.0f - stiffness), sr);
            var flexMidLp = new SvfFilter();
            var flexMidHp = new SvfFilter();
            flexMidHp.SetCoefficients(MathEx.Clamp(620f * thickScale, 380f, 1100f), 0.62f, sr);
            flexMidLp.SetCoefficients(MathEx.Clamp(1750f * thickScale, 1000f, 2900f), 0.60f, sr);

            // 着地時のスクイーズフィルム終端・柔らかいページ束クッション着地（0.80u付近）
            float landCenterU = eventRng.Range(0.79f, 0.84f);
            float landHalfDurSec = MathEx.Clamp(0.010f / Math.Max(0.45f, speed), 0.006f, 0.018f);
            float landFreqHz = MathEx.Clamp((78f + 42f * stiffness) * thickScale, 52f, 165f);
            var landMode = new DampedMode();
            landMode.Configure(landFreqHz, 0.42f, sr);
            var landPuffLp = new SvfFilter();
            var landPuffHp = new SvfFilter();
            landPuffHp.SetCoefficients(MathEx.Clamp(220f * thickScale, 130f, 420f), 0.65f, sr);
            landPuffLp.SetCoefficients(MathEx.Clamp(680f * thickScale, 380f, 1150f), 0.62f, sr);

            // 静的係数初期化
            airHp.SetCoefficients(58f, 0.65f, sr);
            squeezeHp.SetCoefficients(105f, 0.65f, sr);

            float turnDurSec = len * invSr;

            for (int i = 0; i < len; i++)
            {
                float u = (float)i / Math.Max(1, len - 1);

                // 16サンプルごとに滑らかなスペクトル軌跡を更新
                if ((i & 15) == 0)
                {
                    // フェーズに応じた滑らかな周波数遷移
                    // (a) 0.00-0.28u: 指先持ち上げ・紙離れ (1.8kHz - 4.8kHz の繊細な傾斜)
                    // (b) 0.25-0.72u: 空中アーチ移動 (1.0kHz - 2.8kHz へ柔らかく下降)
                    // (c) 0.72-1.00u: 着地摩擦 (1.3kHz - 3.3kHz の穏やかな着地擦れ)
                    float hpHz;
                    float lpHz;
                    float tiltHz;

                    if (u < 0.28f)
                    {
                        float ta = u / 0.28f;
                        hpHz = MathEx.Lerp(1050f, 1280f, ta) * thickScale;
                        lpHz = MathEx.Lerp(4300f, 4800f, ta) * thickScale;
                        tiltHz = MathEx.Lerp(2600f, 3400f, ta) * thickScale;
                    }
                    else if (u < 0.72f)
                    {
                        float tb = (u - 0.28f) / 0.44f;
                        float arch = (float)Math.Sin(Math.PI * tb);
                        hpHz = MathEx.Lerp(780f, 640f, arch) * thickScale;
                        lpHz = MathEx.Lerp(2900f, 2250f, arch) * thickScale;
                        tiltHz = MathEx.Lerp(1850f, 1450f, arch) * thickScale;
                    }
                    else
                    {
                        float tc = (u - 0.72f) / 0.28f;
                        hpHz = MathEx.Lerp(820f, 960f, tc) * thickScale;
                        lpHz = MathEx.Lerp(3200f, 2600f, tc) * thickScale;
                        tiltHz = MathEx.Lerp(2050f, 1700f, tc) * thickScale;
                    }

                    float safeHp = MathEx.Clamp(hpHz, 420f, 1900f);
                    float safeLp = MathEx.Clamp(lpHz, 1500f, Math.Min(5400f, sr * 0.38f));
                    float safeTilt = MathEx.Clamp(tiltHz, 1000f, Math.Min(4200f, sr * 0.34f));

                    fricHp1.SetCoefficients(safeHp, 0.65f, sr);
                    fricHp2.SetCoefficients(safeHp * 1.08f, 0.65f, sr);
                    fricLp1.SetCoefficients(safeLp, 0.62f, sr);
                    fricLp2.SetCoefficients(safeLp * 0.94f, 0.62f, sr);
                    fricTilt.SetCoefficients(safeTilt, 0.55f, sr);

                    // 空中移動の低中域空気押し出し（140Hz〜340Hz の滑らかなベル型スイープ）
                    float tbAir = MathEx.Clamp01((u - 0.22f) / 0.52f);
                    float airArch = (float)Math.Sin(Math.PI * tbAir);
                    float airFc = MathEx.Clamp((155f + 165f * airArch) * thickScale, 110f, 420f);
                    airLp1.SetCoefficients(airFc, 0.68f, sr);
                    airLp2.SetCoefficients(airFc * 1.18f, 0.65f, sr);

                    // スクイーズフィルム空気クッション（隙間が閉じるにつれ 460Hz -> 230Hz へ滑らかに低下）
                    float tcSq = MathEx.Clamp01((u - 0.72f) / 0.26f);
                    float sqFc = MathEx.Clamp(MathEx.Lerp(460f, 220f, tcSq) * thickScale, 150f, 650f);
                    squeezeLp.SetCoefficients(sqFc, 0.64f, sr);
                }

                // Mix に関係なく毎サンプル同じ順で両系統のノイズを生成する。
                float w1 = eventRng.NextGaussian();
                float w2 = eventRng.NextGaussian();

                float pinkF = pinkFriction.Process(w1);
                float pinkA = pinkAir.Process(w2);

                // ブラウニアン積分（滑らかな空気変位用）＋低域DCガード
                brownState += brownLeakAlpha * (pinkA - brownState);
                if (Math.Abs(brownState) < DenormalGuard) brownState = 0f;
                brownDcState += brownDcAlpha * (brownState - brownDcState);
                if (Math.Abs(brownDcState) < DenormalGuard) brownDcState = 0f;
                float brownClean = (brownState - brownDcState) * 2.2f;

                // 紙繊維の微細接触ゆらぎ（急激なAM変調を避けた±12%の超滑らか変調）
                microWalkState += microWalkAlpha * (w2 - microWalkState);
                if (Math.Abs(microWalkState) < DenormalGuard) microWalkState = 0f;
                float fiberMod = 1.0f + MathEx.Clamp(microWalkState * 0.14f, -0.16f, 0.16f);

                float sampleOut = 0f;

                // =========================================================================
                // 1. FrictionMix: 指と紙繊維の超微細な高密度摩擦（1.2kHz〜5kHz 滑らか傾斜）
                // =========================================================================
                if (frictionMix > 1e-4f)
                {
                    float envLift = 0f;
                    if (u <= 0.28f)
                    {
                        float ta = u / 0.28f;
                        float baseLift = (float)Math.Pow(Math.Sin(Math.PI * ta), 1.30);
                        // 指先から紙端がそっと離れる微細アクセント (0.14u〜0.26u)
                        float peelAccent = 0f;
                        if (u >= 0.12f && u <= 0.27f)
                        {
                            float tp = (u - 0.12f) / 0.15f;
                            peelAccent = (float)Math.Pow(Math.Sin(Math.PI * tp), 2.0) * 0.32f;
                        }
                        envLift = (baseLift * 0.88f + peelAccent) * (1.12f - 0.24f * ta);
                    }

                    float envArcFric = 0f;
                    if (u >= 0.25f && u <= 0.72f)
                    {
                        float tb = (u - 0.25f) / 0.47f;
                        envArcFric = (float)Math.Pow(Math.Sin(Math.PI * tb), 1.65) * 0.54f;
                    }

                    float envLandFric = 0f;
                    if (u >= 0.80f && u <= 1.00f)
                    {
                        float tc = (u - 0.80f) / 0.20f;
                        envLandFric = (float)Math.Pow(Math.Sin(Math.PI * tc), 1.40) * (1.0f - 0.35f * tc) * 0.68f;
                    }

                    float fricEnv = (envLift + envArcFric + envLandFric) * fiberMod;

                    float bpSmooth = fricLp2.ProcessLowPass(
                        fricLp1.ProcessLowPass(
                            fricHp2.ProcessHighPass(
                                fricHp1.ProcessHighPass(pinkF))));
                    float tiltBody = fricTilt.ProcessBandPass(bpSmooth);
                    float fricSignal = bpSmooth * 0.68f + tiltBody * 0.36f;

                    sampleOut += fricSignal * fricEnv * 1.15f * speedAmp * frictionMix;
                }

                // =========================================================================
                // 2. SnapMix: 空中アーチ後半の「ごく自然な1回の紙のしなり返し」
                // =========================================================================
                if (snapMix > 1e-4f)
                {
                    float dtFlex = (u - flexCenterU) * turnDurSec;
                    float flexForce = 0f;
                    if (Math.Abs(dtFlex) < flexHalfDurSec)
                    {
                        // ゼロ平均の滑らかな双極力パルス（DC・超低域スパイクを完全に防止）
                        float phase = dtFlex / flexHalfDurSec;
                        flexForce = -(float)Math.Sin(Math.PI * phase) * 0.5f * (1.0f + (float)Math.Cos(Math.PI * phase));
                    }

                    float flexWave = flexMode.Process(flexForce * (0.65f + 0.45f * stiffness));

                    // しなり返しに伴う紙表面の柔らかい中域テンション移動
                    float flexNoiseEnv = (float)Math.Exp(-Math.Pow(dtFlex / (flexHalfDurSec * 1.45f), 2.0));
                    float flexMid = flexMidLp.ProcessLowPass(flexMidHp.ProcessHighPass(pinkF)) * flexNoiseEnv;

                    sampleOut += (flexWave * 0.14f * resAirScale + flexMid * 0.48f) * speedAmp * snapMix;
                }

                // =========================================================================
                // 3. FlutterMix: 空中低中域の空気移動（「フワッ」）＋着地スクイーズフィルム（「フサッ・パタッ」）
                // =========================================================================
                if (flutterMix > 1e-4f)
                {
                    // (b) 0.25〜0.72u: 弧を描きながら押し出す柔らかい低中域の空気移動（「フワッ」）
                    float arcAir = 0f;
                    if (u >= 0.24f && u <= 0.74f)
                    {
                        float tb = (u - 0.24f) / 0.50f;
                        float envAir = (float)Math.Pow(Math.Sin(Math.PI * tb), 1.85);
                        float smoothAir = airLp2.ProcessLowPass(airLp1.ProcessLowPass(airHp.ProcessHighPass(brownClean)));
                        arcAir = smoothAir * envAir * 0.42f;
                    }

                    // (c) 0.72〜0.96u: スクイーズフィルム空気クッションによる柔らかい空気抜け（「フサッ」）
                    float squeezeAir = 0f;
                    if (u >= 0.72f && u <= 0.96f)
                    {
                        float tc = (u - 0.72f) / 0.24f;
                        float envSq = (float)Math.Pow(Math.Sin(Math.PI * tc), 1.45);
                        float sqSrc = brownClean * 0.58f + pinkA * 0.42f;
                        float sqFiltered = squeezeLp.ProcessLowPass(squeezeHp.ProcessHighPass(sqSrc));
                        squeezeAir = sqFiltered * envSq * 0.46f;
                    }

                    // (c) 0.79〜0.88u: 反対側のページ束への柔らかいクッション着地（「パタッ」）
                    float dtLand = (u - landCenterU) * turnDurSec;
                    float landForce = 0f;
                    if (Math.Abs(dtLand) < landHalfDurSec)
                    {
                        float phase = dtLand / landHalfDurSec;
                        landForce = -(float)Math.Sin(Math.PI * phase) * 0.5f * (1.0f + (float)Math.Cos(Math.PI * phase));
                    }
                    float landThump = landMode.Process(landForce * (0.72f + 0.28f * stiffness));

                    float landPuffEnv = (float)Math.Exp(-Math.Pow(dtLand / (landHalfDurSec * 1.55f), 2.0));
                    float landPuff = landPuffLp.ProcessLowPass(landPuffHp.ProcessHighPass(pinkA)) * landPuffEnv;

                    float flutterOut = (arcAir * 0.72f + squeezeAir * 0.85f) * resAirScale
                                     + (landThump * 0.14f * resAirScale + landPuff * 0.55f);

                    sampleOut += flutterOut * speedAmp * flutterMix;
                }

                if (MathEx.IsFinite(sampleOut))
                {
                    buffer[startIdx + i] += sampleOut;
                }
            }
        }

        /// <summary>
        /// 紙を破る音 (PaperTear) の物理合成器。
        /// 実録音の 2ms エンベロープ解析に基づき、途切れない高密度・高域連続引き裂き（4k〜14kHz）と
        /// 非常に細かい紙繊維の連続破断テクスチャで「ビリィィィッ！」を滑らかに合成する。
        /// </summary>
        public static void SynthesizePaperTear(
            float[] monoBuffer,
            int sampleRate,
            float tempoScale,
            float forceScale,
            float crispness,
            int seed)
        {
            if (monoBuffer == null || monoBuffer.Length == 0) return;

            int sr = MathEx.Clamp(sampleRate, 8000, 192000);
            float tempo = MathEx.Clamp(MathEx.Sanitize(tempoScale, 1.0f), 0.35f, 3.0f);
            float force = MathEx.Clamp(MathEx.Sanitize(forceScale, 1.0f), 0.2f, 2.2f);
            float crisp = MathEx.Clamp01(MathEx.Sanitize(crispness, 0.7f));

            var rng = new DeterministicRng(seed ^ 0x7A4E19B3);
            int n = monoBuffer.Length;
            float invSr = 1.0f / sr;
            float durationSec = n * invSr;

            // 実録音と同じ 0.35〜0.55 秒の滑らかな連続引き裂き区間
            float tearDur = MathEx.Clamp(0.46f / tempo, 0.20f, Math.Max(0.22f, durationSec - 0.08f));
            int startIdx = Math.Min(n / 8, (int)(0.05f * sr));
            int len = Math.Min(n - startIdx, Math.Max(32, (int)(tearDur * sr)));

            // 4次 HPF で 1500Hz 以下をスッキリ切り、14kHz までのきめ細かい高域紙繊維帯域だけを通す
            var hp1 = new SvfFilter();
            var hp2 = new SvfFilter();
            var lp = new SvfFilter();
            var sheenBp = new SvfFilter();
            hp1.SetCoefficients(1600f, 0.58f, sr);
            hp2.SetCoefficients(3100f, 0.62f, sr);
            lp.SetCoefficients(MathEx.Clamp(13500f, 6000f, sr * 0.43f), 0.58f, sr);
            sheenBp.SetCoefficients(MathEx.Clamp(7600f + crisp * 1800f, 3500f, sr * 0.40f), 0.72f, sr);

            // 手で裂く速度の滑らかな揺らぎ（18Hz LPF）＋極細の繊維破断テクスチャ（240Hz 帯）
            float handAlpha = DspPrimitives.ComputeOnePoleAlpha(18f * tempo, sr);
            float handState = 0f;
            float fiberPhase = 0f;
            float fiberFreqBase = MathEx.Lerp(150f, 260f, crisp) * tempo;

            for (int i = 0; i < len; i++)
            {
                float u = (float)i / Math.Max(1, len - 1);

                // 実録音の 2ms エンベロープ通り：立ち上がり(0..0.15) → 持続連続引き裂き(0.15..0.82) → 抜き(0.82..1.0)
                float atk = u < 0.14f ? (float)Math.Pow(u / 0.14f, 0.85) : 1.0f;
                float rel = u > 0.80f ? (float)Math.Pow(1.0f - (u - 0.80f) / 0.20f, 1.35) : 1.0f;
                float mainEnv = atk * rel;

                handState += handAlpha * (rng.NextGaussian() - handState);
                if (Math.Abs(handState) < DenormalGuard) handState = 0f;
                float handMod = MathEx.Clamp(0.88f + handState * 0.55f, 0.40f, 1.45f);

                // 途切れない高密度繊維振動（耳には粒ではなく緻密な「ビリィィ」の質感に聴こえる 180-260Hz の微細周期変調）
                fiberPhase += (fiberFreqBase * (0.90f + 0.22f * handMod)) * invSr;
                if (fiberPhase >= 1.0f) fiberPhase -= 1.0f;
                float microRip = 0.78f + 0.22f * (float)Math.Sin(2.0 * Math.PI * fiberPhase);

                float w = rng.NextGaussian();
                float cleanHigh = lp.ProcessLowPass(hp2.ProcessHighPass(hp1.ProcessHighPass(w)));
                float sheen = sheenBp.ProcessBandPass(cleanHigh);
                float s = (cleanHigh * 0.65f + sheen * 0.55f) * mainEnv * handMod * microRip * 0.48f * force;

                if (MathEx.IsFinite(s)) monoBuffer[startIdx + i] += s;
            }
        }

        /// <summary>
        /// 過減衰〜軽減衰の2次曲げ／空気クッションモード共振器。
        /// 滑らかな連続力パルスで励振することでクリック音のない自然な紙のしなり・着地を実現する。
        /// </summary>
        private struct DampedMode
        {
            private float _a1, _a2, _b0, _z1, _z2;

            public void Configure(float freqHz, float dampingRatio, int sampleRate)
            {
                float safeFc = MathEx.Clamp(freqHz, 30f, sampleRate * 0.40f);
                float zeta = MathEx.Clamp(dampingRatio, 0.15f, 0.95f);
                double w = 2.0 * Math.PI * safeFc / sampleRate;
                double r = Math.Exp(-zeta * w);
                double cosW = Math.Cos(w * Math.Sqrt(Math.Max(0.01, 1.0 - zeta * zeta)));

                _a1 = (float)(-2.0 * r * cosW);
                _a2 = (float)(r * r);
                // DC ゲイン = 1.0 に正規化（低域共振での 30倍オーバーゲインを防止）
                _b0 = (float)(1.0 + _a1 + _a2);
                _z1 = 0f;
                _z2 = 0f;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public float Process(float excitation)
            {
                float y = _b0 * excitation - _a1 * _z1 - _a2 * _z2;
                _z2 = _z1;
                _z1 = y;
                if (Math.Abs(_z1) < DenormalGuard) _z1 = 0f;
                if (Math.Abs(_z2) < DenormalGuard) _z2 = 0f;
                return MathEx.IsFinite(y) ? y : 0f;
            }
        }

    }
}
