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
        public int ImageHeight = 640;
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
        public List<SpectralPeakReport> SpectralPeaks = new List<SpectralPeakReport>();
        public List<AudioSegmentStats> Segments = new List<AudioSegmentStats>();
        public List<AudioFinding> Findings = new List<AudioFinding>();
        public string SpectrogramPath;
    }

    /// <summary>
    /// 100% 客観的な物理音響計測およびメル風スペクトログラム生成エンジン (Pure C# DSP)。
    /// 用途別の解釈や良し悪し判定を行わず、レベル・帯域・時間包絡・全帯域ピーク・技術異常のみを返す。
    /// </summary>
    public static class AudioAnalyzer
    {
        private const int FftSize = 2048;
        private const int HopSize = 512;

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

            // 3. STFT (2048点 Hann 窓 / hop 512点) によるスペクトル・7帯域・全帯域局所スペクトルピーク計測
            int stftFrames = frames >= FftSize ? 1 + (frames - FftSize) / HopSize : 1;
            int halfBins = FftSize / 2;
            float[] hann = BuildHannWindow(FftSize);
            double[] re = new double[FftSize];
            double[] im = new double[FftSize];
            double[] binPowerAccum = new double[halfBins];
            bool buildSpecGrid = options.ComputeSpectrogramGrid || !string.IsNullOrWhiteSpace(options.SpectrogramPath);
            float[,] specDbGrid = buildSpecGrid ? new float[stftFrames, 96] : null; // PNG 描画用 96 対数帯域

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

                // PNG 用 96 バンド対数周波数グリッド (40Hz .. 18kHz)
                if (buildSpecGrid)
                    FillLogSpecRow(re, im, halfBins, binHz, sr, specDbGrid, sf);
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

            // 5. 要望時 PNG スペクトログラム描画
            if (!string.IsNullOrWhiteSpace(options.SpectrogramPath))
            {
                RenderSpectrogramPng(options.SpectrogramPath, mono, sr, envRms, specDbGrid, stftFrames, report, options.ImageWidth, options.ImageHeight);
                report.SpectrogramPath = System.IO.Path.GetFullPath(options.SpectrogramPath);
            }

            return report;
        }

        private static float Sanitize(float v) => (float.IsNaN(v) || float.IsInfinity(v)) ? 0f : v;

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
            // Findings には明確な技術異常（EMPTY_AUDIO / CLIPPING_DETECTED / DC_OFFSET）のみを記録し、
            // 音響特性の解釈や用途依存の誘導（調性ピーク・定常フロア・箱鳴り等）は客観指標フィールド側へ分離する。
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

        private static void FillLogSpecRow(
            double[] re, double[] im, int halfBins, double binHz, int sr, float[,] grid, int rowIdx)
        {
            int bands = grid.GetLength(1);
            double fMin = 40.0;
            double fMax = Math.Min(18000.0, sr * 0.45);
            double logRatio = Math.Log(fMax / fMin);
            double fullScalePower = (FftSize * 0.25) * (FftSize * 0.25);

            for (int b = 0; b < bands; b++)
            {
                double f0 = fMin * Math.Exp(logRatio * ((double)b / bands));
                double f1 = fMin * Math.Exp(logRatio * ((double)(b + 1) / bands));
                int k0 = MathEx.Clamp((int)Math.Floor(f0 / binHz), 1, halfBins - 1);
                int k1 = MathEx.Clamp((int)Math.Ceiling(f1 / binHz), k0, halfBins - 1);

                double maxP = 1e-14;
                for (int k = k0; k <= k1; k++)
                {
                    double p = re[k] * re[k] + im[k] * im[k];
                    if (p > maxP) maxP = p;
                }
                float db = 10.0f * (float)Math.Log10(Math.Max(1e-14, maxP / fullScalePower));
                grid[rowIdx, b] = db;
            }
        }

        private static void RenderSpectrogramPng(
            string outputPath,
            float[] mono,
            int sr,
            float[] envRms,
            float[,] specDbGrid,
            int stftFrames,
            AudioAnalysisReport report,
            int width,
            int height)
        {
            int w = MathEx.Clamp(width, 480, 2400);
            int h = MathEx.Clamp(height, 320, 1400);
            byte[] rgb = new byte[w * h * 3];

            // 背景ダークスレート
            PngWriter.FillRect(rgb, w, h, 0, 0, w, h, 22, 26, 34);

            int padL = 62, padR = 20, padTop = 30, padBot = 28;
            int plotW = Math.Max(100, w - padL - padR);
            int waveH = (h - padTop - padBot) * 30 / 100;
            int gap = 12;
            int specTop = padTop + waveH + gap;
            int specH = Math.Max(80, h - specTop - padBot);

            // 波形エリア枠
            PngWriter.FillRect(rgb, w, h, padL, padTop, plotW, waveH, 16, 19, 25);
            int midY = padTop + waveH / 2;
            PngWriter.DrawHLine(rgb, w, h, padL, padL + plotW - 1, midY, 45, 52, 66);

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
                int yTop = midY - (int)Math.Round(maxV * (waveH * 0.46f));
                int yBot = midY - (int)Math.Round(minV * (waveH * 0.46f));
                PngWriter.DrawVLine(rgb, w, h, padL + x, yTop, yBot, 78, 178, 255);

                int eIdx = MathEx.Clamp((int)((long)x * envRms.Length / plotW), 0, envRms.Length - 1);
                int rmsPx = (int)Math.Round(envRms[eIdx] * (waveH * 0.46f));
                PngWriter.DrawVLine(rgb, w, h, padL + x, midY - rmsPx, midY + rmsPx, 170, 230, 255);
            }

            // スペクトログラム描画 (対数 40Hz..18kHz)
            int bands = specDbGrid.GetLength(1);
            for (int x = 0; x < plotW; x++)
            {
                int sf = MathEx.Clamp((int)((long)x * stftFrames / plotW), 0, stftFrames - 1);
                for (int py = 0; py < specH; py++)
                {
                    float normY = 1.0f - (float)py / Math.Max(1, specH - 1);
                    int b = MathEx.Clamp((int)(normY * (bands - 1)), 0, bands - 1);
                    float db = specDbGrid[sf, b];
                    float t = MathEx.Clamp01((db + 92.0f) / 86.0f);
                    InfernoPalette(t, out byte r, out byte g, out byte bl);
                    PngWriter.SetPixel(rgb, w, h, padL + x, specTop + py, r, g, bl);
                }
            }

            // 軸ラベルとヘッダー文字列
            string header = $"PEAK:{report.PeakDb:F1}DB  RMS:{report.RmsDb:F1}DB  CENTROID:{report.CentroidHz:F0}HZ  DUR:{report.DurationSec:F2}S";
            PngWriter.DrawText5x7(rgb, w, h, padL, 10, header, 230, 236, 245, 1);

            PngWriter.DrawText5x7(rgb, w, h, 8, specTop + 4, "16KHZ", 180, 190, 210, 1);
            PngWriter.DrawText5x7(rgb, w, h, 8, specTop + specH / 2 - 4, "1KHZ", 180, 190, 210, 1);
            PngWriter.DrawText5x7(rgb, w, h, 8, specTop + specH - 10, "40HZ", 180, 190, 210, 1);

            int ticks = 5;
            for (int t = 0; t <= ticks; t++)
            {
                int tx = padL + (plotW - 1) * t / ticks;
                float sec = report.DurationSec * t / ticks;
                PngWriter.DrawVLine(rgb, w, h, tx, specTop + specH, specTop + specH + 4, 140, 150, 168);
                PngWriter.DrawText5x7(rgb, w, h, Math.Min(w - 36, tx), specTop + specH + 8, $"{sec:F1}S", 180, 190, 210, 1);
            }

            PngWriter.WritePngFile(outputPath, w, h, rgb);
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
