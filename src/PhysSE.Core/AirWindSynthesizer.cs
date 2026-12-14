using System;
using System.Runtime.CompilerServices;

namespace PhysSE.Core
{
    /// <summary>
    /// 気流・風切り音 (AirWind) 用の物理ベース決定論的合成器。
    /// 以下の要素を周波数帯域・時間構造ともに分離して合成し、単体でも組み合わせても生成可能：
    /// 1. 気流のうねり本体 (GustBodyMix): 中高域中心の広帯域エアリースイープ（「サァァ…フワァァ…」）
    /// 2. 間欠的マルチカルマン渦・エオルス音 (VortexMix): 高Q共振による笛のような風切り音（「ヒューーッ…フィィィ…」）
    /// 3. 低域風圧バフェッティング (BuffetingMix): 突風ピークで間欠的に叩く超低域の風圧パルス（「ボフッ…ドボボッ」）
    /// 4. 葉擦れ (LeafRustleMix, opt-in): 同じ風速で駆動する葉のばたつき、擦れ、散発的な接触。
    /// </summary>
    public static class AirWindSynthesizer
    {
        public const float StrouhalNumber = 0.20f;
        private const float DenormalGuard = 1e-24f;

        private struct GustPacket
        {
            public float StartSec;
            public float AttackSec;
            public float DecaySec;
            public float PeakGain;
        }

        private struct BuffetThump
        {
            public float StartSec;
            public float AttackSec;
            public float DecaySec;
            public float Amp;
            public float FreqHz;
        }

        public static void Synthesize(
            float[] monoBuffer,
            int sampleRate,
            AirWindParams parameters,
            int seed,
            float resonanceSuppression = 0f)
        {
            if (monoBuffer == null || monoBuffer.Length == 0) return;

            int sr = MathEx.Clamp(sampleRate, 8000, 192000);
            AirWindParams p = parameters ?? new AirWindParams();
            float resSup = MathEx.Clamp01(MathEx.Sanitize(resonanceSuppression, 0f));

            float vStart = MathEx.Clamp(MathEx.Sanitize(p.WindSpeedStartMs, 15f), 0.5f, 100.0f);
            float vEnd = MathEx.Clamp(MathEx.Sanitize(p.WindSpeedEndMs, 15f), 0.5f, 100.0f);
            float obstacleMm = MathEx.Clamp(MathEx.Sanitize(p.ObstacleSizeMm, 18f), 1.0f, 5000.0f);
            float obstacleM = obstacleMm * 0.001f;
            float turbulence = MathEx.Clamp01(MathEx.Sanitize(p.Turbulence, 0.45f));

            float gustIntensity = MathEx.Clamp01(MathEx.Sanitize(p.GustIntensity, 0.65f));
            float gustBodyMix = MathEx.Clamp01(MathEx.Sanitize(p.GustBodyMix, 1.0f));
            float vortexMix = MathEx.Clamp01(MathEx.Sanitize(p.VortexMix, 1.0f));
            float buffetingMix = MathEx.Clamp01(MathEx.Sanitize(p.BuffetingMix, 1.0f));

            float leafMix = MathEx.Clamp01(MathEx.Sanitize(p.LeafRustleMix, 0f));
            float leafDensity = MathEx.Clamp01(MathEx.Sanitize(p.LeafDensity, 0.55f));
            float leafSizeM = 0.001f * MathEx.Clamp(MathEx.Sanitize(p.LeafSizeMm, 65f), 8f, 250f);
            bool hasLeaves = leafMix > 1e-4f && leafDensity > 1e-4f;
            bool smoothVortex = p.SmoothVortex && vortexMix > 1e-4f;

            if (gustBodyMix <= 1e-4f && vortexMix <= 1e-4f && buffetingMix <= 1e-4f && !hasLeaves) return;

            var rng = new DeterministicRng(seed ^ 0x4A1B2C3D);
            int n = monoBuffer.Length;
            float invSr = 1.0f / sr;
            float durationSec = n * invSr;

            // 1. 非対称突風パケット列を事前スケジュール（急峻な立ち上がり→緩やかな抜け、谷はしっかり静まる）
            int maxGusts = Math.Min(128, Math.Max(4, (int)(durationSec * 1.4f) + 4));
            var gusts = new GustPacket[maxGusts];
            int gustCount = 0;
            float tG = rng.Range(0.08f, 0.30f);
            while (tG < durationSec + 0.4f && gustCount < maxGusts)
            {
                float atk = rng.Range(0.18f, 0.40f);
                float dec = rng.Range(0.48f, 1.25f);
                gusts[gustCount++] = new GustPacket
                {
                    StartSec = tG,
                    AttackSec = atk,
                    DecaySec = dec,
                    PeakGain = rng.Range(0.65f, 1.20f)
                };
                tG += rng.Range(0.85f, 1.75f) * MathEx.Lerp(1.20f, 0.78f, turbulence);
            }

            // 2. 低域バフェッティング用の離散圧力パルス群（突風ピーク付近に「ボフッ・ドボッ」と塊で発生）
            int maxThumps = Math.Min(512, Math.Max(16, (int)(durationSec * 16f) + 16));
            var thumps = new BuffetThump[maxThumps];
            int thumpCount = 0;
            if (buffetingMix > 1e-4f)
            {
                for (int g = 0; g < gustCount && thumpCount < maxThumps; g++)
                {
                    // 突風の立ち上がり〜ピーク付近に 3〜7 発の不規則な風圧パルスを配置
                    int burstCount = (int)Math.Round(MathEx.Lerp(3.0f, 7.0f, turbulence));
                    float peakTime = gusts[g].StartSec + gusts[g].AttackSec;
                    for (int b = 0; b < burstCount && thumpCount < maxThumps; b++)
                    {
                        float offset = rng.Range(-gusts[g].AttackSec * 0.45f, gusts[g].DecaySec * 0.85f);
                        float ts = peakTime + offset;
                        if (ts < 0f || ts >= durationSec) continue;
                        thumps[thumpCount++] = new BuffetThump
                        {
                            StartSec = ts,
                            AttackSec = rng.Range(0.008f, 0.024f),
                            DecaySec = rng.Range(0.045f, 0.135f),
                            Amp = rng.Range(0.45f, 1.15f) * gusts[g].PeakGain,
                            FreqHz = rng.Range(32f, 82f)
                        };
                    }
                }
            }

            // 3. 低周波揺らぎフィルタ
            float slowDriftAlpha = DspPrimitives.ComputeOnePoleAlpha(0.42f, sr);
            float midFlutterAlpha = DspPrimitives.ComputeOnePoleAlpha(4.0f, sr);
            float slowDrift = 0f;
            float midFlutter = 0f;

            // 4. 要素 1: 気流のうねり本体（中〜高域エアリースイープ、低域はスッキリ切ってバフェッティングと分離）
            var bodyHpSvf = new SvfFilter();
            var bodyMidSvf = new SvfFilter();
            var bodyAirSvf = new SvfFilter();
            var bodyTiltLp = new SvfFilter();

            // 5. 要素 2: 間欠的マルチカルマン渦（高Qエオルス笛音 3 系統、突風ピークで「ヒューーッ」と鳴る）
            float[] vortexSizeRatios = { 1.00f, 1.38f, 0.71f };
            float[] vortexThresholds = { 0.28f, 0.46f, 0.62f };
            float[] vortexEnv = new float[3];
            float[] vortexEnvAtkAlpha = {
                DspPrimitives.ComputeOnePoleAlpha(3.2f, sr),
                DspPrimitives.ComputeOnePoleAlpha(2.2f, sr),
                DspPrimitives.ComputeOnePoleAlpha(4.0f, sr)
            };
            float[] vortexEnvRelAlpha = {
                DspPrimitives.ComputeOnePoleAlpha(1.2f, sr),
                DspPrimitives.ComputeOnePoleAlpha(0.9f, sr),
                DspPrimitives.ComputeOnePoleAlpha(1.6f, sr)
            };
            float[] vortexModState = new float[3];
            float[] vortexModAlpha = {
                DspPrimitives.ComputeOnePoleAlpha(1.4f, sr),
                DspPrimitives.ComputeOnePoleAlpha(1.0f, sr),
                DspPrimitives.ComputeOnePoleAlpha(1.9f, sr)
            };
            var vortexSvf0 = new SvfFilter();
            var vortexSvf1 = new SvfFilter();
            var vortexSvf2 = new SvfFilter();
            // 2段直列（4次高Q共振）にしてノイズ臭さを抜き、純粋なエオルス風切り笛音にする
            var vortexSvf0b = new SvfFilter();
            var vortexSvf1b = new SvfFilter();
            var vortexSvf2b = new SvfFilter();
            float[] vortexAtten = { 1f, 1f, 1f };
            float[] vortexWeights = { 0.72f, 0.48f, 0.36f };
            SvfFilter[] harmonicSvf = smoothVortex ? new SvfFilter[3] : null;
            SvfFilter[] harmonicSvf2 = smoothVortex ? new SvfFilter[3] : null;
            float[] harmonicAtten = smoothVortex ? new float[3] : null;
            var leaves = new LeafCanopy(sr, seed, leafSizeM, leafDensity, turbulence, hasLeaves);

            float vortexQBase = MathEx.Clamp(MathEx.Lerp(20.0f, 10.5f, turbulence) * MathEx.Lerp(1.0f, 0.45f, resSup), 4.0f, 24.0f);
            float vortexMasterScale = MathEx.Lerp(1.0f, 0.72f, turbulence) * MathEx.Lerp(1.0f, 0.35f, resSup);

            // 6. 要素 3: 低域風圧バフェッティング用（超低域 25〜115Hz の圧力塊＋離散パルス）
            var buffetLowSvf = new SvfFilter();
            var buffetSubSvf = new SvfFilter();
            buffetLowSvf.SetCoefficients(105f, 0.75f, sr);
            buffetSubSvf.SetCoefficients(48f, 0.70f, sr);
            float buffetModAlpha = DspPrimitives.ComputeOnePoleAlpha(9.5f, sr);
            float buffetModState = 0f;

            float dcAlpha = DspPrimitives.ComputeOnePoleAlpha(16f, sr);
            float dcState = 0f;

            float nyquistSafeMax = sr * 0.42f;
            float nyquistFadeStart = sr * 0.35f;
            int fadeSamples = Math.Min(n / 8, (int)(0.018f * sr));
            const int ctrlInterval = 16;

            float gustWaveCur = 0.5f;
            float gustPeakCur = 0f;

            for (int i = 0; i < n; i++)
            {
                float t = i * invSr;
                float u = n > 1 ? (float)i / (n - 1) : 0f;
                float vBase = vStart + (vEnd - vStart) * u;

                slowDrift += slowDriftAlpha * (rng.NextGaussian() - slowDrift);
                midFlutter += midFlutterAlpha * (rng.NextGaussian() - midFlutter);
                if (Math.Abs(slowDrift) < DenormalGuard) slowDrift = 0f;
                if (Math.Abs(midFlutter) < DenormalGuard) midFlutter = 0f;

                if ((i & (ctrlInterval - 1)) == 0)
                {
                    float gSum = 0f;
                    for (int g = 0; g < gustCount; g++)
                    {
                        float dt = t - gusts[g].StartSec;
                        if (dt <= 0f || dt > gusts[g].AttackSec + gusts[g].DecaySec * 5.0f) continue;

                        float env;
                        if (dt < gusts[g].AttackSec)
                        {
                            float r = dt / gusts[g].AttackSec;
                            env = r * r * (3.0f - 2.0f * r);
                        }
                        else
                        {
                            env = (float)Math.Exp(-(dt - gusts[g].AttackSec) / gusts[g].DecaySec);
                        }
                        gSum += env * gusts[g].PeakGain;
                    }

                    // 谷はしっかり静まり、突風の山で一気に抜けるダイナミックレンジ
                    float rawWave = MathEx.Clamp(gSum, 0f, 1.8f);
                    gustWaveCur = MathEx.Lerp(1.0f, 0.16f + rawWave * 1.02f, gustIntensity);
                    gustPeakCur = MathEx.Clamp01((rawWave - 0.28f) * 1.25f);

                    float vEffCtrl = MathEx.Clamp(vBase * gustWaveCur * (1.0f + slowDrift * 0.28f * turbulence), 0.3f, 120.0f);

                    if (gustBodyMix > 1e-4f)
                    {
                        // 高域の耳障りさを抑え、突風に応じて 240Hz → 1100Hz へ温かく開く中域スイープ
                        float hpCut = MathEx.Clamp(145f + gustPeakCur * 75f, 120f, 320f);
                        float midCut = MathEx.Clamp(220f + vEffCtrl * 16.0f + gustPeakCur * 260f, 180f, Math.Min(1150f, nyquistSafeMax));
                        float airCut = MathEx.Clamp(620f + vEffCtrl * 26.0f + gustPeakCur * 380f, 520f, Math.Min(2100f, nyquistSafeMax));
                        float tiltCut = MathEx.Clamp(950f + vEffCtrl * 32.0f, 750f, Math.Min(2200f, nyquistSafeMax));

                        bodyHpSvf.SetCoefficients(hpCut, 0.65f, sr);
                        bodyMidSvf.SetCoefficients(midCut, 1.30f, sr);
                        bodyAirSvf.SetCoefficients(airCut, 0.90f, sr);
                        bodyTiltLp.SetCoefficients(tiltCut, 0.65f, sr);
                    }

                    if (vortexMix > 1e-4f)
                    {
                        for (int k = 0; k < 3; k++)
                        {
                            float localV = vEffCtrl * (1.0f + vortexModState[k] * 0.14f);
                            float rawFs = (StrouhalNumber * localV) / (obstacleM * vortexSizeRatios[k]);
                            float clampedFs;
                            float qk = MathEx.Clamp(vortexQBase * (k == 0 ? 1.0f : (k == 1 ? 0.85f : 1.15f)), 4.0f, 32.0f);
                            if (smoothVortex)
                            {
                                // Keep both real modes moving continuously with U/D. Between
                                // 170 and 310 Hz, energy crosses from the second harmonic
                                // to the fundamental; neither filter jumps an octave at 240 Hz.
                                float blend = SmoothStep(170f, 310f, rawFs);
                                float harmonicFs = 2f * rawFs;
                                clampedFs = MathEx.Clamp(rawFs, 75f, nyquistSafeMax);
                                vortexAtten[k] = blend * SmoothVortexBand(rawFs, nyquistSafeMax);
                                harmonicAtten[k] = (1f - blend) * SmoothVortexBand(harmonicFs, nyquistSafeMax);
                                float safeHarmonic = MathEx.Clamp(harmonicFs, 75f, nyquistSafeMax);
                                harmonicSvf[k].SetCoefficients(safeHarmonic, qk, sr);
                                harmonicSvf2[k].SetCoefficients(safeHarmonic, qk * 0.55f, sr);
                            }
                            else
                            {
                                // Legacy operation for existing scene/preset playback.
                                float whistleFs = rawFs;
                                if (whistleFs < 240f) whistleFs *= 2.0f;
                                clampedFs = MathEx.Clamp(whistleFs, 260.0f, Math.Min(1650f, nyquistSafeMax));
                                vortexAtten[k] = ComputeNyquistRollOff(whistleFs, 260f, nyquistFadeStart, nyquistSafeMax);
                            }

                            if (k == 0)
                            {
                                vortexSvf0.SetCoefficients(clampedFs, qk, sr);
                                vortexSvf0b.SetCoefficients(clampedFs, qk * 0.55f, sr);
                            }
                            else if (k == 1)
                            {
                                vortexSvf1.SetCoefficients(clampedFs, qk, sr);
                                vortexSvf1b.SetCoefficients(clampedFs, qk * 0.55f, sr);
                            }
                            else
                            {
                                vortexSvf2.SetCoefficients(clampedFs, qk, sr);
                                vortexSvf2b.SetCoefficients(clampedFs, qk * 0.55f, sr);
                            }
                        }
                    }

                    if (hasLeaves)
                        leaves.Update(vEffCtrl);

                    if (buffetingMix > 1e-4f)
                    {
                        float bCut = MathEx.Clamp(70f + gustPeakCur * 55f, 55f, 150f);
                        buffetLowSvf.SetCoefficients(bCut, 0.85f, sr);
                    }
                }

                float vEff = MathEx.Clamp(vBase * gustWaveCur * (1.0f + (slowDrift * 0.28f + midFlutter * 0.15f) * turbulence), 0.3f, 120.0f);
                float speedPressure = MathEx.Clamp((float)Math.Pow(vEff / 15.0, 1.15), 0.04f, 2.2f);

                float sample = 0f;

                // --- 要素 1: 気流のうねり本体（「サァァ…フワァァ…」中高域エアリースイープ） ---
                if (gustBodyMix > 1e-4f)
                {
                    float nBody = rng.NextGaussian();
                    float hp = bodyHpSvf.ProcessHighPass(nBody);
                    float shaped = bodyTiltLp.ProcessLowPass(hp);
                    float midSwoosh = bodyMidSvf.ProcessBandPass(shaped) * (0.85f + 0.55f * gustPeakCur);
                    float airRush = bodyAirSvf.ProcessBandPass(shaped) * (0.12f + 0.24f * gustPeakCur);
                    sample += (midSwoosh + airRush) * 0.44f * speedPressure * gustBodyMix;
                }

                // --- 要素 2: 間欠的マルチカルマン渦（「ヒューーッ…フィィィ…」高Qエオルス笛音） ---
                if (vortexMix > 1e-4f)
                {
                    // 2段直列 BPF のノイズ入力ゲイン正規化（~Q^1.5）
                    float qNorm = 1.0f / (vortexQBase * (float)Math.Sqrt(vortexQBase) * 0.85f);
                    float vSum = 0f;
                    for (int k = 0; k < 3; k++)
                    {
                        vortexModState[k] += vortexModAlpha[k] * (rng.NextGaussian() - vortexModState[k]);
                        if (Math.Abs(vortexModState[k]) < DenormalGuard) vortexModState[k] = 0f;

                        float gateDrive = gustWaveCur * 0.68f + vortexModState[k] * 0.42f;
                        float targetEnv = MathEx.Clamp01((gateDrive - vortexThresholds[k]) * 2.4f);
                        float envAlpha = targetEnv > vortexEnv[k] ? vortexEnvAtkAlpha[k] : vortexEnvRelAlpha[k];
                        vortexEnv[k] += envAlpha * (targetEnv - vortexEnv[k]);
                        if (vortexEnv[k] < 1e-6f) vortexEnv[k] = 0f;

                        float nv = rng.NextGaussian();
                        float bp;
                        if (k == 0) bp = vortexSvf0b.ProcessBandPass(vortexSvf0.ProcessBandPass(nv));
                        else if (k == 1) bp = vortexSvf1b.ProcessBandPass(vortexSvf1.ProcessBandPass(nv));
                        else bp = vortexSvf2b.ProcessBandPass(vortexSvf2.ProcessBandPass(nv));

                        if (smoothVortex)
                        {
                            float harmonic = harmonicSvf2[k].ProcessBandPass(harmonicSvf[k].ProcessBandPass(nv));
                            vSum += (bp * vortexAtten[k] + harmonic * harmonicAtten[k]) * vortexEnv[k] * vortexWeights[k];
                        }
                        else
                            vSum += bp * vortexAtten[k] * vortexEnv[k] * vortexWeights[k];
                    }

                    sample += vSum * qNorm * vortexMasterScale * 1.65f * speedPressure * vortexMix;
                }

                // --- 要素 3: 低域風圧バフェッティング（「ボフッ…ドボボッ」離散圧力パルス＋超低域バタつき） ---
                if (buffetingMix > 1e-4f)
                {
                    buffetModState += buffetModAlpha * (rng.NextGaussian() - buffetModState);
                    if (Math.Abs(buffetModState) < DenormalGuard) buffetModState = 0f;

                    // (A) 離散的な低域風圧スラムパルス（ボフッ・ドボッ）
                    float thumpSum = 0f;
                    for (int b = 0; b < thumpCount; b++)
                    {
                        float dt = t - thumps[b].StartSec;
                        if (dt <= 0f || dt > thumps[b].AttackSec + thumps[b].DecaySec * 5.5f) continue;

                        float env = dt < thumps[b].AttackSec
                            ? (dt / thumps[b].AttackSec)
                            : (float)Math.Exp(-(dt - thumps[b].AttackSec) / thumps[b].DecaySec);
                        // 1.5周期ほどで急速に減衰する非対称圧力波（音程感を出さず純粋な空気の打撃感にする）
                        float wave = (float)Math.Sin(2.0 * Math.PI * thumps[b].FreqHz * dt) * env * env;
                        thumpSum += wave * thumps[b].Amp;
                    }

                    // (B) 超低域の乱流バタつき（突風ピーク時のみ立ち上がる）
                    float nBuf = rng.NextGaussian();
                    float bLow = buffetLowSvf.ProcessLowPass(nBuf);
                    float bSub = buffetSubSvf.ProcessLowPass(nBuf);
                    float peakGate = gustPeakCur * gustPeakCur;
                    float flutter = MathEx.Clamp(0.6f + buffetModState * 3.2f, 0.0f, 2.2f);
                    float subRum = (bLow * 0.55f + bSub * 0.95f) * peakGate * flutter;

                    sample += (thumpSum * 0.62f + subRum * 0.72f) * speedPressure * buffetingMix;
                }

                if (hasLeaves)
                    sample += leaves.Tick(vEff) * leafMix;

                dcState += dcAlpha * (sample - dcState);
                if (Math.Abs(dcState) < DenormalGuard) dcState = 0f;
                sample -= dcState;

                if (i < fadeSamples)
                {
                    sample *= (float)i / Math.Max(1, fadeSamples);
                }
                else if (i >= n - fadeSamples)
                {
                    sample *= (float)(n - 1 - i) / Math.Max(1, fadeSamples);
                }

                monoBuffer[i] += MathEx.IsFinite(sample) ? sample : 0f;
            }
        }

        private static float SmoothStep(float low, float high, float x)
        {
            float u = MathEx.Clamp01((x - low) / (high - low));
            return u * u * (3f - 2f * u);
        }

        private static float SmoothVortexBand(float hz, float nyquistSafeMax)
        {
            return SmoothStep(78f, 220f, hz) * (1f - SmoothStep(1350f, Math.Min(2950f, nyquistSafeMax), hz));
        }

        // A statistical canopy layer: aerodynamic drive scales with pressure (velocity squared);
        // leaf length sets flutter rate (U/L), and smaller leaf edges excite brighter friction.
        // Rustle and contact bursts are driven by the same effective wind as the air components,
        // but have their own RNG so opting in cannot change the incumbent wind waveform.
        private struct LeafCanopy
        {
            private readonly int sr;
            private readonly float invSr, leafSizeM, density, turbulence, canopyGain, edgeScale;
            private readonly DeterministicRng rng;
            private readonly float pressureAtk, pressureRel, contactDec, contactAtk;
            private float pressure, phaseA, phaseB, phaseC, flutterRate;
            private float hazard, contact, contactEnv;
            private SvfFilter body, edge;

            public LeafCanopy(int sampleRate, int seed, float leafSize, float leafDensity,
                float turbulenceIntensity, bool enabled)
            {
                this = default;
                if (!enabled) return;
                sr = sampleRate;
                invSr = 1f / sr;
                leafSizeM = leafSize;
                density = leafDensity;
                canopyGain = 0.16f * (float)Math.Sqrt(density);
                edgeScale = (float)Math.Sqrt(0.065f / leafSizeM);
                turbulence = turbulenceIntensity;
                rng = new DeterministicRng(seed ^ 0x4AF568C1);
                pressureAtk = DspPrimitives.ComputeOnePoleAlpha(8f, sr);
                pressureRel = DspPrimitives.ComputeOnePoleAlpha(3.6f, sr);
                contactAtk = DspPrimitives.ComputeOnePoleAlpha(200f, sr);
                float decaySec = 0.010f + 0.15f * leafSize;
                contactDec = (float)Math.Exp(-1.0 / (decaySec * sr));
                phaseA = rng.NextFloat();
                phaseB = rng.NextFloat();
                phaseC = rng.NextFloat();
                hazard = NextArrival(rng);
            }

            public void Update(float windVelocity)
            {
                flutterRate = MathEx.Clamp(0.065f * windVelocity / leafSizeM, 0.75f, 54f);
                float bodyHz = MathEx.Clamp((680f + 85f * windVelocity) * edgeScale, 420f, 4200f);
                float edgeHz = MathEx.Clamp((1800f + 150f * windVelocity) * edgeScale, 1050f, sr * 0.40f);
                body.SetCoefficients(bodyHz, 0.72f, sr);
                edge.SetCoefficients(edgeHz, 0.64f, sr);
            }

            public float Tick(float windVelocity)
            {
                // Pressure threshold is a lossy proxy for flexing leaves into contact,
                // not an SPL prediction and not wind noise at the recording microphone.
                float effective = Math.Max(0f, windVelocity - 1.6f);
                float q = effective * effective;
                float pressureTarget = q / (52f + q);
                pressure += (pressureTarget - pressure) * (pressureTarget > pressure ? pressureAtk : pressureRel);
                phaseA = Advance(phaseA, flutterRate * invSr);
                phaseB = Advance(phaseB, flutterRate * 0.724f * invSr);
                phaseC = Advance(phaseC, flutterRate * 1.283f * invSr);
                float flutter = 0.49f * Pulse(phaseA) + 0.31f * Pulse(phaseB) + 0.20f * Pulse(phaseC);

                float rate = density * pressure * (16f + 3.4f * flutterRate) * (0.66f + 0.9f * turbulence);
                hazard -= rate * invSr;
                while (hazard <= 0f)
                {
                    contact = Math.Min(2.5f, contact + rng.Range(0.58f, 1.22f));
                    hazard += NextArrival(rng);
                }

                contact *= contactDec;
                contactEnv += (contact - contactEnv) * contactAtk;
                float motion = (0.26f + 0.74f * flutter) * pressure;
                float friction = body.ProcessBandPassNoiseNorm(rng.Range(-1.7320508f, 1.7320508f));
                float tick = edge.ProcessBandPassNoiseNorm(rng.Range(-1.7320508f, 1.7320508f));
                return canopyGain * (
                    motion * (0.75f * friction + 0.29f * tick)
                    + (0.21f * friction + 0.24f * tick) * contactEnv * pressure);
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private static float Advance(float phase, float delta)
            {
                float next = phase + delta;
                return next >= 1f ? next - 1f : next;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private static float Pulse(float phase)
            {
                float x = 1f - Math.Abs(2f * phase - 1f);
                return x * x;
            }

            private static float NextArrival(DeterministicRng r)
            {
                return (float)-Math.Log(Math.Max(1e-7f, 1f - r.NextFloat()));
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float ComputeNyquistRollOff(float rawHz, float minHz, float fadeStartHz, float maxHz)
        {
            if (rawHz < minHz * 0.5f || rawHz > maxHz * 1.15f) return 0f;

            float lowAtten = rawHz < minHz
                ? MathEx.Clamp01((rawHz - minHz * 0.5f) / Math.Max(1f, minHz * 0.5f))
                : 1.0f;

            float highAtten = rawHz > fadeStartHz
                ? MathEx.Clamp01(1.0f - (rawHz - fadeStartHz) / Math.Max(1f, maxHz * 1.15f - fadeStartHz))
                : 1.0f;

            return lowAtten * highAtten;
        }

    }
}
