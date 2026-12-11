using System;
using System.Collections.Generic;

namespace PhysSE.Core
{
    public sealed class AudioAnalysisOptions
    {
        public int TopSpectralPeaks = 8;
        public float SegmentSec = 1.0f;
        public string SpectrogramPath;
        public int ImageWidth = 1200;
        public int ImageHeight = 960;
        public bool ComputeSpectrogramGrid = true;
    }

    [Serializable]
    public sealed class AudioBandEnergyRatios
    {
        public float SubLt80Hz;
        public float Low80To250Hz;
        public float LowMid250To800Hz;
        public float Mid800To2500Hz;
        public float HighMid2500To6000Hz;
        public float High6000To12000Hz;
        public float AirGt12000Hz;
    }

    [Serializable]
    public sealed class AudioTextureProfile
    {
        public float RmsFloor15PctDb;
        public float RmsMedianDb;
        public float RmsPeak95PctDb;
        public float FloorToPeakSpreadDb;
        public float SteadyFloorRatio;
        public int TransientBurstCount;
        public float TransientDensityPerSec;
        public float EnvelopeAutocorrMaxLag120To2000ms;
    }

    [Serializable]
    public sealed class AudioPhaseTransientProfile
    {
        public float TemporalPhaseCoherence;
        public float TemporalPhaseCoherence2kTo10k;
        public float SpectralPhaseCoherence;
        public float SpectralPhaseCoherence2kTo10k;
        public float ActiveCrestFactorDb;
        public float TimeDomainKurtosis;
        public float PeakToTail35MsDb;
        public float PeakToTail150MsDb;
        public float PrimaryAttackPeakTimeSec;
        public float PrimaryAttackRiseTimeMs;
        public float PrimaryAttackAsymmetry;
    }

    [Serializable]
    public sealed class AudioBandDecayStats
    {
        public float SubLowLt300HzT20Ms;
        public float Mid300To2kHzT20Ms;
        public float HighMid2kTo6kHzT20Ms;
        public float HighGt6kHzT20Ms;
    }

    [Serializable]
    public sealed class DiscreteOnsetReport
    {
        public float TimeSec;
        public float PeakDb;
        public float RiseTimeMs;
        public float Asymmetry;
        public float LocalPhaseCoherence;
        public float DeltaFromPrevMs;
    }

    [Serializable]
    public sealed class SpectralPeakReport
    {
        public float TimeSec;
        public float FreqHz;
        public float ProminenceDb;
        public float LocalSpectralCrest;
        public float LevelDb;
    }

    [Serializable]
    public sealed class AudioSegmentStats
    {
        public float StartSec;
        public float EndSec;
        public float PeakDb;
        public float RmsDb;
        public float CentroidHz;
    }

    [Serializable]
    public sealed class AudioFinding
    {
        public string Code;
        public string Severity;
        public string Message;
    }

    [Serializable]
    public sealed class AudioAnalysisReport
    {
        public float DurationSec;
        public int SampleRate;
        public int Channels;
        public float PeakLinear;
        public float PeakDb;
        public float RmsDb;
        public float CrestFactorDb;
        public bool IsSilent;
        public bool Clipped;
        public int ClippedSamples;
        public float DcOffset;
        public float? StereoCorrelation;
        public float? StereoBalanceDb;
        public float CentroidHz;
        public float Rolloff85Hz;
        public float MeanSpectralFlatness;
        public float MaxSpectralCrest;
        public AudioBandEnergyRatios BandEnergyRatios = new AudioBandEnergyRatios();
        public AudioTextureProfile TextureProfile = new AudioTextureProfile();
        public AudioPhaseTransientProfile PhaseTransientProfile = new AudioPhaseTransientProfile();
        public AudioBandDecayStats BandDecay = new AudioBandDecayStats();
        public List<DiscreteOnsetReport> DiscreteOnsets = new List<DiscreteOnsetReport>();
        public List<SpectralPeakReport> SpectralPeaks = new List<SpectralPeakReport>();
        public List<AudioSegmentStats> Segments = new List<AudioSegmentStats>();
        public List<AudioFinding> Findings = new List<AudioFinding>();
        public string SpectrogramPath;
    }

    /// <summary>
    /// 100% 客観的な物理音響計測およびマルチ解像度診断プロット生成エンジン (Pure C# DSP)。
    /// 用途別の解釈や良し悪し判定を行わず、レベル・帯域・複素STFT位相コヒーレンス・
    /// 離散オンセット・帯域別減衰時間・生波形ズーム・短窓/長窓スペクトログラムのみを返す。
    /// </summary>
    public static class AudioAnalyzer
    {
        private const int FftSize = 2048;
        private const int HopSize = 512;
        private const int PhaseFftSize = 512;
        private const int PhaseHopBase = 128;
        private const int ShortFftSize = 256;
        private const int ShortHopBase = 64;
        private const int LongVisHopBase = 256;
        private const int SpecLogBands = 96;

        public static AudioAnalysisReport Analyze(
            float[] samples,
            int channels,
            int sampleRate,
            AudioAnalysisOptions options = null)
        {
            if (samples == null) throw new ArgumentNullException(nameof(samples));
            options = options ?? new AudioAnalysisOptions();
            int ch = MathEx.Clamp(channels, 1, 2);
            int sr = MathEx.Clamp(sampleRate, 8000, 192000);
            int frames = samples.Length / ch;
            float durationSec = frames > 0 ? (float)frames / sr : 0f;

            var report = new AudioAnalysisReport
            {
                DurationSec = durationSec,
                SampleRate = sr,
                Channels = ch
            };

            if (frames <= 0)
            {
                report.IsSilent = true;
                report.Findings.Add(new AudioFinding { Code = "EMPTY_AUDIO", Severity = "error", Message = "音声フレームが空です。" });
                return report;
            }

            // 1. モノラル縮約・DC・Peak/RMS・ステレオ統計
            float[] mono = new float[frames];
            double sum = 0.0, sumSq = 0.0;
            float peakLin = 0f;
            int peakFrame = 0;
            int clipped = 0;
            bool hasNonFinite = false;

            double sumL2 = 0.0, sumR2 = 0.0, sumLR = 0.0;

            for (int f = 0; f < frames; f++)
            {
                if (ch == 1)
                {
                    float raw = samples[f];
                    if (float.IsNaN(raw) || float.IsInfinity(raw)) hasNonFinite = true;
                    float s = Sanitize(raw);
                    mono[f] = s;
                    float a = Math.Abs(s);
                    if (a > peakLin) { peakLin = a; peakFrame = f; }
                    if (a > 0.9999f) clipped++;
                    sum += s;
                    sumSq += (double)s * s;
                }
                else
                {
                    float rawL = samples[f * 2];
                    float rawR = samples[f * 2 + 1];
                    if (float.IsNaN(rawL) || float.IsInfinity(rawL) || float.IsNaN(rawR) || float.IsInfinity(rawR))
                        hasNonFinite = true;
                    float l = Sanitize(rawL);
                    float r = Sanitize(rawR);
                    float m = 0.5f * (l + r);
                    mono[f] = m;
                    float a = Math.Max(Math.Abs(l), Math.Abs(r));
                    if (a > peakLin) { peakLin = a; peakFrame = f; }
                    if (Math.Abs(l) > 0.9999f) clipped++;
                    if (Math.Abs(r) > 0.9999f) clipped++;
                    sum += m;
                    sumSq += 0.5 * ((double)l * l + (double)r * r);
                    sumL2 += (double)l * l;
                    sumR2 += (double)r * r;
                    sumLR += (double)l * r;
                }
            }

            float rmsLin = (float)Math.Sqrt(sumSq / frames);
            report.PeakLinear = peakLin;
            report.PeakDb = MathEx.LinearToDb(peakLin);
            report.RmsDb = MathEx.LinearToDb(rmsLin);
            report.CrestFactorDb = report.PeakDb - report.RmsDb;
            report.IsSilent = peakLin < 1e-4f;
            report.Clipped = clipped > 0 || hasNonFinite;
            report.ClippedSamples = clipped;
            report.DcOffset = (float)(sum / frames);

            if (ch == 2)
            {
                double denom = Math.Sqrt(Math.Max(1e-24, sumL2 * sumR2));
                report.StereoCorrelation = denom > 1e-12 ? (float)(sumLR / denom) : 0f;
                float lDb = MathEx.LinearToDb((float)Math.Sqrt(sumL2 / frames));
                float rDb = MathEx.LinearToDb((float)Math.Sqrt(sumR2 / frames));
                report.StereoBalanceDb = rDb - lDb;
            }

            // 2. 10ms RMS 包絡による定常 vs トランジェント & 自己相関解析
            int hop10Ms = Math.Max(16, (int)Math.Round(sr * 0.010f));
            int envLen = Math.Max(1, frames / hop10Ms);
            float[] envRms = new float[envLen];
            float[] envDb = new float[envLen];
            for (int i = 0; i < envLen; i++)
            {
                int s0 = i * hop10Ms;
                int s1 = Math.Min(frames, s0 + hop10Ms);
                double eSq = 0.0;
                for (int k = s0; k < s1; k++)
                    eSq += (double)mono[k] * mono[k];
                float r = (float)Math.Sqrt(eSq / Math.Max(1, s1 - s0));
                envRms[i] = r;
                envDb[i] = MathEx.LinearToDb(r);
            }

            ComputeTextureProfile(envRms, envDb, durationSec, report.PeakDb, report.TextureProfile);

            // 2b. 複素STFT(512pt)による位相コヒーレンス・離散オンセット・帯域別T20減衰・時間領域過渡統計
            ComputePhaseTransientAndDecay(mono, sr, peakFrame, report.PeakDb, envRms, envDb, hop10Ms,
                report.PhaseTransientProfile, report.BandDecay, report.DiscreteOnsets);

            // 3. STFT (2048点 Hann 窓 / hop 512点) によるスペクトル・7帯域・全帯域局所スペクトルピーク計測
            int stftFrames = frames >= FftSize ? 1 + (frames - FftSize) / HopSize : 1;
            int halfBins = FftSize / 2;
            float[] hann = BuildHannWindow(FftSize);
            double[] re = new double[FftSize];
            double[] im = new double[FftSize];
            double[] binPowerAccum = new double[halfBins];

            double weightedCentroidNum = 0.0;
            double weightedCentroidDen = 1e-18;
            double flatnessSum = 0.0;
            int activeSpecFrames = 0;
            float maxCrest = 0f;

            var peakCandidates = new List<SpectralPeakReport>();
            double binHz = (double)sr / FftSize;
            int minPeakBin = Math.Max(2, (int)Math.Ceiling(60.0 / binHz));
            int maxPeakBin = Math.Min(halfBins - 6, (int)Math.Floor(Math.Min(16000.0, sr * 0.45) / binHz));
            float[] magDbScratch = new float[halfBins];
            float[] localBgScratch = new float[32];

            // セグメント別集計準備
            float segSec = MathEx.Clamp(options.SegmentSec, 0.05f, 5.0f);
            int segCount = Math.Max(1, (int)Math.Ceiling(Math.Max(0.01f, durationSec) / segSec));
            double[] segCentroidNum = new double[segCount];
            double[] segCentroidDen = new double[segCount];

            for (int sf = 0; sf < stftFrames; sf++)
            {
                int startSample = Math.Min(Math.Max(0, frames - FftSize), sf * HopSize);
                Array.Clear(re, 0, FftSize);
                Array.Clear(im, 0, FftSize);
                int copyLen = Math.Min(FftSize, frames - startSample);
                double rawWinSq = 0.0;
                for (int i = 0; i < copyLen; i++)
                {
                    float sRaw = mono[startSample + i];
                    rawWinSq += (double)sRaw * sRaw;
                    re[i] = sRaw * hann[i];
                }

                FftInPlace(re, im, FftSize);

                double framePower = 0.0;
                double frameCentroidNum = 0.0;
                double logGeoSum = 0.0;
                double arithMeanSum = 0.0;
                int flatBins = 0;
                double maxBinPow = 0.0;
                double sumBinPowAll = 1e-24;

                for (int k = 1; k < halfBins; k++)
                {
                    double p = re[k] * re[k] + im[k] * im[k];
                    binPowerAccum[k] += p;
                    framePower += p;
                    double fHz = k * binHz;
                    frameCentroidNum += fHz * p;
                    magDbScratch[k] = 10.0f * (float)Math.Log10(Math.Max(1e-16, p));

                    if (fHz >= 80.0 && fHz <= 14000.0)
                    {
                        logGeoSum += Math.Log(Math.Max(1e-16, p));
                        arithMeanSum += p;
                        flatBins++;
                        if (p > maxBinPow) maxBinPow = p;
                        sumBinPowAll += p;
                    }
                }

                float frameCenterSec = (startSample + FftSize * 0.5f) / sr;
                int segIdx = MathEx.Clamp((int)(frameCenterSec / segSec), 0, segCount - 1);
                segCentroidNum[segIdx] += frameCentroidNum;
                segCentroidDen[segIdx] += framePower;

                float frameRmsDb = MathEx.LinearToDb((float)Math.Sqrt(rawWinSq / Math.Max(1, copyLen)));
                if (framePower > 1e-10)
                {
                    activeSpecFrames++;
                    weightedCentroidNum += frameCentroidNum;
                    weightedCentroidDen += framePower;

                    if (flatBins > 0)
                    {
                        double geoMean = Math.Exp(logGeoSum / flatBins);
                        double arithMean = arithMeanSum / flatBins;
                        double flatness = geoMean / Math.Max(1e-16, arithMean);
                        double crest = maxBinPow / Math.Max(1e-16, arithMean);
                        flatnessSum += flatness;
                        if (crest > maxCrest) maxCrest = (float)crest;

                        // 全帯域の客観的な狭帯域スペクトル突出ピーク計測（特定帯域優遇なし）
                        if (frameRmsDb > Math.Max(-58f, report.PeakDb - 45f))
                        {
                            int bestBin = -1;
                            float bestProm = 0f;
                            for (int k = minPeakBin; k <= maxPeakBin; k++)
                            {
                                int cnt = 0;
                                for (int off = -10; off <= 10; off++)
                                {
                                    if (Math.Abs(off) < 3) continue;
                                    int nb = k + off;
                                    if (nb >= 1 && nb < halfBins)
                                        localBgScratch[cnt++] = magDbScratch[nb];
                                }
                                if (cnt < 6) continue;
                                Array.Sort(localBgScratch, 0, cnt);
                                float medDb = localBgScratch[cnt / 2];
                                float prom = magDbScratch[k] - medDb;
                                if (prom > bestProm)
                                {
                                    bestProm = prom;
                                    bestBin = k;
                                }
                            }

                            if (bestBin > 0 && bestProm >= 11.5f)
                            {
                                peakCandidates.Add(new SpectralPeakReport
                                {
                                    TimeSec = frameCenterSec,
                                    FreqHz = (float)(bestBin * binHz),
                                    ProminenceDb = bestProm,
                                    LocalSpectralCrest = (float)crest,
                                    LevelDb = frameRmsDb
                                });
                            }
                        }
                    }
                }
            }

            report.CentroidHz = (float)(weightedCentroidNum / weightedCentroidDen);
            report.MeanSpectralFlatness = activeSpecFrames > 0 ? (float)(flatnessSum / activeSpecFrames) : 0f;
            report.MaxSpectralCrest = maxCrest;

            // 7帯域比率 & Rolloff 85%
            ComputeBandRatiosAndRolloff(binPowerAccum, halfBins, binHz, report.BandEnergyRatios, out float rolloff85);
            report.Rolloff85Hz = rolloff85;

            // 全帯域突出スペクトルピークの客観集約
            int requestedPeaks = MathEx.Clamp(options.TopSpectralPeaks, 1, 20);
            report.SpectralPeaks = SelectClusteredSpectralPeaks(peakCandidates, requestedPeaks);

            // セグメント別 Peak / RMS / Centroid
            for (int s = 0; s < segCount; s++)
            {
                float t0 = s * segSec;
                float t1 = Math.Min(durationSec, (s + 1) * segSec);
                int f0 = MathEx.Clamp((int)(t0 * sr), 0, frames);
                int f1 = MathEx.Clamp((int)(t1 * sr), f0, frames);
                float segPk = 0f;
                double segSq = 0.0;
                for (int f = f0; f < f1; f++)
                {
                    float a = Math.Abs(mono[f]);
                    if (a > segPk) segPk = a;
                    segSq += (double)mono[f] * mono[f];
                }
                float segRms = (float)Math.Sqrt(segSq / Math.Max(1, f1 - f0));
                float segCent = segCentroidDen[s] > 1e-16 ? (float)(segCentroidNum[s] / segCentroidDen[s]) : 0f;
                report.Segments.Add(new AudioSegmentStats
                {
                    StartSec = t0,
                    EndSec = t1,
                    PeakDb = MathEx.LinearToDb(segPk),
                    RmsDb = MathEx.LinearToDb(segRms),
                    CentroidHz = segCent
                });
            }

            // 4. 明確な信号破綻（クリップ・DC オフセット等）のみを Findings へ通知
            PopulateFindings(report);

            // 5. 要望時 5パネル マルチ解像度診断 PNG 描画
            if (!string.IsNullOrWhiteSpace(options.SpectrogramPath))
            {
                int w = MathEx.Clamp(options.ImageWidth, 480, 2400);
                int h = MathEx.Clamp(options.ImageHeight, 480, 2000);
                int plotW = Math.Max(100, w - 82);

                float[,] shortSpecGrid = BuildLogSpecGrid(mono, sr, ShortFftSize, Math.Max(ShortHopBase, frames / (plotW * 2)), out float shortMaxDb);
                float[,] longSpecGrid = BuildLogSpecGrid(mono, sr, FftSize, Math.Max(LongVisHopBase, frames / (plotW * 2)), out float longMaxDb);

                RenderDiagnosticPng(
                    options.SpectrogramPath,
                    mono,
                    sr,
                    peakFrame,
                    envRms,
                    shortSpecGrid,
                    shortMaxDb,
                    longSpecGrid,
                    longMaxDb,
                    report,
                    w,
                    h);
                report.SpectrogramPath = System.IO.Path.GetFullPath(options.SpectrogramPath);
            }

            return report;
        }

        private static float Sanitize(float v) => (float.IsNaN(v) || float.IsInfinity(v)) ? 0f : v;

        private static double WrapPhase(double rad)
        {
            const double twoPi = 2.0 * Math.PI;
            rad = (rad + Math.PI) % twoPi;
            if (rad < 0.0) rad += twoPi;
            return rad - Math.PI;
        }

        private static void ComputePhaseTransientAndDecay(
            float[] mono,
            int sr,
            int peakFrame,
            float peakDb,
            float[] envRms,
            float[] envDb,
            int hop10Ms,
            AudioPhaseTransientProfile profile,
            AudioBandDecayStats bandDecay,
            List<DiscreteOnsetReport> discreteOnsets)
        {
            int frames = mono.Length;
            profile.PrimaryAttackPeakTimeSec = (float)peakFrame / sr;

            // アクティブ区間クレストファクター & 時間領域尖度 (Excess Kurtosis)
            float activeFloorDb = Math.Max(-55f, peakDb - 40f);
            double activeSqSum = 0.0;
            double activePow4Sum = 0.0;
            long activeSampleCount = 0;
            for (int i = 0; i < envDb.Length; i++)
            {
                if (envDb[i] < activeFloorDb) continue;
                int s0 = i * hop10Ms;
                int s1 = Math.Min(frames, s0 + hop10Ms);
                for (int k = s0; k < s1; k++)
                {
                    double x = mono[k];
                    double x2 = x * x;
                    activeSqSum += x2;
                    activePow4Sum += x2 * x2;
                    activeSampleCount++;
                }
            }

            if (activeSampleCount > 0 && activeSqSum > 1e-18)
            {
                double meanSq = activeSqSum / activeSampleCount;
                float activeRmsDb = MathEx.LinearToDb((float)Math.Sqrt(meanSq));
                profile.ActiveCrestFactorDb = peakDb - activeRmsDb;
                double meanPow4 = activePow4Sum / activeSampleCount;
                double kurt = (meanPow4 / Math.Max(1e-24, meanSq * meanSq)) - 3.0;
                profile.TimeDomainKurtosis = (float)MathEx.Clamp((float)kurt, -3f, 10000f);
            }

            // Peak-to-Tail 比率 (peak + 35ms [25..45ms], peak + 150ms [130..170ms])
            profile.PeakToTail35MsDb = ComputePeakToTailDb(mono, sr, peakFrame, peakDb, 0.025f, 0.045f);
            profile.PeakToTail150MsDb = ComputePeakToTailDb(mono, sr, peakFrame, peakDb, 0.130f, 0.170f);

            // 主アタック立ち上がり時間 (10%->90%) & 波形極性非対称性
            MeasureLocalAttackStats(mono, sr, peakFrame, out float primaryRiseMs, out float primaryAsym);
            profile.PrimaryAttackRiseTimeMs = primaryRiseMs;
            profile.PrimaryAttackAsymmetry = primaryAsym;

            // 512点複素STFTによる位相コヒーレンス・複素領域オンセット・4帯域減衰計測
            int hop = Math.Max(PhaseHopBase, frames / 4000);
            int nFrames = frames >= PhaseFftSize ? 1 + (frames - PhaseFftSize) / hop : 1;
            int halfBins = PhaseFftSize / 2;
            float[] hann = BuildHannWindow(PhaseFftSize);
            double[] re = new double[PhaseFftSize];
            double[] im = new double[PhaseFftSize];
            double[] mag = new double[halfBins];
            double[] phase = new double[halfBins];
            double[] prevMag = new double[halfBins];
            double[] prevPhase = new double[halfBins];
            double[] prevPrevPhase = new double[halfBins];

            double binHz = (double)sr / PhaseFftSize;
            float[] cdFlux = new float[nFrames];
            float[] frameSpecCoh = new float[nFrames];
            float[] band0 = new float[nFrames]; // < 300 Hz
            float[] band1 = new float[nFrames]; // 300 .. 2000 Hz
            float[] band2 = new float[nFrames]; // 2000 .. 6000 Hz
            float[] band3 = new float[nFrames]; // > 6000 Hz

            double tempWpdNum = 0.0, tempWpdDen = 0.0;
            double tempWpdHfNum = 0.0, tempWpdHfDen = 0.0;
            double specWpdNum = 0.0, specWpdDen = 0.0;
            double specWpdHfNum = 0.0, specWpdHfDen = 0.0;

            for (int t = 0; t < nFrames; t++)
            {
                int startSample = Math.Min(Math.Max(0, frames - PhaseFftSize), t * hop);
                Array.Clear(re, 0, PhaseFftSize);
                Array.Clear(im, 0, PhaseFftSize);
                int copyLen = Math.Min(PhaseFftSize, frames - startSample);
                double rawSq = 0.0;
                for (int i = 0; i < copyLen; i++)
                {
                    float s = mono[startSample + i];
                    rawSq += (double)s * s;
                    re[i] = s * hann[i];
                }

                FftInPlace(re, im, PhaseFftSize);

                float frameRmsDb = MathEx.LinearToDb((float)Math.Sqrt(rawSq / Math.Max(1, copyLen)));
                bool isActive = frameRmsDb > activeFloorDb;

                double b0 = 0.0, b1 = 0.0, b2 = 0.0, b3 = 0.0;
                for (int k = 1; k < halfBins; k++)
                {
                    double p = re[k] * re[k] + im[k] * im[k];
                    mag[k] = Math.Sqrt(p);
                    phase[k] = Math.Atan2(im[k], re[k]);

                    double fHz = k * binHz;
                    if (fHz < 300.0) b0 += p;
                    else if (fHz < 2000.0) b1 += p;
                    else if (fHz < 6000.0) b2 += p;
                    else b3 += p;
                }
                band0[t] = (float)b0;
                band1[t] = (float)b1;
                band2[t] = (float)b2;
                band3[t] = (float)b3;

                // クロス周波数位相コヒーレンス (群遅延一貫性: 2次周波数差分)
                double fSpecNum = 0.0, fSpecDen = 0.0;
                double fSpecHfNum = 0.0, fSpecHfDen = 0.0;
                for (int k = 3; k < halfBins; k++)
                {
                    double fHz = k * binHz;
                    if (fHz < 200.0 || fHz > 14000.0) continue;
                    double d2 = Math.Abs(WrapPhase(phase[k] - 2.0 * phase[k - 1] + phase[k - 2]));
                    double w = mag[k];
                    fSpecNum += w * d2;
                    fSpecDen += w;
                    if (fHz >= 2000.0 && fHz <= 10000.0)
                    {
                        fSpecHfNum += w * d2;
                        fSpecHfDen += w;
                    }
                }
                frameSpecCoh[t] = fSpecDen > 1e-12 ? (float)MathEx.Clamp01((float)(1.0 - (fSpecNum / fSpecDen) / Math.PI)) : 0f;

                if (isActive && fSpecDen > 1e-12)
                {
                    specWpdNum += fSpecNum;
                    specWpdDen += fSpecDen;
                    if (fSpecHfDen > 1e-12)
                    {
                        specWpdHfNum += fSpecHfNum;
                        specWpdHfDen += fSpecHfDen;
                    }
                }

                // 時間方向位相予測誤差 (WPD) & 複素領域オンセットフラックス (CD-ODF)
                if (t >= 2)
                {
                    double flux = 0.0;
                    for (int k = 1; k < halfBins; k++)
                    {
                        double fHz = k * binHz;
                        double predPhase = 2.0 * prevPhase[k] - prevPrevPhase[k];
                        if (isActive && fHz >= 80.0 && fHz <= 14000.0)
                        {
                            double dev = Math.Abs(WrapPhase(phase[k] - predPhase));
                            double w = mag[k];
                            tempWpdNum += w * dev;
                            tempWpdDen += w;
                            if (fHz >= 2000.0 && fHz <= 10000.0)
                            {
                                tempWpdHfNum += w * dev;
                                tempWpdHfDen += w;
                            }
                        }

                        if (fHz >= 80.0 && fHz <= 16000.0)
                        {
                            double predRe = prevMag[k] * Math.Cos(predPhase);
                            double predIm = prevMag[k] * Math.Sin(predPhase);
                            double dr = re[k] - predRe;
                            double di = im[k] - predIm;
                            // エネルギー増加方向を重み付けした複素領域オンセットフラックス
                            double cd = Math.Sqrt(dr * dr + di * di);
                            if (mag[k] >= prevMag[k] * 0.75)
                                flux += cd;
                        }
                    }
                    cdFlux[t] = (float)flux;
                }

                Array.Copy(prevPhase, prevPrevPhase, halfBins);
                Array.Copy(phase, prevPhase, halfBins);
                Array.Copy(mag, prevMag, halfBins);
            }

            profile.TemporalPhaseCoherence = tempWpdDen > 1e-12
                ? MathEx.Clamp01((float)(1.0 - (tempWpdNum / tempWpdDen) / Math.PI)) : 0f;
            profile.TemporalPhaseCoherence2kTo10k = tempWpdHfDen > 1e-12
                ? MathEx.Clamp01((float)(1.0 - (tempWpdHfNum / tempWpdHfDen) / Math.PI)) : 0f;
            profile.SpectralPhaseCoherence = specWpdDen > 1e-12
                ? MathEx.Clamp01((float)(1.0 - (specWpdNum / specWpdDen) / Math.PI)) : 0f;
            profile.SpectralPhaseCoherence2kTo10k = specWpdHfDen > 1e-12
                ? MathEx.Clamp01((float)(1.0 - (specWpdHfNum / specWpdHfDen) / Math.PI)) : 0f;

            // 4帯域 T20 減衰時間 [ms]
            float hopMs = 1000.0f * hop / sr;
            bandDecay.SubLowLt300HzT20Ms = ComputeBandT20Ms(band0, hopMs);
            bandDecay.Mid300To2kHzT20Ms = ComputeBandT20Ms(band1, hopMs);
            bandDecay.HighMid2kTo6kHzT20Ms = ComputeBandT20Ms(band2, hopMs);
            bandDecay.HighGt6kHzT20Ms = ComputeBandT20Ms(band3, hopMs);

            // 離散オンセット検出 (最小間隔 8ms, 最大 16件)
            DetectDiscreteOnsets(mono, sr, hop, cdFlux, frameSpecCoh, peakDb, discreteOnsets);
        }

        private static float ComputePeakToTailDb(float[] mono, int sr, int peakFrame, float peakDb, float startOffsetSec, float endOffsetSec)
        {
            int s0 = peakFrame + (int)Math.Round(startOffsetSec * sr);
            int s1 = Math.Min(mono.Length, peakFrame + (int)Math.Round(endOffsetSec * sr));
            if (s0 >= mono.Length || s1 - s0 < 8) return -1f;
            double sq = 0.0;
            for (int i = s0; i < s1; i++)
                sq += (double)mono[i] * mono[i];
            float tailDb = MathEx.LinearToDb((float)Math.Sqrt(sq / (s1 - s0)));
            return Math.Max(0f, peakDb - tailDb);
        }

        private static void MeasureLocalAttackStats(float[] mono, int sr, int peakSample, out float riseTimeMs, out float asymmetry)
        {
            int frames = mono.Length;
            int halfAsymWin = Math.Max(8, (int)Math.Round(sr * 0.004f));
            int a0 = Math.Max(0, peakSample - halfAsymWin);
            int a1 = Math.Min(frames - 1, peakSample + halfAsymWin);
            float maxPos = 0f, maxNeg = 0f;
            for (int i = a0; i <= a1; i++)
            {
                if (mono[i] > maxPos) maxPos = mono[i];
                if (-mono[i] > maxNeg) maxNeg = -mono[i];
            }
            float sumPN = maxPos + maxNeg;
            asymmetry = sumPN > 1e-7f ? (maxPos - maxNeg) / sumPN : 0f;

            // 10% -> 90% 立ち上がり時間 (0.25ms スライディングピーク包絡で peakSample から最大 20ms 遡及)
            float localPeak = Math.Max(maxPos, maxNeg);
            if (localPeak < 1e-6f)
            {
                riseTimeMs = 0f;
                return;
            }
            int lookback = Math.Min(peakSample, (int)Math.Round(sr * 0.020f));
            int envWin = Math.Max(1, (int)Math.Round(sr * 0.00025f));
            int idx90 = peakSample;
            int idx10 = Math.Max(0, peakSample - lookback);
            bool found90 = false;

            for (int i = peakSample; i >= peakSample - lookback; i--)
            {
                int w0 = Math.Max(0, i - envWin);
                int w1 = Math.Min(frames - 1, i + envWin);
                float env = 0f;
                for (int k = w0; k <= w1; k++)
                {
                    float a = Math.Abs(mono[k]);
                    if (a > env) env = a;
                }
                if (!found90 && env <= localPeak * 0.90f)
                {
                    idx90 = Math.Min(peakSample, i + 1);
                    found90 = true;
                }
                if (found90 && env <= localPeak * 0.10f)
                {
                    idx10 = i;
                    break;
                }
            }

            riseTimeMs = Math.Max(0.02f, 1000.0f * (idx90 - idx10) / sr);
        }

        private static float ComputeBandT20Ms(float[] bandPow, float hopMs)
        {
            int n = bandPow.Length;
            if (n < 4) return -1f;

            // 10ms 移動平均で包絡平滑化
            int smoothWin = Math.Max(1, (int)Math.Round(10.0f / Math.Max(0.5f, hopMs)));
            float[] smooth = new float[n];
            double acc = 0.0;
            for (int i = 0; i < n; i++)
            {
                acc += bandPow[i];
                if (i >= smoothWin) acc -= bandPow[i - smoothWin];
                int denom = Math.Min(i + 1, smoothWin);
                smooth[i] = (float)(acc / denom);
            }

            float maxP = 0f;
            int peakIdx = 0;
            for (int i = 0; i < n; i++)
            {
                if (smooth[i] > maxP)
                {
                    maxP = smooth[i];
                    peakIdx = i;
                }
            }
            if (maxP < 1e-12f) return -1f;

            float threshold = maxP * 0.01f; // -20 dB power
            for (int i = peakIdx + 1; i < n; i++)
            {
                if (smooth[i] <= threshold)
                    return (i - peakIdx) * hopMs;
            }
            return -1f;
        }

        private static void DetectDiscreteOnsets(
            float[] mono,
            int sr,
            int hop,
            float[] cdFlux,
            float[] frameSpecCoh,
            float globalPeakDb,
            List<DiscreteOnsetReport> output)
        {
            int n = cdFlux.Length;
            if (n < 4) return;

            float maxFlux = 0f;
            for (int i = 0; i < n; i++)
                if (cdFlux[i] > maxFlux) maxFlux = cdFlux[i];
            if (maxFlux < 1e-7f) return;

            int minSepFrames = Math.Max(1, (int)Math.Round(0.008 * sr / hop));
            float minPeakDb = Math.Max(-52f, globalPeakDb - 30f);
            float[] localBuf = new float[21];
            var rawOnsets = new List<DiscreteOnsetReport>();
            int lastPickedFrame = -minSepFrames;

            for (int t = 2; t < n - 1; t++)
            {
                float v = cdFlux[t];
                if (v < maxFlux * 0.07f) continue;
                if (v <= cdFlux[t - 1] || v < cdFlux[t + 1]) continue;
                if (t - lastPickedFrame < minSepFrames) continue;

                int w0 = Math.Max(0, t - 8);
                int w1 = Math.Min(n - 1, t + 8);
                int cnt = 0;
                for (int j = w0; j <= w1 && cnt < localBuf.Length; j++)
                    localBuf[cnt++] = cdFlux[j];
                Array.Sort(localBuf, 0, cnt);
                float med = localBuf[cnt / 2];

                float madSum = 0f;
                for (int j = 0; j < cnt; j++)
                    madSum += Math.Abs(localBuf[j] - med);
                float mad = madSum / Math.Max(1, cnt);
                float thresh = med + 1.8f * mad + maxFlux * 0.04f;
                if (v < thresh) continue;

                // 近傍 [-4ms .. +8ms] で正確な時間領域ピークサンプルを特定
                int centerSample = MathEx.Clamp(t * hop + PhaseFftSize / 2, 0, mono.Length - 1);
                int s0 = Math.Max(0, centerSample - (int)Math.Round(sr * 0.004f));
                int s1 = Math.Min(mono.Length - 1, centerSample + (int)Math.Round(sr * 0.008f));
                float pkLin = 0f;
                int pkIdx = centerSample;
                for (int s = s0; s <= s1; s++)
                {
                    float a = Math.Abs(mono[s]);
                    if (a > pkLin) { pkLin = a; pkIdx = s; }
                }

                float pkDb = MathEx.LinearToDb(pkLin);
                if (pkDb < minPeakDb) continue;

                MeasureLocalAttackStats(mono, sr, pkIdx, out float riseMs, out float asym);
                float timeSec = (float)pkIdx / sr;

                // 直前オンセットと 6ms 未満なら強い方を残す
                if (rawOnsets.Count > 0 && (timeSec - rawOnsets[rawOnsets.Count - 1].TimeSec) < 0.006f)
                {
                    if (pkDb > rawOnsets[rawOnsets.Count - 1].PeakDb)
                    {
                        rawOnsets[rawOnsets.Count - 1] = new DiscreteOnsetReport
                        {
                            TimeSec = timeSec,
                            PeakDb = pkDb,
                            RiseTimeMs = riseMs,
                            Asymmetry = asym,
                            LocalPhaseCoherence = frameSpecCoh[t]
                        };
                    }
                    lastPickedFrame = t;
                    continue;
                }

                rawOnsets.Add(new DiscreteOnsetReport
                {
                    TimeSec = timeSec,
                    PeakDb = pkDb,
                    RiseTimeMs = riseMs,
                    Asymmetry = asym,
                    LocalPhaseCoherence = frameSpecCoh[t]
                });
                lastPickedFrame = t;
            }

            // 16件超なら PeakDb 上位 16 件を採用して時系列順に並べる
            if (rawOnsets.Count > 16)
            {
                rawOnsets.Sort((a, b) => b.PeakDb.CompareTo(a.PeakDb));
                rawOnsets.RemoveRange(16, rawOnsets.Count - 16);
                rawOnsets.Sort((a, b) => a.TimeSec.CompareTo(b.TimeSec));
            }

            for (int i = 0; i < rawOnsets.Count; i++)
            {
                rawOnsets[i].DeltaFromPrevMs = i == 0 ? 0f : (rawOnsets[i].TimeSec - rawOnsets[i - 1].TimeSec) * 1000.0f;
                output.Add(rawOnsets[i]);
            }
        }

        private static void ComputeTextureProfile(
            float[] envRms, float[] envDb, float durationSec, float peakDb, AudioTextureProfile profile)
        {
            int n = envDb.Length;
            float[] sortedDb = new float[n];
            Array.Copy(envDb, sortedDb, n);
            Array.Sort(sortedDb);

            float floorDb = sortedDb[MathEx.Clamp((int)(n * 0.15f), 0, n - 1)];
            float medianDb = sortedDb[n / 2];
            float p95Db = sortedDb[MathEx.Clamp((int)(n * 0.95f), 0, n - 1)];

            profile.RmsFloor15PctDb = floorDb;
            profile.RmsMedianDb = medianDb;
            profile.RmsPeak95PctDb = p95Db;
            profile.FloorToPeakSpreadDb = p95Db - floorDb;

            double totalE = 1e-18, floorE = 0.0;
            float floorLin = MathEx.DbToLinear(floorDb);
            for (int i = 0; i < n; i++)
            {
                double e = (double)envRms[i] * envRms[i];
                totalE += e;
                floorE += Math.Min(e, (double)floorLin * floorLin);
            }
            profile.SteadyFloorRatio = (float)Math.Min(1.0, floorE / totalE);

            // トランジェント粒立ち検出（局所中央値 + 5.5dB 以上のピークかつ極小無音でないもの）
            int bursts = 0;
            float minBurstDb = Math.Max(-52f, peakDb - 36f);
            for (int i = 1; i < n - 1; i++)
            {
                if (envDb[i] < minBurstDb) continue;
                if (envDb[i] > envDb[i - 1] && envDb[i] >= envDb[i + 1])
                {
                    float localBase = Math.Min(envDb[Math.Max(0, i - 4)], envDb[Math.Min(n - 1, i + 4)]);
                    if (envDb[i] - localBase >= 5.5f)
                        bursts++;
                }
            }
            profile.TransientBurstCount = bursts;
            profile.TransientDensityPerSec = durationSec > 0.01f ? bursts / durationSec : 0f;

            // 包絡自己相関 (lag 120ms..2000ms)
            float maxAc = 0f;
            if (n >= 40)
            {
                double mean = 0.0;
                for (int i = 0; i < n; i++) mean += envRms[i];
                mean /= n;
                double varSum = 0.0;
                for (int i = 0; i < n; i++)
                {
                    double d = envRms[i] - mean;
                    varSum += d * d;
                }
                if (varSum > 1e-12)
                {
                    int lagMin = 12; // 120ms
                    int lagMax = Math.Min(n / 2, 200); // 2000ms
                    for (int lag = lagMin; lag <= lagMax; lag++)
                    {
                        double ac = 0.0;
                        int count = n - lag;
                        for (int i = 0; i < count; i++)
                            ac += (envRms[i] - mean) * (envRms[i + lag] - mean);
                        float normAc = (float)(ac / varSum);
                        if (normAc > maxAc) maxAc = normAc;
                    }
                }
            }
            profile.EnvelopeAutocorrMaxLag120To2000ms = maxAc;
        }

        private static void ComputeBandRatiosAndRolloff(
            double[] binPower, int halfBins, double binHz, AudioBandEnergyRatios ratios, out float rolloff85Hz)
        {
            double bSub = 0, bLow = 0, bLowMid = 0, bMid = 0, bHighMid = 0, bHigh = 0, bAir = 0, total = 1e-18;
            for (int k = 1; k < halfBins; k++)
            {
                double f = k * binHz;
                double p = binPower[k];
                total += p;
                if (f < 80.0) bSub += p;
                else if (f < 250.0) bLow += p;
                else if (f < 800.0) bLowMid += p;
                else if (f < 2500.0) bMid += p;
                else if (f < 6000.0) bHighMid += p;
                else if (f < 12000.0) bHigh += p;
                else bAir += p;
            }

            ratios.SubLt80Hz = (float)(bSub / total);
            ratios.Low80To250Hz = (float)(bLow / total);
            ratios.LowMid250To800Hz = (float)(bLowMid / total);
            ratios.Mid800To2500Hz = (float)(bMid / total);
            ratios.HighMid2500To6000Hz = (float)(bHighMid / total);
            ratios.High6000To12000Hz = (float)(bHigh / total);
            ratios.AirGt12000Hz = (float)(bAir / total);

            double cum = 0.0;
            double target85 = total * 0.85;
            rolloff85Hz = (float)((halfBins - 1) * binHz);
            for (int k = 1; k < halfBins; k++)
            {
                cum += binPower[k];
                if (cum >= target85)
                {
                    rolloff85Hz = (float)(k * binHz);
                    break;
                }
            }
        }

        private static List<SpectralPeakReport> SelectClusteredSpectralPeaks(
            List<SpectralPeakReport> candidates,
            int maxCount)
        {
            var clustered = new List<SpectralPeakReport>();
            candidates.Sort((a, b) => b.ProminenceDb.CompareTo(a.ProminenceDb));

            for (int i = 0; i < candidates.Count && clustered.Count < maxCount; i++)
            {
                SpectralPeakReport cand = candidates[i];
                bool merged = false;
                for (int j = 0; j < clustered.Count; j++)
                {
                    SpectralPeakReport ex = clustered[j];
                    if (Math.Abs(cand.TimeSec - ex.TimeSec) < 0.075f
                        && Math.Abs(cand.FreqHz - ex.FreqHz) <= Math.Max(90f, ex.FreqHz * 0.18f))
                    {
                        merged = true;
                        break;
                    }
                }
                if (!merged)
                    clustered.Add(cand);
            }

            clustered.Sort((a, b) => a.TimeSec.CompareTo(b.TimeSec));
            return clustered;
        }

        private static void PopulateFindings(AudioAnalysisReport report)
        {
            if (report.ClippedSamples > 0)
            {
                report.Findings.Add(new AudioFinding
                {
                    Code = "CLIPPING_DETECTED",
                    Severity = "warning",
                    Message = $"フルスケール超過によるクリップが {report.ClippedSamples} サンプル検出されました。"
                });
            }
            if (Math.Abs(report.DcOffset) > 0.01f)
            {
                report.Findings.Add(new AudioFinding
                {
                    Code = "DC_OFFSET",
                    Severity = "warning",
                    Message = $"DC オフセット ({report.DcOffset:F4}) が閾値 (0.01) を超えています。"
                });
            }
        }

        private static float[,] BuildLogSpecGrid(float[] mono, int sr, int fftSize, int hopSize, out float maxSpecDb)
        {
            int frames = mono.Length;
            int hop = Math.Max(16, hopSize);
            int stftFrames = frames >= fftSize ? 1 + (frames - fftSize) / hop : 1;
            int halfBins = fftSize / 2;
            float[] hann = BuildHannWindow(fftSize);
            double[] re = new double[fftSize];
            double[] im = new double[fftSize];
            double binHz = (double)sr / fftSize;
            float[,] grid = new float[stftFrames, SpecLogBands];
            double fMin = 40.0;
            double fMax = Math.Min(18000.0, sr * 0.45);
            double logRatio = Math.Log(fMax / fMin);
            double fullScalePower = (fftSize * 0.25) * (fftSize * 0.25);

            maxSpecDb = -90f;

            for (int sf = 0; sf < stftFrames; sf++)
            {
                int startSample = Math.Min(Math.Max(0, frames - fftSize), sf * hop);
                Array.Clear(re, 0, fftSize);
                Array.Clear(im, 0, fftSize);
                int copyLen = Math.Min(fftSize, frames - startSample);
                for (int i = 0; i < copyLen; i++)
                    re[i] = mono[startSample + i] * hann[i];

                FftInPlace(re, im, fftSize);

                for (int b = 0; b < SpecLogBands; b++)
                {
                    double f0 = fMin * Math.Exp(logRatio * ((double)b / SpecLogBands));
                    double f1 = fMin * Math.Exp(logRatio * ((double)(b + 1) / SpecLogBands));
                    int k0 = MathEx.Clamp((int)Math.Floor(f0 / binHz), 1, halfBins - 1);
                    int k1 = MathEx.Clamp((int)Math.Ceiling(f1 / binHz), k0, halfBins - 1);

                    double maxP = 1e-14;
                    for (int k = k0; k <= k1; k++)
                    {
                        double p = re[k] * re[k] + im[k] * im[k];
                        if (p > maxP) maxP = p;
                    }
                    float db = 10.0f * (float)Math.Log10(Math.Max(1e-14, maxP / fullScalePower));
                    grid[sf, b] = db;
                    if (db > maxSpecDb) maxSpecDb = db;
                }
            }

            if (maxSpecDb < -60f) maxSpecDb = -60f;
            return grid;
        }

        private static void RenderDiagnosticPng(
            string outputPath,
            float[] mono,
            int sr,
            int peakFrame,
            float[] envRms,
            float[,] shortSpecGrid,
            float shortMaxDb,
            float[,] longSpecGrid,
            float longMaxDb,
            AudioAnalysisReport report,
            int w,
            int h)
        {
            byte[] rgb = new byte[w * h * 3];
            PngWriter.FillRect(rgb, w, h, 0, 0, w, h, 20, 24, 32);

            int padL = 62, padR = 20, padTop = 26, padBot = 24;
            int plotW = Math.Max(100, w - padL - padR);
            int gap = 14;
            int totalUsable = Math.Max(200, h - padTop - padBot - gap * 4);

            int hFullWave = totalUsable * 14 / 100;
            int hZoomWave = totalUsable * 19 / 100;
            int hDbEnv = totalUsable * 15 / 100;
            int hShortSpec = totalUsable * 26 / 100;
            int hLongSpec = Math.Max(60, totalUsable - hFullWave - hZoomWave - hDbEnv - hShortSpec);

            int yFull = padTop;
            int yZoom = yFull + hFullWave + gap;
            int yEnv = yZoom + hZoomWave + gap;
            int yShort = yEnv + hDbEnv + gap;
            int yLong = yShort + hShortSpec + gap;

            // ヘッダーサマリー
            var ptp = report.PhaseTransientProfile;
            string header =
                $"PEAK:{report.PeakDb:F1}DB RMS:{report.RmsDb:F1}DB ACREST:{ptp.ActiveCrestFactorDb:F1}DB " +
                $"KURT:{ptp.TimeDomainKurtosis:F1} PH-T:{ptp.TemporalPhaseCoherence:F2} PH-S:{ptp.SpectralPhaseCoherence:F2} " +
                $"ONSETS:{report.DiscreteOnsets.Count} DUR:{report.DurationSec:F2}S";
            PngWriter.DrawText5x7(rgb, w, h, padL, 8, header, 232, 238, 248, 1);

            // --- Panel 1: Full Waveform + Discrete Onsets + Zoom Bracket ---
            PngWriter.FillRect(rgb, w, h, padL, yFull, plotW, hFullWave, 14, 17, 23);
            int fullMidY = yFull + hFullWave / 2;
            PngWriter.DrawHLine(rgb, w, h, padL, padL + plotW - 1, fullMidY, 45, 52, 66);

            // Zoom window (±20 ms around peakFrame)
            int zoomHalfSamples = (int)Math.Round(sr * 0.020f);
            int zoomStart = Math.Max(0, peakFrame - zoomHalfSamples);
            int zoomEnd = Math.Min(mono.Length - 1, peakFrame + zoomHalfSamples);
            if (mono.Length > 1)
            {
                int zx0 = padL + (int)((long)zoomStart * (plotW - 1) / (mono.Length - 1));
                int zx1 = padL + (int)((long)zoomEnd * (plotW - 1) / (mono.Length - 1));
                PngWriter.FillRect(rgb, w, h, zx0, yFull, Math.Max(2, zx1 - zx0 + 1), hFullWave, 26, 44, 38);
            }

            float fullNorm = Math.Max(1e-5f, report.PeakLinear);
            for (int x = 0; x < plotW; x++)
            {
                int s0 = (int)((long)x * mono.Length / plotW);
                int s1 = Math.Min(mono.Length, Math.Max(s0 + 1, (int)((long)(x + 1) * mono.Length / plotW)));
                float minV = 0f, maxV = 0f;
                for (int i = s0; i < s1; i++)
                {
                    if (mono[i] < minV) minV = mono[i];
                    if (mono[i] > maxV) maxV = mono[i];
                }
                int yTop = fullMidY - (int)Math.Round((maxV / fullNorm) * (hFullWave * 0.45f));
                int yBot = fullMidY - (int)Math.Round((minV / fullNorm) * (hFullWave * 0.45f));
                PngWriter.DrawVLine(rgb, w, h, padL + x, yTop, yBot, 76, 174, 255);

                int eIdx = MathEx.Clamp((int)((long)x * envRms.Length / plotW), 0, envRms.Length - 1);
                int rmsPx = (int)Math.Round((envRms[eIdx] / fullNorm) * (hFullWave * 0.45f));
                PngWriter.DrawVLine(rgb, w, h, padL + x, fullMidY - rmsPx, fullMidY + rmsPx, 170, 230, 255);
            }

            // 離散オンセットマーカー
            if (report.DurationSec > 1e-4f)
            {
                for (int i = 0; i < report.DiscreteOnsets.Count; i++)
                {
                    int ox = padL + MathEx.Clamp((int)Math.Round(report.DiscreteOnsets[i].TimeSec / report.DurationSec * (plotW - 1)), 0, plotW - 1);
                    PngWriter.DrawVLine(rgb, w, h, ox, yFull, yFull + 10, 255, 165, 50);
                    PngWriter.DrawVLine(rgb, w, h, ox, yFull + hFullWave - 10, yFull + hFullWave - 1, 255, 165, 50);
                }
            }
            PngWriter.DrawText5x7(rgb, w, h, 6, yFull + 4, "WAVE", 180, 192, 212, 1);
            PngWriter.DrawText5x7(rgb, w, h, padL + 4, yFull + 3, "FULL WAVEFORM + ONSETS", 175, 195, 220, 1);

            // --- Panel 2: Attack Zoom Raw Waveform (±20ms around global peak) ---
            PngWriter.FillRect(rgb, w, h, padL, yZoom, plotW, hZoomWave, 14, 18, 22);
            int zoomMidY = yZoom + hZoomWave / 2;
            PngWriter.DrawHLine(rgb, w, h, padL, padL + plotW - 1, zoomMidY, 50, 58, 72);

            int zoomLen = Math.Max(2, zoomEnd - zoomStart + 1);
            // 5ms グリッド線
            int step5Ms = Math.Max(1, (int)Math.Round(sr * 0.005f));
            for (int off = -20; off <= 20; off += 5)
            {
                int samplePos = peakFrame + (int)Math.Round(sr * (off * 0.001f));
                if (samplePos < zoomStart || samplePos > zoomEnd) continue;
                int gx = padL + (int)Math.Round((double)(samplePos - zoomStart) / (zoomLen - 1) * (plotW - 1));
                byte gr = off == 0 ? (byte)110 : (byte)36;
                byte gg = off == 0 ? (byte)75 : (byte)42;
                byte gb = off == 0 ? (byte)55 : (byte)54;
                PngWriter.DrawVLine(rgb, w, h, gx, yZoom, yZoom + hZoomWave - 1, gr, gg, gb);
            }

            // 生波形ポリライン描画
            int prevPx = padL;
            int prevPy = zoomMidY - (int)Math.Round((mono[zoomStart] / fullNorm) * (hZoomWave * 0.45f));
            if (zoomLen <= plotW * 2)
            {
                for (int i = 1; i < zoomLen; i++)
                {
                    int px = padL + (int)Math.Round((double)i / (zoomLen - 1) * (plotW - 1));
                    int py = zoomMidY - (int)Math.Round((mono[zoomStart + i] / fullNorm) * (hZoomWave * 0.45f));
                    PngWriter.DrawLine(rgb, w, h, prevPx, prevPy, px, py, 95, 235, 175);
                    prevPx = px;
                    prevPy = py;
                }
            }
            else
            {
                for (int x = 0; x < plotW; x++)
                {
                    int s0 = zoomStart + (int)((long)x * zoomLen / plotW);
                    int s1 = Math.Min(zoomEnd + 1, Math.Max(s0 + 1, zoomStart + (int)((long)(x + 1) * zoomLen / plotW)));
                    float minV = mono[s0], maxV = mono[s0];
                    for (int i = s0 + 1; i < s1; i++)
                    {
                        if (mono[i] < minV) minV = mono[i];
                        if (mono[i] > maxV) maxV = mono[i];
                    }
                    int yTop = zoomMidY - (int)Math.Round((maxV / fullNorm) * (hZoomWave * 0.45f));
                    int yBot = zoomMidY - (int)Math.Round((minV / fullNorm) * (hZoomWave * 0.45f));
                    PngWriter.DrawVLine(rgb, w, h, padL + x, yTop, yBot, 95, 235, 175);
                    if (x > 0)
                        PngWriter.DrawLine(rgb, w, h, padL + x - 1, prevPy, padL + x, (yTop + yBot) / 2, 95, 235, 175);
                    prevPy = (yTop + yBot) / 2;
                }
            }

            string asymSign = ptp.PrimaryAttackAsymmetry >= 0f ? "+" : "";
            string zoomLabel = $"ATTACK ZOOM +-20MS @ {ptp.PrimaryAttackPeakTimeSec * 1000f:F1}MS  RISE:{ptp.PrimaryAttackRiseTimeMs:F2}MS  ASYM:{asymSign}{ptp.PrimaryAttackAsymmetry:F2}";
            PngWriter.DrawText5x7(rgb, w, h, 6, yZoom + 4, "ZOOM", 140, 225, 185, 1);
            PngWriter.DrawText5x7(rgb, w, h, 6, yZoom + hZoomWave - 10, "+-20MS", 140, 165, 180, 1);
            PngWriter.DrawText5x7(rgb, w, h, padL + 4, yZoom + 3, zoomLabel, 175, 240, 205, 1);

            // --- Panel 3: Log-Amplitude dB Envelope (2ms hop, -75..0 dB) ---
            PngWriter.FillRect(rgb, w, h, padL, yEnv, plotW, hDbEnv, 14, 17, 24);
            float[] dbGridLines = { -20f, -40f, -60f };
            for (int g = 0; g < dbGridLines.Length; g++)
            {
                float norm = (dbGridLines[g] + 75f) / 75f;
                int gy = yEnv + hDbEnv - 1 - (int)Math.Round(MathEx.Clamp01(norm) * (hDbEnv - 1));
                PngWriter.DrawHLine(rgb, w, h, padL, padL + plotW - 1, gy, 36, 42, 54);
                PngWriter.DrawText5x7(rgb, w, h, 6, Math.Max(yEnv, gy - 3), $"{(int)dbGridLines[g]}DB", 150, 162, 182, 1);
            }

            int hop2Ms = Math.Max(8, (int)Math.Round(sr * 0.002f));
            int env2Len = Math.Max(2, mono.Length / hop2Ms);
            int prevEx = padL;
            int prevEy = yEnv + hDbEnv - 1;
            for (int i = 0; i < env2Len; i++)
            {
                int s0 = i * hop2Ms;
                int s1 = Math.Min(mono.Length, s0 + hop2Ms);
                double eSq = 0.0;
                for (int k = s0; k < s1; k++)
                    eSq += (double)mono[k] * mono[k];
                float db = MathEx.LinearToDb((float)Math.Sqrt(eSq / Math.Max(1, s1 - s0)));
                float norm = MathEx.Clamp01((db + 75f) / 75f);
                int ex = padL + (int)Math.Round((double)i / (env2Len - 1) * (plotW - 1));
                int ey = yEnv + hDbEnv - 1 - (int)Math.Round(norm * (hDbEnv - 2));
                if (i > 0)
                    PngWriter.DrawLine(rgb, w, h, prevEx, prevEy, ex, ey, 255, 200, 82);
                prevEx = ex;
                prevEy = ey;
            }
            var bd = report.BandDecay;
            string envLabel = $"DB DECAY (-75..0DB)  T20 <300:{FormatMs(bd.SubLowLt300HzT20Ms)}  300-2K:{FormatMs(bd.Mid300To2kHzT20Ms)}  2-6K:{FormatMs(bd.HighMid2kTo6kHzT20Ms)}  >6K:{FormatMs(bd.HighGt6kHzT20Ms)}";
            PngWriter.DrawText5x7(rgb, w, h, padL + 4, yEnv + 3, envLabel, 245, 215, 130, 1);

            // --- Panel 4: Short-Window STFT (256pt) Spectrogram ---
            DrawSpectrogramPanel(rgb, w, h, padL, yShort, plotW, hShortSpec, shortSpecGrid, shortMaxDb,
                $"SHORT-WIN STFT 256 (TRANSIENT, REL -75..0DB @ {shortMaxDb:F1}DB)");

            // --- Panel 5: Long-Window STFT (2048pt) Spectrogram ---
            DrawSpectrogramPanel(rgb, w, h, padL, yLong, plotW, hLongSpec, longSpecGrid, longMaxDb,
                $"LONG-WIN STFT 2048 (MODES, REL -75..0DB @ {longMaxDb:F1}DB)");

            // 下部時間軸目盛り
            int ticks = 6;
            for (int t = 0; t <= ticks; t++)
            {
                int tx = padL + (plotW - 1) * t / ticks;
                float sec = report.DurationSec * t / ticks;
                PngWriter.DrawVLine(rgb, w, h, tx, yLong + hLongSpec, yLong + hLongSpec + 4, 150, 160, 178);
                PngWriter.DrawText5x7(rgb, w, h, Math.Min(w - 40, tx), yLong + hLongSpec + 7, $"{sec:F2}S", 185, 195, 215, 1);
            }

            PngWriter.WritePngFile(outputPath, w, h, rgb);
        }

        private static string FormatMs(float ms) => ms < 0f ? "N/A" : $"{ms:F0}MS";

        private static void DrawSpectrogramPanel(
            byte[] rgb, int w, int h,
            int padL, int topY, int plotW, int panelH,
            float[,] specGrid, float maxDb, string title)
        {
            int stftFrames = specGrid.GetLength(0);
            int bands = specGrid.GetLength(1);
            float minDb = maxDb - 75.0f;

            for (int x = 0; x < plotW; x++)
            {
                int sf = MathEx.Clamp((int)((long)x * stftFrames / plotW), 0, stftFrames - 1);
                for (int py = 0; py < panelH; py++)
                {
                    float normY = 1.0f - (float)py / Math.Max(1, panelH - 1);
                    int b = MathEx.Clamp((int)(normY * (bands - 1)), 0, bands - 1);
                    float db = specGrid[sf, b];
                    float t = MathEx.Clamp01((db - minDb) / 75.0f);
                    InfernoPalette(t, out byte r, out byte g, out byte bl);
                    PngWriter.SetPixel(rgb, w, h, padL + x, topY + py, r, g, bl);
                }
            }

            // 対数周波数ガイドライン & ラベル (40Hz..18kHz)
            double fMin = 40.0;
            double fMax = 18000.0;
            double logSpan = Math.Log(fMax / fMin);
            double[] freqMarks = { 16000.0, 4000.0, 1000.0, 250.0, 40.0 };
            string[] freqLabels = { "16KHZ", "4KHZ", "1KHZ", "250HZ", "40HZ" };
            for (int i = 0; i < freqMarks.Length; i++)
            {
                float norm = (float)(Math.Log(freqMarks[i] / fMin) / logSpan);
                int fy = topY + panelH - 1 - (int)Math.Round(MathEx.Clamp01(norm) * (panelH - 1));
                if (i > 0 && i < freqMarks.Length - 1)
                {
                    for (int x = padL; x < padL + plotW; x += 6)
                        PngWriter.BlendPixel(rgb, w, h, x, fy, 200, 210, 230, 0.25f);
                }
                int ly = MathEx.Clamp(fy - 3, topY, topY + panelH - 8);
                PngWriter.DrawText5x7(rgb, w, h, 6, ly, freqLabels[i], 180, 192, 212, 1);
            }

            // タイトル帯
            PngWriter.FillRect(rgb, w, h, padL + 2, topY + 2, Math.Min(plotW - 4, title.Length * 6 + 6), 11, 14, 16, 22);
            PngWriter.DrawText5x7(rgb, w, h, padL + 5, topY + 4, title, 235, 240, 250, 1);
        }

        private static void InfernoPalette(float t, out byte r, out byte g, out byte b)
        {
            t = MathEx.Clamp01(t);
            if (t < 0.25f)
            {
                float u = t / 0.25f;
                r = (byte)(10 + 75 * u);
                g = (byte)(8 + 14 * u);
                b = (byte)(20 + 95 * u);
            }
            else if (t < 0.55f)
            {
                float u = (t - 0.25f) / 0.30f;
                r = (byte)(85 + 125 * u);
                g = (byte)(22 + 45 * u);
                b = (byte)(115 - 35 * u);
            }
            else if (t < 0.82f)
            {
                float u = (t - 0.55f) / 0.27f;
                r = (byte)(210 + 42 * u);
                g = (byte)(67 + 120 * u);
                b = (byte)(80 - 60 * u);
            }
            else
            {
                float u = (t - 0.82f) / 0.18f;
                r = (byte)(252 + 3 * u);
                g = (byte)(187 + 68 * u);
                b = (byte)(20 + 185 * u);
            }
        }

        private static float[] BuildHannWindow(int n)
        {
            float[] w = new float[n];
            for (int i = 0; i < n; i++)
                w[i] = 0.5f * (1.0f - (float)Math.Cos(2.0 * Math.PI * i / (n - 1)));
            return w;
        }

        private static void FftInPlace(double[] re, double[] im, int n)
        {
            int j = 0;
            for (int i = 0; i < n; i++)
            {
                if (i < j)
                {
                    double tr = re[i]; re[i] = re[j]; re[j] = tr;
                    double ti = im[i]; im[i] = im[j]; im[j] = ti;
                }
                int m = n >> 1;
                while (m >= 1 && j >= m)
                {
                    j -= m;
                    m >>= 1;
                }
                j += m;
            }

            for (int len = 2; len <= n; len <<= 1)
            {
                double ang = -2.0 * Math.PI / len;
                double wLenRe = Math.Cos(ang);
                double wLenIm = Math.Sin(ang);
                int half = len >> 1;

                for (int i = 0; i < n; i += len)
                {
                    double wRe = 1.0, wIm = 0.0;
                    for (int k = 0; k < half; k++)
                    {
                        int uIdx = i + k;
                        int vIdx = uIdx + half;
                        double vRe = re[vIdx] * wRe - im[vIdx] * wIm;
                        double vIm = re[vIdx] * wIm + im[vIdx] * wRe;

                        re[vIdx] = re[uIdx] - vRe;
                        im[vIdx] = im[uIdx] - vIm;
                        re[uIdx] += vRe;
                        im[uIdx] += vIm;

                        double nextWRe = wRe * wLenRe - wIm * wLenIm;
                        wIm = wRe * wLenIm + wIm * wLenRe;
                        wRe = nextWRe;
                    }
                }
            }
        }
    }
}
