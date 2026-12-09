using System;
using System.Runtime.CompilerServices;

namespace PhysSE.Core
{
    /// <summary>
    /// リアルタイム・グラニュラーストリーマー用の不変単音粒バッファ。
    /// オーディオコールバックからは読み取り専用で参照される。
    /// </summary>
    public sealed class GranularGrainBuffer
    {
        public float[] Samples { get; }
        public int Channels { get; }
        public int SampleRate { get; }
        public int FrameCount { get; }
        public float DurationSec { get; }
        public float ActiveRms { get; }
        public float PeakLinear { get; }

        public GranularGrainBuffer(float[] samples, int channels, int sampleRate)
        {
            Samples = samples ?? Array.Empty<float>();
            Channels = MathEx.Clamp(channels, 1, 2);
            SampleRate = Math.Max(8000, sampleRate);
            FrameCount = Samples.Length / Channels;
            DurationSec = FrameCount > 0 ? (float)FrameCount / SampleRate : 0f;

            float peak = 0f;
            for (int i = 0; i < Samples.Length; i++)
            {
                float v = MathEx.Sanitize(Samples[i]);
                float a = Math.Abs(v);
                if (a > peak) peak = a;
            }
            PeakLinear = peak;

            // アクティブ区間（ピークの 5% 以上）の RMS を計測し、無音余白による過小評価を防ぐ
            double sqSum = 0.0;
            int activeCount = 0;
            float thresh = peak * 0.05f;
            for (int i = 0; i < Samples.Length; i++)
            {
                float v = MathEx.Sanitize(Samples[i]);
                if (Math.Abs(v) >= thresh)
                {
                    sqSum += (double)v * v;
                    activeCount++;
                }
            }
            ActiveRms = activeCount > 0 ? (float)Math.Sqrt(sqSum / activeCount) : 0f;
        }
    }

    /// <summary>
    /// 雨音・砂利・破片などの連続音を「全尺一括生成」ではなくリアルタイムに合成出力する純粋 C# ストリーマー。
    /// ・プログレッシブ補充：初期 2 粒が揃った瞬間に再生可能となり、残りの粒は別スレッドからロックフリー参照差替で追加可能。
    /// ・オフライン同等 3D 物理空間モード：面積比例 3D 距離減衰＋ボイス毎の空気吸収 LPF＋耳介 LPF＋ITD＋距離連動 D/R 拡散リバーブ＋シームレス DenseBed 連続粒子床。
    /// ・GC ゼロ：RenderBlock 内は固定ボイスプール＋事前確保ワークバッファのみで完結し、ヒープ確保・ロック待ちを一切行わない。
    /// </summary>
    public sealed class RealtimeGranularStreamer
    {
        private sealed class GrainPoolSnapshot
        {
            public readonly GranularGrainBuffer[] Grains;
            public readonly float AverageRms;
            public readonly float AverageDurationSec;

            public GrainPoolSnapshot(GranularGrainBuffer[] grains)
            {
                Grains = grains ?? Array.Empty<GranularGrainBuffer>();
                if (Grains.Length == 0)
                {
                    AverageRms = 0f;
                    AverageDurationSec = 0.1f;
                    return;
                }

                double rmsSum = 0.0;
                double durSum = 0.0;
                int rmsCount = 0;
                for (int i = 0; i < Grains.Length; i++)
                {
                    if (Grains[i].ActiveRms > 1e-6f)
                    {
                        rmsSum += Grains[i].ActiveRms;
                        rmsCount++;
                    }
                    durSum += Math.Max(0.01f, Grains[i].DurationSec);
                }

                AverageRms = rmsCount > 0 ? (float)(rmsSum / rmsCount) : 0.05f;
                AverageDurationSec = MathEx.Clamp((float)(durSum / Grains.Length), 0.015f, 4.0f);
            }
        }

        private sealed class DenseBedLoopBuffer
        {
            public readonly float[] Samples;
            public readonly int Channels;
            public readonly int FrameCount;
            public readonly int CrossfadeFrames;

            public DenseBedLoopBuffer(float[] samples, int channels, int sampleRate)
            {
                Samples = samples ?? Array.Empty<float>();
                Channels = MathEx.Clamp(channels, 1, 2);
                FrameCount = Samples.Length / Channels;
                CrossfadeFrames = Math.Min(FrameCount / 4, Math.Max(64, (int)(0.20f * Math.Max(8000, sampleRate))));
            }
        }

        private struct ActiveVoice
        {
            public bool Active;
            public GranularGrainBuffer Grain;
            public double ReadPosL;
            public double ReadPosR;
            public double StepPerSample;
            public float GainL;
            public float GainR;
            public float GainMono;
            public float AirLpAlpha;
            public float LpStateL;
            public float LpStateR;
            public float ReverbSend;
        }

        private readonly object _writerLock = new object();
        private volatile GrainPoolSnapshot _poolSnapshot = new GrainPoolSnapshot(Array.Empty<GranularGrainBuffer>());
        private volatile DenseBedLoopBuffer _denseBedLoop;
        private readonly ActiveVoice[] _voices;
        private readonly int _minReadyGrains;
        private readonly int _maxPoolGrains;
        private FastDeterministicRng _rng;
        private double _samplesUntilNextGrain;
        private int _denseBedReadFrame;
        private float[] _workBuf;
        private float[] _reverbSendBuf;
        private RoomFdnReverbState _reverbState;
        private int _lastReverbSampleRate;

        // オーディオコールバックからロックフリー参照するリアルタイムパラメータ
        private volatile float _ratePerSec = 30.0f;
        private volatile float _masterGain = 1.0f;
        private volatile float _pitchMin = 0.82f;
        private volatile float _pitchMax = 1.22f;
        private volatile float _gainMin = 0.50f;
        private volatile float _gainMax = 1.19f;
        private volatile float _stereoWidth = 1.0f;
        private volatile float _targetRms = 0.14f;
        private volatile bool _enableReverb;

        // オフライン同等 3D 物理空間モード用パラメータ
        private volatile bool _usePhysicalSpatialModel;
        private volatile float _scatterDistanceMaxM = 8.0f;
        private volatile float _denseBedMix = 0.0f;

        // スムージング用内部状態（オーディオスレッド専有）
        private float _smoothedRate;
        private float _smoothedGain;
        private float _smoothedBedMix;

        public int MinReadyGrains => _minReadyGrains;
        public int GrainCount => _poolSnapshot.Grains.Length;
        public bool IsReady => _poolSnapshot.Grains.Length >= _minReadyGrains;
        public bool HasDenseBed => _denseBedLoop != null && _denseBedLoop.FrameCount > 64;

        public float RatePerSec
        {
            get => _ratePerSec;
            set => _ratePerSec = MathEx.Clamp(MathEx.Sanitize(value, 30f), 0f, 500f);
        }

        public float MasterGain
        {
            get => _masterGain;
            set => _masterGain = MathEx.Clamp(MathEx.Sanitize(value, 1f), 0f, 8f);
        }

        public float PitchMin
        {
            get => _pitchMin;
            set => _pitchMin = MathEx.Clamp(MathEx.Sanitize(value, 0.82f), 0.25f, 4.0f);
        }

        public float PitchMax
        {
            get => _pitchMax;
            set => _pitchMax = MathEx.Clamp(MathEx.Sanitize(value, 1.22f), 0.25f, 4.0f);
        }

        public float StereoWidth
        {
            get => _stereoWidth;
            set => _stereoWidth = MathEx.Clamp01(MathEx.Sanitize(value, 1f));
        }

        public float TargetRms
        {
            get => _targetRms;
            set => _targetRms = MathEx.Clamp(MathEx.Sanitize(value, 0.14f), 0.01f, 0.45f);
        }

        public float DenseBedMix
        {
            get => _denseBedMix;
            set => _denseBedMix = MathEx.Clamp01(MathEx.Sanitize(value, 0f));
        }

        public float ScatterDistanceMaxM
        {
            get => _scatterDistanceMaxM;
            set => _scatterDistanceMaxM = MathEx.Clamp(MathEx.Sanitize(value, 8f), 1.5f, 25f);
        }

        public RealtimeGranularStreamer(
            int seed = 1024,
            int minReadyGrains = 2,
            int maxPoolGrains = 20,
            int maxVoices = 96,
            RoomParams room = null,
            int initialSampleRate = 48000,
            int initialWorkBlockFrames = 4096)
        {
            _rng = new FastDeterministicRng(seed);
            _minReadyGrains = MathEx.Clamp(minReadyGrains, 1, 8);
            _maxPoolGrains = MathEx.Clamp(maxPoolGrains, _minReadyGrains, 64);
            _voices = new ActiveVoice[MathEx.Clamp(maxVoices, 8, 256)];
            int initLen = Math.Max(256, initialWorkBlockFrames) * 2;
            _workBuf = new float[initLen];
            _reverbSendBuf = new float[initLen];
            _samplesUntilNextGrain = 0.0;
            _smoothedRate = _ratePerSec;
            _smoothedGain = _masterGain;
            _smoothedBedMix = 0f;

            if (room != null && room.EnableReverb)
            {
                _reverbState = new RoomFdnReverbState(room, initialSampleRate);
                _lastReverbSampleRate = initialSampleRate;
                _enableReverb = _reverbState.Enabled;
            }
        }

        /// <summary>
        /// オフライン版 RenderAmbientScatter と同等の 3D 距離減衰・空気吸収 LPF・ITD・DenseBed・SpatialReverb モードを有効化する。
        /// </summary>
        public void ConfigureAmbientScatter(
            float scatterRatePerSec,
            float denseBedMix,
            float scatterDistanceMaxM,
            float spatialReverbMix,
            float spatialReverbRt60Sec,
            float roomAbsorption,
            float stereoWidth,
            float masterGain,
            int sampleRate)
        {
            _usePhysicalSpatialModel = true;
            _ratePerSec = MathEx.Clamp(MathEx.Sanitize(scatterRatePerSec, 30f), 0f, 300f);
            _denseBedMix = MathEx.Clamp01(MathEx.Sanitize(denseBedMix, 0f));
            _scatterDistanceMaxM = MathEx.Clamp(MathEx.Sanitize(scatterDistanceMaxM, 8f), 1.5f, 25f);
            _stereoWidth = MathEx.Clamp01(MathEx.Sanitize(stereoWidth, 1f));
            _masterGain = MathEx.Clamp(MathEx.Sanitize(masterGain, 1f), 0f, 8f);
            _pitchMin = 0.82f;
            _pitchMax = 1.22f;
            _gainMin = 0.501f; // -6.0 dB
            _gainMax = 1.189f; // +1.5 dB
            _smoothedRate = _ratePerSec;
            _smoothedGain = _masterGain;
            _smoothedBedMix = _denseBedMix;

            if (spatialReverbMix > 0.01f)
            {
                var rev = new RoomFdnReverbState(null, sampleRate);
                rev.ConfigureSpatial(spatialReverbRt60Sec, roomAbsorption, spatialReverbMix, sampleRate);
                _reverbState = rev;
                _lastReverbSampleRate = sampleRate;
                _enableReverb = rev.Enabled;
            }
            else
            {
                _enableReverb = false;
            }
        }

        /// <summary>
        /// 再生中に散布モードのライブパラメータ（密度・DenseBed比率・距離・音量・ステレオ幅）を再計算ゼロで更新する。
        /// </summary>
        public void UpdateAmbientScatterLiveParams(
            float scatterRatePerSec,
            float denseBedMix,
            float scatterDistanceMaxM,
            float stereoWidth,
            float masterGain)
        {
            _ratePerSec = MathEx.Clamp(MathEx.Sanitize(scatterRatePerSec, 30f), 0f, 300f);
            _denseBedMix = MathEx.Clamp01(MathEx.Sanitize(denseBedMix, 0f));
            _scatterDistanceMaxM = MathEx.Clamp(MathEx.Sanitize(scatterDistanceMaxM, 8f), 1.5f, 25f);
            _stereoWidth = MathEx.Clamp01(MathEx.Sanitize(stereoWidth, 1f));
            _masterGain = MathEx.Clamp(MathEx.Sanitize(masterGain, 1f), 0f, 8f);
        }

        /// <summary>
        /// バックグラウンド生成した Campbell OLA 連続粒子床 (DenseBed) ループをロックフリーで差し替える。
        /// </summary>
        public void SetDenseBedLoop(float[] samples, int channels, int sampleRate)
        {
            if (samples == null || samples.Length < 128)
            {
                _denseBedLoop = null;
                return;
            }
            _denseBedLoop = new DenseBedLoopBuffer(samples, channels, sampleRate);
        }

        /// <summary>
        /// 単音バッファをバリエーションプールへスレッドセーフに追加する（プログレッシブ補充対応）。
        /// オーディオスレッドの RenderBlock とはロックフリーのスナップショット差替で同期する。
        /// </summary>
        public bool AddGrain(float[] samples, int channels, int sampleRate)
        {
            if (samples == null || samples.Length == 0) return false;
            var grain = new GranularGrainBuffer(samples, channels, sampleRate);
            if (grain.FrameCount <= 4) return false;
            return AddGrain(grain);
        }

        public bool AddGrain(GranularGrainBuffer grain)
        {
            if (grain == null || grain.FrameCount <= 4) return false;

            lock (_writerLock)
            {
                GranularGrainBuffer[] oldArr = _poolSnapshot.Grains;
                if (oldArr.Length >= _maxPoolGrains)
                    return false;

                var newArr = new GranularGrainBuffer[oldArr.Length + 1];
                if (oldArr.Length > 0)
                    Array.Copy(oldArr, newArr, oldArr.Length);
                newArr[oldArr.Length] = grain;
                _poolSnapshot = new GrainPoolSnapshot(newArr);
                return true;
            }
        }

        /// <summary>
        /// 再生中パラメータをまとめてリアルタイム更新する（スレッドセーフ・ロックフリー）。
        /// </summary>
        public void SetParameters(float ratePerSec, float masterGain, float pitchMin, float pitchMax, float stereoWidth = 1.0f)
        {
            RatePerSec = ratePerSec;
            MasterGain = masterGain;
            float pLo = MathEx.Clamp(MathEx.Sanitize(pitchMin, 0.82f), 0.25f, 4.0f);
            float pHi = MathEx.Clamp(MathEx.Sanitize(pitchMax, 1.22f), 0.25f, 4.0f);
            if (pLo > pHi) { float t = pLo; pLo = pHi; pHi = t; }
            _pitchMin = pLo;
            _pitchMax = pHi;
            StereoWidth = stereoWidth;
        }

        public void SetGrainGainRange(float minGain, float maxGain)
        {
            float lo = MathEx.Clamp(MathEx.Sanitize(minGain, 0.50f), 0.05f, 2.0f);
            float hi = MathEx.Clamp(MathEx.Sanitize(maxGain, 1.19f), 0.05f, 2.0f);
            if (lo > hi) { float t = lo; lo = hi; hi = t; }
            _gainMin = lo;
            _gainMax = hi;
        }

        public void ConfigureRoom(RoomParams room, int sampleRate)
        {
            if (room == null || !room.EnableReverb)
            {
                _enableReverb = false;
                return;
            }

            var newRev = new RoomFdnReverbState(room, sampleRate);
            _reverbState = newRev;
            _lastReverbSampleRate = sampleRate;
            _enableReverb = newRev.Enabled;
        }

        /// <summary>
        /// オーディオコールバック外（メインスレッドや初期化時）で最大ブロック長を事前予約し、
        /// RenderBlock 中のヒープ確保を完全に回避する。
        /// </summary>
        public void ReserveMaxBlockFrames(int maxFrames, int maxChannels = 2)
        {
            int safeFrames = Math.Max(64, maxFrames);
            int safeCh = MathEx.Clamp(maxChannels, 1, 2);
            int requiredLen = checked(safeFrames * safeCh);
            if (_workBuf.Length < requiredLen)
            {
                _workBuf = new float[requiredLen];
                _reverbSendBuf = new float[requiredLen];
            }
        }

        public void ResetPlaybackState()
        {
            for (int i = 0; i < _voices.Length; i++)
                _voices[i] = default;
            _samplesUntilNextGrain = 0.0;
            _denseBedReadFrame = 0;
            _reverbState?.Reset();
        }

        /// <summary>
        /// ポアソン過程＋3D空間空気吸収＋DenseBed＋FDN残響＋ソフトニーリミッタを経て
        /// interleavedOut へ加算出力する。事前予約バッファに収まる単位へ自動分割するため、
        /// オーディオコールバック中の GC アロケーション・ロック待ちともにゼロ。
        /// </summary>
        public void RenderBlock(Span<float> interleavedOut, int channels, int sampleRate)
        {
            if (interleavedOut.IsEmpty || channels <= 0 || sampleRate <= 0) return;
            int outCh = channels >= 2 ? 2 : 1;
            int totalFrames = interleavedOut.Length / channels;
            if (totalFrames <= 0) return;

            int maxChunkFrames = Math.Max(1, _workBuf.Length / outCh);
            if (totalFrames > maxChunkFrames)
            {
                int offsetFrames = 0;
                while (offsetFrames < totalFrames)
                {
                    int chunkFrames = Math.Min(maxChunkFrames, totalFrames - offsetFrames);
                    RenderBlockCore(interleavedOut.Slice(offsetFrames * channels, chunkFrames * channels), channels, outCh, chunkFrames, sampleRate);
                    offsetFrames += chunkFrames;
                }
                return;
            }

            RenderBlockCore(interleavedOut, channels, outCh, totalFrames, sampleRate);
        }

        private void RenderBlockCore(Span<float> interleavedOut, int channels, int outCh, int frames, int sampleRate)
        {
            GrainPoolSnapshot snap = _poolSnapshot;
            bool poolReady = snap.Grains.Length >= _minReadyGrains;

            int workLen = frames * outCh;
            Span<float> work = _workBuf.AsSpan(0, workLen);
            Span<float> revSend = _reverbSendBuf.AsSpan(0, workLen);
            work.Clear();
            revSend.Clear();

            float targetRate = _ratePerSec;
            float targetMaster = _masterGain;
            float pMin = _pitchMin;
            float pMax = _pitchMax;
            if (pMin > pMax) { float t = pMin; pMin = pMax; pMax = t; }
            float gMin = _gainMin;
            float gMax = _gainMax;
            float width = _stereoWidth;
            float targetRms = _targetRms;
            bool physical3D = _usePhysicalSpatialModel;
            float maxDistM = _scatterDistanceMaxM;
            float targetBedMix = _denseBedMix;

            _smoothedRate += 0.25f * (targetRate - _smoothedRate);
            _smoothedGain += 0.25f * (targetMaster - _smoothedGain);
            _smoothedBedMix += 0.20f * (targetBedMix - _smoothedBedMix);
            float rate = Math.Max(0f, _smoothedRate);

            float baseNormGain;
            if (physical3D)
            {
                // オフライン RenderAmbientScatter と同一の自然な物理ゲイン（過度な強制増幅なし）
                baseNormGain = _smoothedGain;
            }
            else
            {
                float safeRate = Math.Max(0.1f, rate);
                float avgRms = Math.Max(0.004f, snap.AverageRms);
                float avgOverlap = Math.Max(0.25f, safeRate * Math.Min(0.5f, snap.AverageDurationSec));
                float densityStabilizer = 1.0f / (float)Math.Sqrt(avgOverlap);
                float perceptualDensityCurve = MathEx.Clamp((float)Math.Pow(safeRate / 25.0, 0.26), 0.32f, 1.95f);
                baseNormGain = MathEx.Clamp((targetRms / avgRms) * densityStabilizer * perceptualDensityCurve * _smoothedGain, 0.01f, 18.0f);
            }

            if (rate >= 0.5f)
            {
                double maxWaitForRate = (3.5 * sampleRate) / rate;
                if (_samplesUntilNextGrain > maxWaitForRate)
                    _samplesUntilNextGrain = maxWaitForRate * _rng.NextFloat();
            }

            RoomFdnReverbState rev = _reverbState;
            bool useReverb = _enableReverb && rev != null && rev.Enabled && _lastReverbSampleRate == sampleRate;

            // 1. 近景ポアソン散布ボイス起動・合成
            if (poolReady && rate >= 0.5f)
            {
                for (int f = 0; f < frames; f++)
                {
                    if (_samplesUntilNextGrain <= 0.0)
                    {
                        SpawnVoice(snap.Grains, sampleRate, outCh, pMin, pMax, gMin, gMax, width, baseNormGain, physical3D, maxDistM);
                        double u = Math.Max(1e-7, 1.0 - _rng.NextFloat());
                        _samplesUntilNextGrain += (-Math.Log(u) / rate) * sampleRate;
                        int burstGuard = 0;
                        while (_samplesUntilNextGrain <= 0.0 && burstGuard < 4)
                        {
                            SpawnVoice(snap.Grains, sampleRate, outCh, pMin, pMax, gMin, gMax, width, baseNormGain, physical3D, maxDistM);
                            double u2 = Math.Max(1e-7, 1.0 - _rng.NextFloat());
                            _samplesUntilNextGrain += (-Math.Log(u2) / rate) * sampleRate;
                            burstGuard++;
                        }
                    }

                    RenderVoicesFrame(work, revSend, f, outCh, useReverb && physical3D);
                    _samplesUntilNextGrain -= 1.0;
                }
            }
            else
            {
                for (int f = 0; f < frames; f++)
                {
                    RenderVoicesFrame(work, revSend, f, outCh, useReverb && physical3D);
                }
            }

            // 2. 遠景シームレス DenseBed 連続粒子床の加算（Campbell OLA ループ＋端クロスフェード）
            DenseBedLoopBuffer bed = _denseBedLoop;
            if (bed != null && bed.FrameCount > 64 && _smoothedBedMix > 0.005f)
            {
                RenderDenseBedFrames(bed, work, revSend, frames, outCh, _smoothedBedMix * _smoothedGain, useReverb && physical3D);
            }

            // 3. ステートフル FDN 空間残響（ブロック連続適用・GC ゼロ）
            if (useReverb)
            {
                if (physical3D)
                    rev.ProcessSendToOutput(revSend, work, outCh);
                else
                    rev.ProcessBlockInPlace(work, outCh);
            }

            // 4. 最終段ソフトニーリミッタ ＋ NaN/Inf サニタイズ ＋ interleavedOut への加算出力
            if (channels == outCh)
            {
                for (int i = 0; i < workLen; i++)
                    interleavedOut[i] += SoftKneeLimit(work[i]);
            }
            else
            {
                for (int f = 0; f < frames; f++)
                {
                    int dst = f * channels;
                    int src = f * outCh;
                    interleavedOut[dst] += SoftKneeLimit(work[src]);
                    if (outCh >= 2)
                        interleavedOut[dst + 1] += SoftKneeLimit(work[src + 1]);
                }
            }
        }

        private void RenderDenseBedFrames(
            DenseBedLoopBuffer bed,
            Span<float> work,
            Span<float> revSend,
            int frames,
            int outCh,
            float bedGain,
            bool sendToReverb)
        {
            int loopLen = bed.FrameCount - bed.CrossfadeFrames;
            if (loopLen <= 32) return;
            int xf = bed.CrossfadeFrames;
            int readF = _denseBedReadFrame % loopLen;
            float[] src = bed.Samples;
            int srcCh = bed.Channels;
            const float bedRevSend = 1.15f; // 遠景床は距離が遠いため D/R 比を高めにセンド

            for (int f = 0; f < frames; f++)
            {
                float sL, sR;
                if (srcCh == 2)
                {
                    int i0 = readF * 2;
                    sL = src[i0];
                    sR = src[i0 + 1];
                    if (readF < xf)
                    {
                        float t = (float)readF / xf;
                        float wHead = (float)Math.Sin(t * (Math.PI * 0.5));
                        float wTail = (float)Math.Cos(t * (Math.PI * 0.5));
                        int tailIdx = (loopLen + readF) * 2;
                        sL = sL * wHead + src[tailIdx] * wTail;
                        sR = sR * wHead + src[tailIdx + 1] * wTail;
                    }
                }
                else
                {
                    float s = src[readF];
                    if (readF < xf)
                    {
                        float t = (float)readF / xf;
                        float wHead = (float)Math.Sin(t * (Math.PI * 0.5));
                        float wTail = (float)Math.Cos(t * (Math.PI * 0.5));
                        s = s * wHead + src[loopLen + readF] * wTail;
                    }
                    sL = s;
                    sR = s;
                }

                if (outCh == 2)
                {
                    float vL = sL * bedGain;
                    float vR = sR * bedGain;
                    int dst = f * 2;
                    work[dst] += vL;
                    work[dst + 1] += vR;
                    if (sendToReverb)
                    {
                        revSend[dst] += vL * bedRevSend;
                        revSend[dst + 1] += vR * bedRevSend;
                    }
                }
                else
                {
                    float vM = 0.5f * (sL + sR) * bedGain;
                    work[f] += vM;
                    if (sendToReverb) revSend[f] += vM * bedRevSend;
                }

                if (++readF >= loopLen) readF = 0;
            }
            _denseBedReadFrame = readF;
        }

        private void SpawnVoice(
            GranularGrainBuffer[] grains,
            int outputSampleRate,
            int outCh,
            float pitchMin,
            float pitchMax,
            float gainMin,
            float gainMax,
            float stereoWidth,
            float baseNormGain,
            bool physical3D,
            float maxDistM)
        {
            int slot = FindFreeOrOldestVoiceSlot();
            GranularGrainBuffer grain = grains[_rng.RangeInt(0, grains.Length)];

            float pitch = _rng.Range(pitchMin, pitchMax);
            float grainGain = _rng.Range(gainMin, gainMax) * baseNormGain;
            float pan;
            float airLpAlpha = 1.0f;
            float revSend = 0.45f;
            double itdFrames = 0.0;

            if (physical3D)
            {
                // オフライン RenderAmbientScatter と同一の 2D 面積比例距離・方位角・仰角・空気吸収 LPF・ITD
                float dMin = 0.7f;
                float dMax = Math.Max(1.8f, maxDistM * 0.65f);
                float uDist = _rng.NextFloat();
                float dist = (float)Math.Sqrt(dMin * dMin + (dMax * dMax - dMin * dMin) * uDist);

                float distAttenLin = 1.0f / (1.0f + Math.Max(0f, dist - 0.5f) * 0.55f);
                grainGain *= distAttenLin;

                double azRad = _rng.Range(-180f, 180f) * (Math.PI / 180.0);
                double elRad = _rng.Range(-10f, 45f) * (Math.PI / 180.0);
                double cosEl = Math.Cos(elRad);
                float sinAz = (float)(Math.Sin(azRad) * cosEl);
                float frontBack = (float)(Math.Cos(azRad) * cosEl);
                float elevRatio = (float)Math.Abs(Math.Sin(elRad));

                pan = MathEx.Clamp(sinAz, -1f, 1f) * stereoWidth;

                float pinnaLpfScale = 1.0f;
                if (frontBack < 0f)
                    pinnaLpfScale *= MathEx.Lerp(1.0f, 0.78f, -frontBack);
                if (elevRatio > 0.45f)
                    pinnaLpfScale *= MathEx.Lerp(1.0f, 0.88f, (elevRatio - 0.45f) / 0.55f);

                float airLpfHz = Math.Max(1400f, 16500f / (1.0f + Math.Max(0f, dist - 0.5f) * 0.16f)) * pinnaLpfScale;
                if (airLpfHz < outputSampleRate * 0.44f)
                    airLpAlpha = (float)(1.0 - Math.Exp(-2.0 * Math.PI * airLpfHz / outputSampleRate));

                // ITD: pan > 0 (右寄り) で左耳をわずかに遅らせる（最大 0.65ms）
                itdFrames = pan * 0.00065 * outputSampleRate;

                // 距離連動 D/R 比センド
                float criticalDistM = MathEx.Clamp(maxDistM * 0.25f, 1.2f, 5.0f);
                float diffuseAtten = 1.0f / (float)Math.Sqrt(1.0 + Math.Max(0.0, dist - 0.5) * 0.14);
                float drWeight = dist / (dist + criticalDistM);
                revSend = MathEx.Clamp((diffuseAtten / Math.Max(0.08f, distAttenLin)) * (0.25f + 1.15f * drWeight), 0.10f, 2.5f);
            }
            else
            {
                pan = _rng.Range(-1f, 1f) * stereoWidth;
            }

            double angle = (pan + 1.0) * (Math.PI * 0.25);
            float gL = grainGain * (float)Math.Cos(angle);
            float gR = grainGain * (float)Math.Sin(angle);
            if (grain.Channels == 2 && outCh == 2)
            {
                gL *= 1.4142135f;
                gR *= 1.4142135f;
            }

            double step = pitch * ((double)grain.SampleRate / outputSampleRate);
            double startPosL = itdFrames > 0.0 ? -itdFrames * step : 0.0;
            double startPosR = itdFrames < 0.0 ? itdFrames * step : 0.0;

            _voices[slot] = new ActiveVoice
            {
                Active = true,
                Grain = grain,
                ReadPosL = startPosL,
                ReadPosR = startPosR,
                StepPerSample = step,
                GainL = gL,
                GainR = gR,
                GainMono = grainGain,
                AirLpAlpha = airLpAlpha,
                LpStateL = 0f,
                LpStateR = 0f,
                ReverbSend = revSend
            };
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int FindFreeOrOldestVoiceSlot()
        {
            int oldestIdx = 0;
            double maxProgress = -1.0;
            for (int i = 0; i < _voices.Length; i++)
            {
                if (!_voices[i].Active) return i;
                double progress = Math.Max(_voices[i].ReadPosL, _voices[i].ReadPosR) / Math.Max(1, _voices[i].Grain.FrameCount);
                if (progress > maxProgress)
                {
                    maxProgress = progress;
                    oldestIdx = i;
                }
            }
            return oldestIdx;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void RenderVoicesFrame(Span<float> work, Span<float> revSend, int frameIndex, int outCh, bool writeReverbSend)
        {
            float sumL = 0f;
            float sumR = 0f;
            float sumM = 0f;
            float sendL = 0f;
            float sendR = 0f;
            float sendM = 0f;

            for (int v = 0; v < _voices.Length; v++)
            {
                if (!_voices[v].Active) continue;

                GranularGrainBuffer grain = _voices[v].Grain;
                double posL = _voices[v].ReadPosL;
                double posR = _voices[v].ReadPosR;
                int maxIdx = grain.FrameCount - 1;

                if (posL >= maxIdx && posR >= maxIdx)
                {
                    _voices[v].Active = false;
                    _voices[v].Grain = null;
                    continue;
                }

                float[] samples = grain.Samples;
                int srcCh = grain.Channels;
                float lpA = _voices[v].AirLpAlpha;

                if (outCh == 2)
                {
                    float sL = 0f;
                    if (posL >= 0.0 && posL < maxIdx)
                    {
                        int iL = (int)posL;
                        float fracL = (float)(posL - iL);
                        sL = srcCh == 1
                            ? samples[iL] + (samples[iL + 1] - samples[iL]) * fracL
                            : samples[iL * 2] + (samples[iL * 2 + 2] - samples[iL * 2]) * fracL;
                    }

                    float sR = 0f;
                    if (posR >= 0.0 && posR < maxIdx)
                    {
                        int iR = (int)posR;
                        float fracR = (float)(posR - iR);
                        sR = srcCh == 1
                            ? samples[iR] + (samples[iR + 1] - samples[iR]) * fracR
                            : samples[iR * 2 + 1] + (samples[iR * 2 + 3] - samples[iR * 2 + 1]) * fracR;
                    }

                    if (lpA < 0.999f)
                    {
                        _voices[v].LpStateL += lpA * (sL - _voices[v].LpStateL);
                        _voices[v].LpStateR += lpA * (sR - _voices[v].LpStateR);
                        sL = _voices[v].LpStateL;
                        sR = _voices[v].LpStateR;
                    }

                    float outL = sL * _voices[v].GainL;
                    float outR = sR * _voices[v].GainR;
                    sumL += outL;
                    sumR += outR;
                    if (writeReverbSend)
                    {
                        float rs = _voices[v].ReverbSend;
                        sendL += outL * rs;
                        sendR += outR * rs;
                    }
                }
                else
                {
                    float s = 0f;
                    if (posL >= 0.0 && posL < maxIdx)
                    {
                        int i0 = (int)posL;
                        float frac = (float)(posL - i0);
                        if (srcCh == 1)
                        {
                            s = samples[i0] + (samples[i0 + 1] - samples[i0]) * frac;
                        }
                        else
                        {
                            int idx0 = i0 * 2;
                            float sl = samples[idx0] + (samples[idx0 + 2] - samples[idx0]) * frac;
                            float sr = samples[idx0 + 1] + (samples[idx0 + 3] - samples[idx0 + 1]) * frac;
                            s = 0.5f * (sl + sr);
                        }
                    }

                    if (lpA < 0.999f)
                    {
                        _voices[v].LpStateL += lpA * (s - _voices[v].LpStateL);
                        s = _voices[v].LpStateL;
                    }

                    float outM = s * _voices[v].GainMono;
                    sumM += outM;
                    if (writeReverbSend) sendM += outM * _voices[v].ReverbSend;
                }

                double step = _voices[v].StepPerSample;
                _voices[v].ReadPosL = posL + step;
                _voices[v].ReadPosR = posR + step;
            }

            if (outCh == 2)
            {
                int dst = frameIndex * 2;
                work[dst] += sumL;
                work[dst + 1] += sumR;
                if (writeReverbSend)
                {
                    revSend[dst] += sendL;
                    revSend[dst + 1] += sendR;
                }
            }
            else
            {
                work[frameIndex] += sumM;
                if (writeReverbSend) revSend[frameIndex] += sendM;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float SoftKneeLimit(float x)
        {
            if (float.IsNaN(x) || float.IsInfinity(x)) return 0f;
            float ax = Math.Abs(x);
            const float knee = 0.80f;
            if (ax <= knee) return x;
            const float headroom = 0.195f;
            float excess = (ax - knee) / headroom;
            float limited = knee + headroom * (float)Math.Tanh(excess);
            return x >= 0f ? limited : -limited;
        }
    }
}
