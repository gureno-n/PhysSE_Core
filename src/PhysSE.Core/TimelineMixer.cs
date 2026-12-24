using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;

namespace PhysSE.Core
{
    public enum TimelineScatterMode
    {
        Poisson,
        GranularLoop,
        DenseBed
    }

    [Serializable]
    public sealed class TimelineSpatialReverbSpec
    {
        public bool Enabled = true;
        public float Rt60Sec = 1.1f;
        public float PreDelayMs = 12.0f;
        public float Damping = 0.45f;
        public float Diffusion = 0.80f;
        public float StereoWidth = 1.0f;
        public float WetMix = 0.30f;
        /// <summary>直接音と拡散残響が均衡する臨界距離 [m]。遠い音源ほど D/R 比が下がり拡散残響が深まる。</summary>
        public float CriticalDistanceM = 2.5f;
    }

    public sealed class TimelineSourceData
    {
        public string SourceId { get; }
        public string SourcePath { get; }
        public float[] Samples { get; }
        public int Channels { get; }
        public int SampleRate { get; }

        public TimelineSourceData(string sourceId, string sourcePath, float[] samples, int channels, int sampleRate)
        {
            SourceId = sourceId;
            SourcePath = sourcePath;
            Samples = samples ?? Array.Empty<float>();
            Channels = MathEx.Clamp(channels, 1, 2);
            SampleRate = Math.Max(8000, sampleRate);
        }
    }

    [Serializable]
    public sealed class TimelineEventSpec
    {
        public string Id;
        public string Source;
        public float TimeSec;
        public float TrimStartSec;
        public float? TrimEndSec;
        public float GainDb;
        public float PitchScale = 1.0f;
        public float Pan;
        public float? ItdMs;
        public float? DistanceM;
        /// <summary>リスナー原点からの3D相対座標 [x(右+), y(上+), z(前+)] (m)。指定時は距離・方位角・仰角を自動算出。</summary>
        public float[] Position3D;
        /// <summary>水平方位角 [deg] (0=正面, +90=右, -90=左, ±180=背後)。</summary>
        public float? AzimuthDeg;
        /// <summary>仰角 [deg] (-90=真下 .. +90=真上)。</summary>
        public float? ElevationDeg;
        /// <summary>ステレオ定位幅スケール (0=完全中央モノラル, 1=フル定位)。未指定時は 1.0。</summary>
        public float? StereoWidth;
        /// <summary>空間拡散リバーブへの明示センド量 (0..1)。未指定時は距離と CriticalDistanceM から自動算出。</summary>
        public float? ReverbSend;
        public float FadeInSec = 0.002f;
        public float FadeOutSec = 0.008f;
    }

    [Serializable]
    public sealed class TimelineScatterTrackSpec
    {
        public string Id = "scatter";
        public TimelineScatterMode Mode = TimelineScatterMode.Poisson;
        public List<string> Sources = new List<string>();
        public float StartSec = 0.0f;
        public float EndSec = 5.0f;
        public float RatePerSec = 20.0f;
        public float ModulationHz = 0.0f;
        public float ModulationDepth = 0.0f;
        public float GrainIntervalSec = 0.14f;
        public float JitterSec = 0.03f;
        public float[] TrimStartRangeSec;
        public float[] TrimDurationRangeSec;
        public float[] GainDbRange;
        public float[] PitchRange;
        public float[] PanRange;
        public float[] DistanceRangeM;
        /// <summary>3D 水平方位角範囲 [minDeg, maxDeg] (例: [-180, 180] で全周囲散布)。</summary>
        public float[] AzimuthRangeDeg;
        /// <summary>3D 仰角範囲 [minDeg, maxDeg] (例: [-10, 45])。</summary>
        public float[] ElevationRangeDeg;
        /// <summary>true のとき距離を 2D 面積比例 (r ∝ sqrt(u), 到着密度 ∝ 2πr dr) でサンプルする。</summary>
        public bool AreaWeightedDistance = false;
        /// <summary>ステレオ広がり幅 (0=モノラル中央, 1=最大ステレオ広がり)。DenseBed・Poisson・GranularLoop すべてに適用。</summary>
        public float StereoWidth = 1.0f;
        /// <summary>空間拡散リバーブへのセンド量上書き (0..1)。未指定時は距離連動 D/R 自動算出。</summary>
        public float? ReverbSend;
        public float FadeInSec = 0.002f;
        public float FadeOutSec = 0.015f;
        public int MaxEvents = 4000;
    }

    public sealed class TimelineMixSpec
    {
        public int SampleRate = 48000;
        public int Channels = 2;
        public WavBitDepth BitDepth = WavBitDepth.Pcm16;
        public float? DurationSec;
        public int Seed = 1024;
        public Dictionary<string, TimelineSourceData> Sources { get; } = new Dictionary<string, TimelineSourceData>(StringComparer.OrdinalIgnoreCase);
        public List<TimelineEventSpec> Events { get; } = new List<TimelineEventSpec>();
        public List<TimelineScatterTrackSpec> ScatterTracks { get; } = new List<TimelineScatterTrackSpec>();
        public TimelineSpatialReverbSpec SpatialReverb;
        public List<AudioProcessingOperation> MasterOperations { get; } = new List<AudioProcessingOperation>();
    }

    [Serializable]
    public sealed class TimelinePlacedEventRecord
    {
        public string EventId;
        public string TrackId;
        public string SourceId;
        public string SourcePath;
        public float StartTimeSec;
        public float DurationSec;
        public float GainDb;
        public float PitchScale;
        public float Pan;
        public float PeakLinear;
    }

    public sealed class TimelineMixResult
    {
        public float[] Samples { get; }
        public int Channels { get; }
        public int SampleRate { get; }
        public int FrameCount => Channels > 0 ? Samples.Length / Channels : 0;
        public float DurationSec => SampleRate > 0 ? (float)FrameCount / SampleRate : 0f;
        public float PeakLinear { get; }
        public float PeakDb { get; }
        public float RmsDb { get; }
        public int ClippedSamples { get; }
        public IReadOnlyList<TimelinePlacedEventRecord> PlacedEvents { get; }

        public TimelineMixResult(
            float[] samples,
            int channels,
            int sampleRate,
            float peakLinear,
            float rmsLinear,
            int clippedSamples,
            IReadOnlyList<TimelinePlacedEventRecord> placedEvents)
        {
            Samples = samples;
            Channels = channels;
            SampleRate = sampleRate;
            PeakLinear = peakLinear;
            PeakDb = MathEx.LinearToDb(peakLinear);
            RmsDb = MathEx.LinearToDb(rmsLinear);
            ClippedSamples = clippedSamples;
            PlacedEvents = placedEvents;
        }
    }

    /// <summary>
    /// 宣言的タイムライン／ポアソン・グラニュラー散布合成エンジン (mix_timeline 本体)。
    /// 実験で確認されたイベント配列＋非周期グラニュラー／ポアソン散布・距離減衰・パン・ITD・マスタ処理を統一実装。
    /// </summary>
    public static class TimelineMixer
    {
        public static TimelineSourceData LoadWavSource(string sourceId, string filePath)
        {
            return LoadWavSource(sourceId, filePath, WavDecoder.DefaultMaxDecodedPcmBytes);
        }

        public static TimelineSourceData LoadWavSource(string sourceId, string filePath, long maxDecodedPcmBytes)
        {
            WavAudioData wav = WavDecoder.ReadWavFile(filePath, maxDecodedPcmBytes);
            return new TimelineSourceData(sourceId, Path.GetFullPath(filePath), wav.Samples, wav.Channels, wav.SampleRate);
        }

        public static TimelineMixResult Mix(TimelineMixSpec spec)
        {
            if (spec == null) throw new ArgumentNullException(nameof(spec));

            int sr = MathEx.Clamp(spec.SampleRate, 8000, 192000);
            int ch = MathEx.Clamp(spec.Channels, 1, 2);
            var rng = new FastDeterministicRng(spec.Seed);
            var fileCache = new Dictionary<string, TimelineSourceData>(StringComparer.OrdinalIgnoreCase);

            // 1. 全イベントリストを展開（明示イベント + 離散散布トラック）、DenseBed トラックは別途抽出
            var expanded = new List<(TimelineEventSpec ev, string trackId, float poissonRate)>();
            var denseBedTracks = new List<(TimelineScatterTrackSpec tr, int index)>();

            if (spec.Events != null)
            {
                for (int i = 0; i < spec.Events.Count; i++)
                {
                    if (spec.Events[i] != null)
                        expanded.Add((spec.Events[i], "events", 0f));
                }
            }

            if (spec.ScatterTracks != null)
            {
                for (int tIdx = 0; tIdx < spec.ScatterTracks.Count; tIdx++)
                {
                    TimelineScatterTrackSpec tr = spec.ScatterTracks[tIdx];
                    if (tr == null || tr.Sources == null || tr.Sources.Count == 0) continue;
                    if (tr.Mode == TimelineScatterMode.DenseBed)
                        denseBedTracks.Add((tr, tIdx));
                    else
                        ExpandScatterTrack(tr, tIdx, ref rng, expanded);
                }
            }

            // 2. Pass 1: オーディオバッファ未確保のまま全イベントのメタデータ・長さを事前計画（ピークメモリ大幅削減）
            var planned = new List<PlannedEvent>(expanded.Count);
            float maxEndSec = spec.DurationSec.HasValue && spec.DurationSec.Value > 0.01f
                ? MathEx.Clamp(spec.DurationSec.Value, 0.05f, 120.0f)
                : 0.1f;

            for (int i = 0; i < denseBedTracks.Count; i++)
            {
                float bedEnd = Math.Max(0.05f, denseBedTracks[i].tr.EndSec);
                if (!spec.DurationSec.HasValue && bedEnd > maxEndSec)
                    maxEndSec = bedEnd;
            }

            bool useReverbBus = spec.SpatialReverb != null && spec.SpatialReverb.Enabled && spec.SpatialReverb.WetMix > 1e-4f && ch == 2;
            float criticalDistM = useReverbBus ? MathEx.Clamp(MathEx.Sanitize(spec.SpatialReverb.CriticalDistanceM, 2.5f), 0.25f, 50.0f) : 2.5f;

            for (int i = 0; i < expanded.Count; i++)
            {
                TimelineEventSpec ev = expanded[i].ev;
                string trackId = expanded[i].trackId;
                TimelineSourceData src = ResolveSource(ev.Source, spec.Sources, fileCache);
                if (src == null || src.Samples.Length == 0) continue;

                if (!TryPlanEvent(ev, trackId, i, src, sr, criticalDistM, expanded[i].poissonRate, out PlannedEvent p))
                    continue;

                float endSec = p.StartTimeSec + p.DurationSec + Math.Abs(p.ItdSec);
                if (!spec.DurationSec.HasValue && endSec > maxEndSec)
                    maxEndSec = endSec;
                planned.Add(p);
            }

            maxEndSec = MathEx.Clamp(maxEndSec, 0.05f, 120.0f);
            long totalFrames64 = Math.Max(1L, (long)Math.Ceiling((double)maxEndSec * sr));
            long mixBytes = AudioProcessor.ValidatePcmBufferBudget(totalFrames64, ch, AudioProcessor.MaxPcmBudgetBytes, "TimelineMixer ミックスバッファ");
            long reverbBytes = useReverbBus
                ? AudioProcessor.ValidatePcmBufferBudget(totalFrames64, 2, AudioProcessor.MaxPcmBudgetBytes, "TimelineMixer リバーブバス")
                : 0L;
            long timelineWorkBytes = checked(mixBytes + (useReverbBus ? reverbBytes * 2L : 0L));
            if (timelineWorkBytes > AudioProcessor.MaxPcmBudgetBytes)
            {
                throw new InvalidOperationException(
                    $"TimelineMixer: ミックス作業メモリ量 {timelineWorkBytes / (1024.0 * 1024.0):F2} MiB が上限 {AudioProcessor.MaxPcmBudgetBytes / (1024.0 * 1024.0):F2} MiB を超過します。");
            }
            // マスター操作のメモリ予算もミックス開始前に事前検証する
            AudioProcessor.ValidateOperationsBudget(totalFrames64, ch, sr, spec.MasterOperations, AudioProcessor.MaxPcmBudgetBytes);

            int totalFrames = (int)totalFrames64;
            float[] mixBuf = new float[checked(totalFrames * ch)];
            float[] reverbSendBuf = useReverbBus ? new float[checked(totalFrames * 2)] : null;
            var placedRecords = new List<TimelinePlacedEventRecord>(planned.Count + denseBedTracks.Count);

            // 3. Pass 2: ArrayPool<float>.Shared の再利用スクラッチで逐次合成→即 mixBuf 加算（ストリーミング加算）
            var pool = ArrayPool<float>.Shared;
            float[] evScratch = null;
            float[] aaScratch = null;
            try
            {
                for (int i = 0; i < planned.Count; i++)
                {
                    PlannedEvent p = planned[i];
                    float peakLinear = RenderAndAccumulateEvent(
                        p, mixBuf, reverbSendBuf, totalFrames, ch, sr, pool, ref evScratch, ref aaScratch);

                    placedRecords.Add(new TimelinePlacedEventRecord
                    {
                        EventId = p.EventId,
                        TrackId = p.TrackId,
                        SourceId = p.Source.SourceId,
                        SourcePath = p.Source.SourcePath,
                        StartTimeSec = p.StartTimeSec,
                        DurationSec = p.DurationSec,
                        GainDb = p.EffectiveGainDb,
                        PitchScale = p.PitchScale,
                        Pan = p.Pan,
                        PeakLinear = peakLinear
                    });
                }
            }
            finally
            {
                if (evScratch != null) pool.Return(evScratch);
                if (aaScratch != null) pool.Return(aaScratch);
            }

            // 3b. Campbell の定理に基づく無限密度・連続粒子床 (DenseBed) トラックを直接合成加算
            for (int i = 0; i < denseBedTracks.Count; i++)
            {
                var (tr, tIdx) = denseBedTracks[i];
                var resolvedSources = new List<TimelineSourceData>(tr.Sources.Count);
                for (int s = 0; s < tr.Sources.Count; s++)
                {
                    TimelineSourceData src = ResolveSource(tr.Sources[s], spec.Sources, fileCache);
                    if (src != null && src.Samples.Length > 0)
                        resolvedSources.Add(src);
                }
                if (resolvedSources.Count == 0) continue;

                TimelinePlacedEventRecord bedRec = SynthesizeAndAddDenseBed(
                    tr, tIdx, resolvedSources, mixBuf, reverbSendBuf, totalFrames, ch, sr, criticalDistM, ref rng);
                if (bedRec != null)
                    placedRecords.Add(bedRec);
            }

            // 3c. 共有 3D 拡散リバーブバスをレンダリングして加算
            if (useReverbBus && reverbSendBuf != null)
            {
                TimelineSpatialReverbSpec rv = spec.SpatialReverb;
                float[] wet = AudioProcessor.RenderSpatialReverbWetOnly(
                    reverbSendBuf,
                    totalFrames,
                    totalFrames,
                    sr,
                    rv.Rt60Sec,
                    rv.PreDelayMs,
                    rv.Damping,
                    rv.Diffusion,
                    rv.StereoWidth);
                float wetMix = MathEx.Clamp01(MathEx.Sanitize(rv.WetMix, 0.30f));
                for (int i = 0; i < mixBuf.Length; i++)
                    mixBuf[i] += wet[i] * wetMix;
            }

            // 4. マスターバス DSP 処理
            AudioProcessingResult post = AudioProcessor.Process(mixBuf, ch, sr, spec.MasterOperations);
            AudioProcessor.Measure(post.Samples, out float peakLin, out float rmsLin, out int clips);

            return new TimelineMixResult(post.Samples, post.Channels, post.SampleRate, peakLin, rmsLin, clips, placedRecords);
        }

        private static void ExpandScatterTrack(
            TimelineScatterTrackSpec tr,
            int trackIndex,
            ref FastDeterministicRng rng,
            List<(TimelineEventSpec ev, string trackId, float poissonRate)> output)
        {
            string trackId = string.IsNullOrWhiteSpace(tr.Id) ? $"scatter_{trackIndex}" : tr.Id;
            float startSec = Math.Max(0f, tr.StartSec);
            float endSec = Math.Max(startSec + 0.01f, tr.EndSec);
            int maxEvents = MathEx.Clamp(tr.MaxEvents > 0 ? tr.MaxEvents : 4000, 1, 20000);
            int emitted = 0;

            if (tr.Mode == TimelineScatterMode.GranularLoop)
            {
                float step = Math.Max(0.01f, tr.GrainIntervalSec);
                float jitter = Math.Max(0f, tr.JitterSec);
                for (float t = startSec; t < endSec && emitted < maxEvents; t += step)
                {
                    float jittered = MathEx.Clamp(t + rng.Range(-jitter, jitter), startSec, Math.Max(startSec, endSec - 0.005f));
                    output.Add((CreateScatteredEvent(tr, trackId, emitted, jittered, ref rng), trackId, 0f));
                    emitted++;
                }
                return;
            }

            // Lewis-Shedler Thinning 法による非定常ポアソン到着
            float baseRate = Math.Max(0.1f, tr.RatePerSec);
            float modHz = Math.Max(0f, tr.ModulationHz);
            float modDepth = MathEx.Clamp(tr.ModulationDepth, 0f, 0.95f);
            float maxRate = baseRate * (1.0f + modDepth);

            double curT = startSec;
            int guard = 0;
            while (curT < endSec && emitted < maxEvents && guard < maxEvents * 6)
            {
                guard++;
                double u = Math.Max(1e-7, 1.0 - rng.NextFloat());
                curT += -Math.Log(u) / maxRate;
                if (curT >= endSec) break;

                if (modHz > 0.001f && modDepth > 0.001f)
                {
                    double instRate = baseRate * (1.0 + modDepth * Math.Sin(2.0 * Math.PI * modHz * curT));
                    double acceptProb = Math.Max(0.0, Math.Min(1.0, instRate / maxRate));
                    if (rng.NextFloat() > acceptProb) continue;
                }

                output.Add((CreateScatteredEvent(tr, trackId, emitted, (float)curT, ref rng), trackId, tr.Mode == TimelineScatterMode.Poisson ? baseRate : 0f));
                emitted++;
            }
        }

        private static TimelineEventSpec CreateScatteredEvent(
            TimelineScatterTrackSpec tr,
            string trackId,
            int index,
            float timeSec,
            ref FastDeterministicRng rng)
        {
            string src = tr.Sources[rng.RangeInt(0, tr.Sources.Count)];
            float trimStart = SampleRange(tr.TrimStartRangeSec, 0f, ref rng);
            float? trimEnd = null;
            if (tr.TrimDurationRangeSec != null && tr.TrimDurationRangeSec.Length >= 2)
            {
                float dur = Math.Max(0.005f, SampleRange(tr.TrimDurationRangeSec, 0.25f, ref rng));
                trimEnd = trimStart + dur;
            }

            float gainDb = SampleRange(tr.GainDbRange, 0f, ref rng);
            float pitch = MathEx.Clamp(SampleRange(tr.PitchRange, 1.0f, ref rng), 0.25f, 4.0f);
            float pan = MathEx.Clamp(SampleRange(tr.PanRange, 0f, ref rng), -1f, 1f);
            float? azDeg = (tr.AzimuthRangeDeg != null && tr.AzimuthRangeDeg.Length >= 1)
                ? (float?)SampleRange(tr.AzimuthRangeDeg, 0f, ref rng)
                : null;
            float? elDeg = (tr.ElevationRangeDeg != null && tr.ElevationRangeDeg.Length >= 1)
                ? (float?)SampleRange(tr.ElevationRangeDeg, 0f, ref rng)
                : null;
            float? dist = null;
            if (tr.DistanceRangeM != null && tr.DistanceRangeM.Length >= 2)
            {
                float dMin = Math.Max(0.1f, Math.Min(tr.DistanceRangeM[0], tr.DistanceRangeM[1]));
                float dMax = Math.Max(dMin, Math.Max(tr.DistanceRangeM[0], tr.DistanceRangeM[1]));
                if (tr.AreaWeightedDistance && dMax > dMin + 1e-4f)
                {
                    float u = rng.NextFloat();
                    dist = (float)Math.Sqrt(dMin * dMin + (dMax * dMax - dMin * dMin) * u);
                }
                else
                {
                    dist = rng.Range(dMin, dMax);
                }
            }
            else if (tr.DistanceRangeM != null && tr.DistanceRangeM.Length == 1)
            {
                dist = Math.Max(0.1f, tr.DistanceRangeM[0]);
            }

            return new TimelineEventSpec
            {
                Id = $"{trackId}_{index:0000}",
                Source = src,
                TimeSec = timeSec,
                TrimStartSec = trimStart,
                TrimEndSec = trimEnd,
                GainDb = gainDb,
                PitchScale = pitch,
                Pan = pan,
                AzimuthDeg = azDeg,
                ElevationDeg = elDeg,
                DistanceM = dist,
                StereoWidth = tr.StereoWidth,
                ReverbSend = tr.ReverbSend,
                FadeInSec = tr.FadeInSec,
                FadeOutSec = tr.FadeOutSec
            };
        }

        private static float SampleRange(float[] range, float defaultVal, ref FastDeterministicRng rng)
        {
            if (range == null || range.Length == 0) return defaultVal;
            if (range.Length == 1) return range[0];
            float min = Math.Min(range[0], range[1]);
            float max = Math.Max(range[0], range[1]);
            return rng.Range(min, max);
        }

        private static TimelineSourceData ResolveSource(
            string keyOrPath,
            Dictionary<string, TimelineSourceData> map,
            Dictionary<string, TimelineSourceData> fileCache)
        {
            if (string.IsNullOrWhiteSpace(keyOrPath)) return null;
            if (map != null && map.TryGetValue(keyOrPath, out TimelineSourceData found))
                return found;
            if (fileCache.TryGetValue(keyOrPath, out TimelineSourceData cached))
                return cached;

            if (File.Exists(keyOrPath))
            {
                TimelineSourceData loaded = LoadWavSource(Path.GetFileNameWithoutExtension(keyOrPath), keyOrPath);
                fileCache[keyOrPath] = loaded;
                return loaded;
            }
            return null;
        }

        private struct PlannedEvent
        {
            public string EventId;
            public string TrackId;
            public TimelineSourceData Source;
            public int TrimStartFrame;
            public int TrimFrames;
            public long OutFrames;
            public float EffectiveRate;
            public float StartTimeSec;
            public float DurationSec;
            public float EffectiveGainDb;
            public float GainLinear;
            public float PitchScale;
            public float Pan;
            public float ItdSec;
            public float ReverbSendGain;
            public float AirLpfHz;
            public float FadeInSec;
            public float FadeOutSec;
        }

        private static bool TryPlanEvent(
            TimelineEventSpec ev,
            string trackId,
            int index,
            TimelineSourceData src,
            int targetSampleRate,
            float criticalDistanceM,
            float poissonRate,
            out PlannedEvent planned)
        {
            planned = default;
            int srcFramesTotal = src.Samples.Length / src.Channels;
            if (srcFramesTotal <= 0) return false;

            int sFrame = 0;
            int eFrame = srcFramesTotal;
            if (ev.TrimStartSec > 0.0001f || ev.TrimEndSec.HasValue)
            {
                sFrame = MathEx.Clamp((int)Math.Round(Math.Max(0f, ev.TrimStartSec) * src.SampleRate), 0, Math.Max(0, srcFramesTotal - 1));
                eFrame = ev.TrimEndSec.HasValue
                    ? MathEx.Clamp((int)Math.Round(ev.TrimEndSec.Value * src.SampleRate), sFrame + 1, srcFramesTotal)
                    : srcFramesTotal;
            }
            int trimFrames = eFrame - sFrame;
            if (trimFrames <= 0) return false;

            // 3D 空間座標 / 方位角・仰角の解決
            float? effDistM = ev.DistanceM;
            float pan = MathEx.Clamp(MathEx.Sanitize(ev.Pan, 0f), -1f, 1f);
            float spatialPinnaLpfScale = 1.0f;
            bool has3DSpatial = false;

            if (ev.Position3D != null && ev.Position3D.Length >= 3)
            {
                float px = MathEx.Sanitize(ev.Position3D[0], 0f);
                float py = MathEx.Sanitize(ev.Position3D[1], 0f);
                float pz = MathEx.Sanitize(ev.Position3D[2], 1f);
                float dist3 = (float)Math.Sqrt(px * px + py * py + pz * pz);
                if (!effDistM.HasValue && dist3 > 0.01f)
                    effDistM = Math.Max(0.1f, dist3);

                if (dist3 > 1e-4f)
                {
                    float lateral = px / dist3;
                    pan = MathEx.Clamp(lateral, -1f, 1f);
                    float frontBack = pz / dist3;
                    float elevRatio = Math.Abs(py) / dist3;
                    if (frontBack < 0f)
                        spatialPinnaLpfScale *= MathEx.Lerp(1.0f, 0.78f, -frontBack);
                    if (elevRatio > 0.45f)
                        spatialPinnaLpfScale *= MathEx.Lerp(1.0f, 0.88f, (elevRatio - 0.45f) / 0.55f);
                    has3DSpatial = true;
                }
            }
            else if (ev.AzimuthDeg.HasValue || ev.ElevationDeg.HasValue)
            {
                double azRad = MathEx.Sanitize(ev.AzimuthDeg ?? 0f, 0f) * Math.PI / 180.0;
                double elRad = MathEx.Clamp(MathEx.Sanitize(ev.ElevationDeg ?? 0f, 0f), -89f, 89f) * Math.PI / 180.0;
                double cosEl = Math.Cos(elRad);
                float sinAz = (float)(Math.Sin(azRad) * cosEl);
                float frontBack = (float)(Math.Cos(azRad) * cosEl);
                float elevRatio = (float)Math.Abs(Math.Sin(elRad));

                pan = MathEx.Clamp(sinAz, -1f, 1f);
                if (frontBack < 0f)
                    spatialPinnaLpfScale *= MathEx.Lerp(1.0f, 0.78f, -frontBack);
                if (elevRatio > 0.45f)
                    spatialPinnaLpfScale *= MathEx.Lerp(1.0f, 0.88f, (elevRatio - 0.45f) / 0.55f);
                has3DSpatial = true;
            }

            if (ev.StereoWidth.HasValue)
            {
                float sw = MathEx.Clamp01(MathEx.Sanitize(ev.StereoWidth.Value, 1.0f));
                pan *= sw;
            }

            float pitch = MathEx.Clamp(ev.PitchScale <= 0f ? 1.0f : ev.PitchScale, 0.25f, 4.0f);
            float effectiveRate = pitch * ((float)src.SampleRate / targetSampleRate);
            long outFrames = (Math.Abs(effectiveRate - 1.0f) < 1e-4f || trimFrames <= 2)
                ? trimFrames
                : Math.Max(1L, (long)Math.Floor((trimFrames - 1.0) / effectiveRate) + 1L);

            float distGainDb = 0f;
            float distAttenLin = 1.0f;
            float airLpfHz = 0f;
            if (effDistM.HasValue && effDistM.Value > 0.05f)
            {
                float d = effDistM.Value;
                distAttenLin = 1.0f / (1.0f + Math.Max(0f, d - 0.5f) * 0.55f);
                distGainDb = MathEx.LinearToDb(distAttenLin);
                airLpfHz = Math.Max(1400f, 16500f / (1.0f + Math.Max(0f, d - 0.5f) * 0.16f)) * spatialPinnaLpfScale;
            }
            else if (spatialPinnaLpfScale < 0.99f)
            {
                airLpfHz = 16500f * spatialPinnaLpfScale;
            }

            float totalGainDb = ev.GainDb + distGainDb;
            float durationSec = (float)((double)outFrames / targetSampleRate);
            // Independent arrivals add in power. Preserve the first four voices' worth of energy.
            float expectedOverlap = poissonRate * durationSec;
            if (expectedOverlap > 4f)
                totalGainDb += MathEx.LinearToDb((float)Math.Sqrt(4f / expectedOverlap));

            float gainLinear = expectedOverlap > 4f || Math.Abs(totalGainDb) > 0.01f ? MathEx.DbToLinear(totalGainDb) : 1.0f;

            float defaultItdMax = has3DSpatial ? 0.00065f : 0.00035f;
            float itdSec = ev.ItdMs.HasValue
                ? MathEx.Clamp(ev.ItdMs.Value * 0.001f, -0.003f, 0.003f)
                : pan * defaultItdMax;

            float reverbSendGain;
            if (ev.ReverbSend.HasValue)
            {
                reverbSendGain = MathEx.Clamp(MathEx.Sanitize(ev.ReverbSend.Value, 0.35f), 0f, 4.0f);
            }
            else if (effDistM.HasValue && effDistM.Value > 0.05f)
            {
                float d = effDistM.Value;
                float diffuseAtten = 1.0f / (float)Math.Sqrt(1.0 + Math.Max(0.0, d - 0.5) * 0.14);
                float drWeight = d / (d + Math.Max(0.25f, criticalDistanceM));
                reverbSendGain = MathEx.Clamp((diffuseAtten / Math.Max(0.08f, distAttenLin)) * (0.25f + 1.15f * drWeight), 0.10f, 3.0f);
            }
            else
            {
                reverbSendGain = 0.45f;
            }

            planned = new PlannedEvent
            {
                EventId = string.IsNullOrWhiteSpace(ev.Id) ? $"ev_{index:0000}" : ev.Id,
                TrackId = trackId,
                Source = src,
                TrimStartFrame = sFrame,
                TrimFrames = trimFrames,
                OutFrames = outFrames,
                EffectiveRate = effectiveRate,
                StartTimeSec = Math.Max(0f, ev.TimeSec),
                DurationSec = durationSec,
                EffectiveGainDb = totalGainDb,
                GainLinear = gainLinear,
                PitchScale = pitch,
                Pan = pan,
                ItdSec = itdSec,
                ReverbSendGain = reverbSendGain,
                AirLpfHz = airLpfHz,
                FadeInSec = Math.Max(0f, ev.FadeInSec),
                FadeOutSec = Math.Max(0f, ev.FadeOutSec)
            };
            return true;
        }

        private static void EnsurePoolBuffer(ArrayPool<float> pool, ref float[] buf, int minLength)
        {
            if (buf != null && buf.Length >= minLength) return;
            if (buf != null) pool.Return(buf);
            buf = pool.Rent(minLength);
        }

        private static float RenderAndAccumulateEvent(
            PlannedEvent p,
            float[] mixBuf,
            float[] reverbSendBuf,
            int totalFrames,
            int outChannels,
            int sr,
            ArrayPool<float> pool,
            ref float[] evScratch,
            ref float[] aaScratch)
        {
            int srcCh = p.Source.Channels;
            long baseStartFrame = (long)Math.Round(p.StartTimeSec * sr);
            if (p.OutFrames <= 0 || baseStartFrame >= totalFrames) return 0f;

            // 実際に出力尺 [0, totalFrames) に入る範囲だけに作業バッファを限定する
            long visibleFrames64 = Math.Min(p.OutFrames, Math.Max(0L, totalFrames - baseStartFrame));
            if (visibleFrames64 <= 0) return 0f;

            AudioProcessor.ValidatePcmBufferBudget(visibleFrames64, srcCh, AudioProcessor.MaxPcmBudgetBytes, "TimelineMixer イベント作業バッファ");
            int visibleFrames = (int)visibleFrames64;
            int outLen = checked(visibleFrames * srcCh);

            EnsurePoolBuffer(pool, ref evScratch, outLen);
            Span<float> evSpan = evScratch.AsSpan(0, outLen);

            int trimStartIdx = p.TrimStartFrame * srcCh;
            bool needResample = Math.Abs(p.EffectiveRate - 1.0f) >= 1e-4f && p.TrimFrames > 2;
            float gainLin = p.GainLinear;

            if (needResample)
            {
                double rate = p.EffectiveRate;
                int neededSrcFrames = Math.Min(p.TrimFrames, (int)Math.Min(int.MaxValue, (long)Math.Ceiling((visibleFrames - 1) * rate) + 4L));
                int neededSrcLen = checked(neededSrcFrames * srcCh);
                ReadOnlySpan<float> srcSpan;
                if (p.EffectiveRate > 1.02f)
                {
                    AudioProcessor.ValidatePcmBufferBudget(neededSrcFrames, srcCh, AudioProcessor.MaxPcmBudgetBytes, "TimelineMixer AA 作業バッファ");
                    EnsurePoolBuffer(pool, ref aaScratch, neededSrcLen);
                    Span<float> aaSpan = aaScratch.AsSpan(0, neededSrcLen);
                    p.Source.Samples.AsSpan(trimStartIdx, neededSrcLen).CopyTo(aaSpan);
                    float aaFreq = MathEx.Clamp((sr * 0.42f) / p.EffectiveRate, 200f, sr * 0.45f);
                    AudioProcessor.ApplyButterworthLpf(aaSpan, srcCh, sr, aaFreq, 4);
                    srcSpan = aaSpan;
                }
                else
                {
                    srcSpan = p.Source.Samples.AsSpan(trimStartIdx, neededSrcLen);
                }

                int srcFrames = neededSrcFrames;
                if (srcCh == 1)
                {
                    for (int f = 0; f < visibleFrames; f++)
                    {
                        double srcPos = f * rate;
                        int i1 = Math.Min(srcFrames - 1, (int)Math.Floor(srcPos));
                        float mu = (float)(srcPos - i1);
                        int i0 = i1 > 0 ? i1 - 1 : 0;
                        int i2 = i1 + 1 < srcFrames ? i1 + 1 : srcFrames - 1;
                        int i3 = i1 + 2 < srcFrames ? i1 + 2 : srcFrames - 1;
                        evSpan[f] = AudioProcessor.CatmullRom(srcSpan[i0], srcSpan[i1], srcSpan[i2], srcSpan[i3], mu) * gainLin;
                    }
                }
                else
                {
                    for (int f = 0; f < visibleFrames; f++)
                    {
                        double srcPos = f * rate;
                        int i1 = Math.Min(srcFrames - 1, (int)Math.Floor(srcPos));
                        float mu = (float)(srcPos - i1);
                        int i0 = (i1 > 0 ? i1 - 1 : 0) * 2;
                        int i1Idx = i1 * 2;
                        int i2 = (i1 + 1 < srcFrames ? i1 + 1 : srcFrames - 1) * 2;
                        int i3 = (i1 + 2 < srcFrames ? i1 + 2 : srcFrames - 1) * 2;
                        int dstIdx = f * 2;
                        evSpan[dstIdx] = AudioProcessor.CatmullRom(srcSpan[i0], srcSpan[i1Idx], srcSpan[i2], srcSpan[i3], mu) * gainLin;
                        evSpan[dstIdx + 1] = AudioProcessor.CatmullRom(srcSpan[i0 + 1], srcSpan[i1Idx + 1], srcSpan[i2 + 1], srcSpan[i3 + 1], mu) * gainLin;
                    }
                }
            }
            else
            {
                ReadOnlySpan<float> srcSpan = p.Source.Samples.AsSpan(trimStartIdx, outLen);
                if (Math.Abs(gainLin - 1.0f) > 1e-6f)
                {
                    for (int i = 0; i < outLen; i++)
                        evSpan[i] = srcSpan[i] * gainLin;
                }
                else
                {
                    srcSpan.CopyTo(evSpan);
                }
            }

            // Cosine フェードイン／アウトをインプレース適用
            if (p.FadeInSec > 0.0001f)
            {
                long totalFadeIn = Math.Min(p.OutFrames, Math.Max(0L, (long)Math.Round(p.FadeInSec * sr)));
                int inFrames = (int)Math.Min(visibleFrames, totalFadeIn);
                for (int f = 0; f < inFrames; f++)
                {
                    float u = totalFadeIn > 1 ? (float)f / (totalFadeIn - 1) : 1f;
                    float w = 0.5f * (1.0f - (float)Math.Cos(Math.PI * u));
                    int idx = f * srcCh;
                    for (int c = 0; c < srcCh; c++) evSpan[idx + c] *= w;
                }
            }
            if (p.FadeOutSec > 0.0001f)
            {
                long totalFadeOut = Math.Min(p.OutFrames, Math.Max(0L, (long)Math.Round(p.FadeOutSec * sr)));
                long fadeOutStart = p.OutFrames - totalFadeOut;
                if (fadeOutStart < visibleFrames && totalFadeOut > 0)
                {
                    int startF = (int)Math.Max(0L, fadeOutStart);
                    for (int f = startF; f < visibleFrames; f++)
                    {
                        long distFromEnd = (p.OutFrames - 1) - f;
                        float u = totalFadeOut > 1 ? (float)distFromEnd / (totalFadeOut - 1) : 1f;
                        float w = 0.5f * (1.0f - (float)Math.Cos(Math.PI * u));
                        int idx = f * srcCh;
                        for (int c = 0; c < srcCh; c++) evSpan[idx + c] *= w;
                    }
                }
            }

            // 物理空気吸収 LPF（距離・耳介方向連動）
            if (p.AirLpfHz > 0f && p.AirLpfHz < sr * 0.46f)
            {
                AudioProcessor.ApplyButterworthLpf(evSpan, srcCh, sr, p.AirLpfHz, 2);
            }

            // ピーク計測とミックス加算を 1 パスで完了
            float peakLinear = 0f;

            if (outChannels == 1)
            {
                for (int f = 0; f < visibleFrames; f++)
                {
                    float s;
                    if (srcCh == 1)
                    {
                        s = MathEx.Sanitize(evSpan[f]);
                        float a = Math.Abs(s);
                        if (a > peakLinear) peakLinear = a;
                    }
                    else
                    {
                        float sL = MathEx.Sanitize(evSpan[f * 2]);
                        float sR = MathEx.Sanitize(evSpan[f * 2 + 1]);
                        float aL = Math.Abs(sL);
                        float aR = Math.Abs(sR);
                        if (aL > peakLinear) peakLinear = aL;
                        if (aR > peakLinear) peakLinear = aR;
                        s = 0.5f * (sL + sR);
                    }
                    long dstFrame = baseStartFrame + f;
                    if (dstFrame >= 0 && dstFrame < totalFrames)
                        mixBuf[(int)dstFrame] += s;
                }
                return peakLinear;
            }

            float angle = (p.Pan + 1.0f) * 0.25f * (float)Math.PI;
            float gL = (float)Math.Cos(angle);
            float gR = (float)Math.Sin(angle);
            if (srcCh == 2)
            {
                gL *= 1.4142135f;
                gR *= 1.4142135f;
            }

            int delayFrames = (int)Math.Round(Math.Abs(p.ItdSec) * sr);
            int delayL = p.ItdSec > 0f ? delayFrames : 0;
            int delayR = p.ItdSec < 0f ? delayFrames : 0;
            bool sendReverb = reverbSendBuf != null && p.ReverbSendGain > 1e-4f;
            float rvGain = p.ReverbSendGain;

            for (int f = 0; f < visibleFrames; f++)
            {
                float sL, sR;
                if (srcCh == 1)
                {
                    sL = MathEx.Sanitize(evSpan[f]);
                    sR = sL;
                    float a = Math.Abs(sL);
                    if (a > peakLinear) peakLinear = a;
                }
                else
                {
                    sL = MathEx.Sanitize(evSpan[f * 2]);
                    sR = MathEx.Sanitize(evSpan[f * 2 + 1]);
                    float aL = Math.Abs(sL);
                    float aR = Math.Abs(sR);
                    if (aL > peakLinear) peakLinear = aL;
                    if (aR > peakLinear) peakLinear = aR;
                }

                long dstL = baseStartFrame + f + delayL;
                if (dstL >= 0 && dstL < totalFrames)
                {
                    float vL = sL * gL;
                    int idxL = (int)dstL * 2;
                    mixBuf[idxL] += vL;
                    if (sendReverb) reverbSendBuf[idxL] += vL * rvGain;
                }

                long dstR = baseStartFrame + f + delayR;
                if (dstR >= 0 && dstR < totalFrames)
                {
                    float vR = sR * gR;
                    int idxR = (int)dstR * 2 + 1;
                    mixBuf[idxR] += vR;
                    if (sendReverb) reverbSendBuf[idxR] += vR * rvGain;
                }
            }
            return peakLinear;
        }

        /// <summary>
        /// Campbell の定理（無限密度ポアソン・ショット雑音の連続極限）に基づき、
        /// 任意 sources の平均パワースペクトル・ピッチ幅・2D面積距離空気減衰・左右非相関性を引き継ぐ
        /// 境界なし・非反復の連続粒子床を OLA スペクトル整形で高速直接合成する。
        /// </summary>
        private static TimelinePlacedEventRecord SynthesizeAndAddDenseBed(
            TimelineScatterTrackSpec tr,
            int trackIndex,
            List<TimelineSourceData> sources,
            float[] mixBuf,
            float[] reverbSendBuf,
            int totalFrames,
            int outChannels,
            int sr,
            float criticalDistanceM,
            ref FastDeterministicRng rng)
        {
            string trackId = string.IsNullOrWhiteSpace(tr.Id) ? $"dense_bed_{trackIndex}" : tr.Id;
            float startSec = Math.Max(0f, tr.StartSec);
            float endSec = Math.Max(startSec + 0.05f, tr.EndSec);
            int startFrame = MathEx.Clamp((int)Math.Round(startSec * sr), 0, totalFrames);
            int endFrame = MathEx.Clamp((int)Math.Round(endSec * sr), startFrame, totalFrames);
            int bedFrames = endFrame - startFrame;
            if (bedFrames <= 32) return null;

            const int fftSize = 2048;
            const int hopSize = 1024;
            int halfBins = fftSize / 2;
            double binHz = (double)sr / fftSize;

            float[] hann = new float[fftSize];
            for (int i = 0; i < fftSize; i++)
                hann[i] = 0.5f * (1.0f - (float)Math.Cos(2.0 * Math.PI * i / (fftSize - 1)));

            // 1. 任意 sources から平均パワースペクトル (Welch PSD) と基準アクティブ RMS を抽出
            double[] basePsd = new double[halfBins + 1];
            double[] re = new double[fftSize];
            double[] im = new double[fftSize];
            int totalSourceWindows = 0;
            double sourceRmsSum = 0.0;
            int sourceRmsCount = 0;

            for (int sIdx = 0; sIdx < sources.Count; sIdx++)
            {
                TimelineSourceData src = sources[sIdx];
                float[] monoSrc = ExtractMonoAtRate(src, sr);
                if (monoSrc.Length < 16) continue;

                // ソースのアクティブ区間 RMS を計測
                double sqSum = 0.0;
                int activeCount = 0;
                float peak = 0f;
                for (int i = 0; i < monoSrc.Length; i++)
                {
                    float a = Math.Abs(monoSrc[i]);
                    if (a > peak) peak = a;
                }
                float activeTh = peak * 0.06f;
                for (int i = 0; i < monoSrc.Length; i++)
                {
                    float v = monoSrc[i];
                    if (Math.Abs(v) >= activeTh)
                    {
                        sqSum += (double)v * v;
                        activeCount++;
                    }
                }
                if (activeCount > 0)
                {
                    sourceRmsSum += Math.Sqrt(sqSum / activeCount);
                    sourceRmsCount++;
                }

                int windows = monoSrc.Length >= fftSize ? 1 + (monoSrc.Length - fftSize) / hopSize : 1;
                double[] srcPsd = new double[halfBins + 1];
                int validWin = 0;
                for (int w = 0; w < windows; w++)
                {
                    int pos = w * hopSize;
                    Array.Clear(re, 0, fftSize);
                    Array.Clear(im, 0, fftSize);
                    int copyLen = Math.Min(fftSize, monoSrc.Length - pos);
                    double winE = 0.0;
                    for (int i = 0; i < copyLen; i++)
                    {
                        float x = monoSrc[pos + i];
                        winE += (double)x * x;
                        re[i] = x * hann[i];
                    }
                    if (winE < 1e-12) continue;

                    FftInPlace(re, im, fftSize, false);
                    for (int k = 1; k <= halfBins; k++)
                        srcPsd[k] += re[k] * re[k] + im[k] * im[k];
                    validWin++;
                }

                if (validWin > 0)
                {
                    double psdTotal = 1e-18;
                    for (int k = 1; k <= halfBins; k++) psdTotal += srcPsd[k];
                    for (int k = 1; k <= halfBins; k++) basePsd[k] += srcPsd[k] / psdTotal;
                    totalSourceWindows++;
                }
            }

            if (totalSourceWindows == 0) return null;
            for (int k = 1; k <= halfBins; k++) basePsd[k] /= totalSourceWindows;

            // 2. ピッチ範囲 (PitchRange) によるスペクトル平滑化（多様なサイズ粒子の連続極限）
            double[] shapedPsd = new double[halfBins + 1];
            float pMin = 1.0f, pMax = 1.0f;
            if (tr.PitchRange != null && tr.PitchRange.Length >= 2)
            {
                pMin = MathEx.Clamp(Math.Min(tr.PitchRange[0], tr.PitchRange[1]), 0.25f, 4.0f);
                pMax = MathEx.Clamp(Math.Max(tr.PitchRange[0], tr.PitchRange[1]), pMin, 4.0f);
            }
            const int pitchTaps = 7;
            for (int pt = 0; pt < pitchTaps; pt++)
            {
                float u = pitchTaps > 1 ? (float)pt / (pitchTaps - 1) : 0.5f;
                double pScale = pMin * Math.Pow(pMax / Math.Max(1e-4f, pMin), u);
                for (int k = 1; k <= halfBins; k++)
                {
                    double srcBin = k / pScale;
                    int b0 = (int)Math.Floor(srcBin);
                    double frac = srcBin - b0;
                    if (b0 >= 1 && b0 < halfBins)
                        shapedPsd[k] += (basePsd[b0] * (1.0 - frac) + basePsd[b0 + 1] * frac) / pitchTaps;
                    else if (b0 >= halfBins)
                        shapedPsd[k] += basePsd[halfBins] * 0.25 / pitchTaps;
                }
            }

            // 3. 2D 面積比例距離分布 (p(r) ∝ 2πr dr, 音圧 ∝ 1/r) に基づく空気吸収・HPF/LPF をスペクトルへ適用
            float dMin = 1.0f, dMax = 1.0f;
            bool hasDist = tr.DistanceRangeM != null && tr.DistanceRangeM.Length >= 1;
            if (hasDist)
            {
                dMin = Math.Max(0.1f, tr.DistanceRangeM[0]);
                dMax = tr.DistanceRangeM.Length >= 2 ? Math.Max(dMin, Math.Max(tr.DistanceRangeM[0], tr.DistanceRangeM[1])) : dMin;
                if (tr.DistanceRangeM.Length >= 2) dMin = Math.Max(0.1f, Math.Min(tr.DistanceRangeM[0], tr.DistanceRangeM[1]));
            }

            float meanDistM = hasDist
                ? (tr.AreaWeightedDistance
                    ? (float)(2.0 / 3.0 * (dMax * dMax * dMax - dMin * dMin * dMin) / Math.Max(1e-5, dMax * dMax - dMin * dMin))
                    : 0.5f * (dMin + dMax))
                : 1.5f;
            if (!MathEx.IsFinite(meanDistM) || meanDistM < 0.1f) meanDistM = dMin;

            double[] magGain = new double[halfBins + 1];
            double meanDistAttenSqSum = 0.0;
            const int distSamples = 6;
            double[] rVals = new double[distSamples];
            double[] rWeights = new double[distSamples];
            double[] rAirLpf = new double[distSamples];
            double wSum = 0.0;
            for (int di = 0; di < distSamples; di++)
            {
                double u = (di + 0.5) / distSamples;
                double r = hasDist
                    ? (tr.AreaWeightedDistance
                        ? Math.Sqrt(dMin * dMin + (dMax * dMax - dMin * dMin) * u)
                        : dMin + (dMax - dMin) * u)
                    : 1.0;
                double atten = hasDist ? 1.0 / (1.0 + Math.Max(0.0, r - 0.5) * 0.55) : 1.0;
                double w = (tr.AreaWeightedDistance ? r : 1.0) * atten * atten;
                rVals[di] = r;
                rWeights[di] = w;
                rAirLpf[di] = hasDist ? Math.Max(1400.0, 16500.0 / (1.0 + Math.Max(0.0, r - 0.5) * 0.16)) : sr * 0.45;
                wSum += w;
                meanDistAttenSqSum += atten * atten / distSamples;
            }
            if (wSum < 1e-12) wSum = 1.0;

            for (int k = 1; k <= halfBins; k++)
            {
                double f = k * binHz;
                double airPower = 0.0;
                for (int di = 0; di < distSamples; di++)
                {
                    double fc = rAirLpf[di];
                    double ratio = f / fc;
                    double respSq = 1.0 / (1.0 + ratio * ratio * ratio * ratio);
                    airPower += (rWeights[di] / wSum) * respSq;
                }

                magGain[k] = Math.Sqrt(Math.Max(0.0, shapedPsd[k] * airPower));
            }

            // 4. 50% オーバーラップ sqrt-Hann (Sine) COLA 窓 OLA により左右非相関ガウス雑音をリップル無しでスペクトル整形
            float[] olaWin = new float[fftSize];
            for (int i = 0; i < fftSize; i++)
                olaWin[i] = (float)Math.Sin(Math.PI * (i + 0.5) / fftSize);

            int olaFrames = bedFrames + fftSize;
            float[] bedL = new float[olaFrames];
            float[] bedR = outChannels == 2 ? new float[olaFrames] : null;

            // ステレオ幅（PanRange / AzimuthRangeDeg / StereoWidth から決定）
            float stereoWidth = MathEx.Clamp01(MathEx.Sanitize(tr.StereoWidth, 0.92f));
            float centerPan = 0f;
            if (tr.PanRange != null && tr.PanRange.Length >= 2)
            {
                float pLo = Math.Min(tr.PanRange[0], tr.PanRange[1]);
                float pHi = Math.Max(tr.PanRange[0], tr.PanRange[1]);
                centerPan = MathEx.Clamp(0.5f * (pLo + pHi), -1f, 1f);
                stereoWidth = MathEx.Clamp01(Math.Min(stereoWidth, Math.Max(0.15f, (pHi - pLo) * 0.55f)));
            }
            else if (tr.AzimuthRangeDeg != null && tr.AzimuthRangeDeg.Length >= 2)
            {
                float azSpan = Math.Abs(tr.AzimuthRangeDeg[1] - tr.AzimuthRangeDeg[0]);
                stereoWidth = MathEx.Clamp01(Math.Min(stereoWidth, MathEx.Clamp01(azSpan / 180.0f)));
                float midAzRad = 0.5f * (tr.AzimuthRangeDeg[0] + tr.AzimuthRangeDeg[1]) * (float)(Math.PI / 180.0);
                if (azSpan < 300f)
                    centerPan = MathEx.Clamp((float)Math.Sin(midAzRad), -1f, 1f);
            }

            float corr = MathEx.Clamp01(1.0f - stereoWidth);
            float wCommon = (float)Math.Sqrt(corr);
            float wDiff = (float)Math.Sqrt(1.0 - corr);

            double[] reL = new double[fftSize];
            double[] imL = new double[fftSize];
            double[] reR = outChannels == 2 ? new double[fftSize] : null;
            double[] imR = outChannels == 2 ? new double[fftSize] : null;

            for (int pos = 0; pos + fftSize <= olaFrames; pos += hopSize)
            {
                for (int i = 0; i < fftSize; i++)
                {
                    float g0 = rng.NextGaussian();
                    if (outChannels == 2)
                    {
                        float g1 = rng.NextGaussian();
                        float g2 = rng.NextGaussian();
                        float nL = wCommon * g0 + wDiff * g1;
                        float nR = wCommon * g0 + wDiff * g2;
                        reL[i] = nL * olaWin[i];
                        imL[i] = 0.0;
                        reR[i] = nR * olaWin[i];
                        imR[i] = 0.0;
                    }
                    else
                    {
                        reL[i] = g0 * olaWin[i];
                        imL[i] = 0.0;
                    }
                }

                ShapeFrameWithSpectrum(reL, imL, magGain, fftSize);
                for (int i = 0; i < fftSize; i++)
                    bedL[pos + i] += (float)reL[i] * olaWin[i];

                if (outChannels == 2)
                {
                    ShapeFrameWithSpectrum(reR, imR, magGain, fftSize);
                    for (int i = 0; i < fftSize; i++)
                        bedR[pos + i] += (float)reR[i] * olaWin[i];
                }
            }

            // 5. RMS 正規化・距離減衰・ユーザー GainDbRange・自然な緩やか変調・フェード・空間出力加算
            int offset = fftSize / 2;
            double rawSq = 0.0;
            for (int f = 0; f < bedFrames; f++)
            {
                float l = bedL[offset + f];
                if (outChannels == 2)
                {
                    float r = bedR[offset + f];
                    rawSq += 0.5 * ((double)l * l + (double)r * r);
                }
                else
                {
                    rawSq += (double)l * l;
                }
            }
            float rawRms = (float)Math.Sqrt(rawSq / Math.Max(1, bedFrames));
            if (rawRms < 1e-8f) return null;

            float avgSrcRms = sourceRmsCount > 0 ? (float)(sourceRmsSum / sourceRmsCount) : 0.05f;
            float baseTargetRms = MathEx.Clamp(avgSrcRms * 0.65f, 0.004f, 0.22f);
            float userGainDb = 0f;
            if (tr.GainDbRange != null && tr.GainDbRange.Length >= 1)
            {
                userGainDb = tr.GainDbRange.Length >= 2
                    ? 0.5f * (tr.GainDbRange[0] + tr.GainDbRange[1])
                    : tr.GainDbRange[0];
            }
            float distAttenLin = hasDist ? (float)Math.Sqrt(Math.Max(1e-4, meanDistAttenSqSum)) : 1.0f;
            float effectiveGainDb = userGainDb + MathEx.LinearToDb(distAttenLin);
            float scale = (baseTargetRms / rawRms) * MathEx.DbToLinear(effectiveGainDb);

            float modHz = Math.Max(0f, tr.ModulationHz);
            float modDepth = MathEx.Clamp(tr.ModulationDepth, 0f, 0.85f);
            double modPhase1 = rng.NextFloat() * 2.0 * Math.PI;
            double modPhase2 = rng.NextFloat() * 2.0 * Math.PI;

            int fadeInFrames = Math.Min(bedFrames / 2, Math.Max(1, (int)Math.Round(Math.Max(0.015f, tr.FadeInSec) * sr)));
            int fadeOutFrames = Math.Min(bedFrames / 2, Math.Max(1, (int)Math.Round(Math.Max(0.025f, tr.FadeOutSec) * sr)));

            float panAngle = (centerPan + 1.0f) * 0.25f * (float)Math.PI;
            float gL = (float)Math.Cos(panAngle) * 1.4142135f;
            float gR = (float)Math.Sin(panAngle) * 1.4142135f;

            float rvSend = tr.ReverbSend.HasValue
                ? MathEx.Clamp(MathEx.Sanitize(tr.ReverbSend.Value, 0.55f), 0f, 4.0f)
                : MathEx.Clamp(meanDistM / (meanDistM + Math.Max(0.25f, criticalDistanceM)) * 1.25f, 0.25f, 1.5f);
            bool sendReverb = outChannels == 2 && reverbSendBuf != null && rvSend > 1e-4f;

            float peakLin = 0f;
            for (int f = 0; f < bedFrames; f++)
            {
                float env = 1.0f;
                if (f < fadeInFrames)
                {
                    float u = (float)f / fadeInFrames;
                    env *= 0.5f * (1.0f - (float)Math.Cos(Math.PI * u));
                }
                int rem = bedFrames - 1 - f;
                if (rem < fadeOutFrames)
                {
                    float u = (float)rem / fadeOutFrames;
                    env *= 0.5f * (1.0f - (float)Math.Cos(Math.PI * u));
                }

                if (modHz > 0.001f && modDepth > 0.001f)
                {
                    double t = (double)f / sr;
                    double m = 0.65 * Math.Sin(2.0 * Math.PI * modHz * t + modPhase1)
                             + 0.35 * Math.Sin(2.0 * Math.PI * (modHz * 0.618034) * t + modPhase2);
                    env *= (float)(1.0 + modDepth * 0.5 * m);
                }

                int dst = startFrame + f;
                if (outChannels == 1)
                {
                    float v = bedL[offset + f] * scale * env;
                    mixBuf[dst] += v;
                    float a = Math.Abs(v);
                    if (a > peakLin) peakLin = a;
                }
                else
                {
                    float vL = bedL[offset + f] * scale * env * gL;
                    float vR = bedR[offset + f] * scale * env * gR;
                    mixBuf[dst * 2] += vL;
                    mixBuf[dst * 2 + 1] += vR;
                    if (sendReverb)
                    {
                        reverbSendBuf[dst * 2] += vL * rvSend;
                        reverbSendBuf[dst * 2 + 1] += vR * rvSend;
                    }
                    float a = Math.Max(Math.Abs(vL), Math.Abs(vR));
                    if (a > peakLin) peakLin = a;
                }
            }

            return new TimelinePlacedEventRecord
            {
                EventId = $"{trackId}_dense_bed",
                TrackId = trackId,
                SourceId = sources[0].SourceId,
                SourcePath = sources[0].SourcePath,
                StartTimeSec = startSec,
                DurationSec = (float)bedFrames / sr,
                GainDb = effectiveGainDb,
                PitchScale = 0.5f * (pMin + pMax),
                Pan = centerPan,
                PeakLinear = peakLin
            };
        }

        private static float[] ExtractMonoAtRate(TimelineSourceData src, int targetSr)
        {
            int frames = src.Samples.Length / src.Channels;
            float[] mono = new float[frames];
            if (src.Channels == 1)
            {
                Array.Copy(src.Samples, mono, frames);
            }
            else
            {
                for (int f = 0; f < frames; f++)
                    mono[f] = 0.5f * (src.Samples[f * 2] + src.Samples[f * 2 + 1]);
            }
            if (src.SampleRate != targetSr)
                mono = AudioProcessor.ResamplePitchSpeed(mono, 1, src.SampleRate, (float)src.SampleRate / targetSr);
            return mono;
        }

        private static void ShapeFrameWithSpectrum(double[] re, double[] im, double[] magGain, int fftSize)
        {
            FftInPlace(re, im, fftSize, false);
            int half = fftSize / 2;
            re[0] = 0.0;
            im[0] = 0.0;
            for (int k = 1; k < half; k++)
            {
                double g = magGain[k];
                re[k] *= g;
                im[k] *= g;
                re[fftSize - k] = re[k];
                im[fftSize - k] = -im[k];
            }
            re[half] *= magGain[half];
            im[half] = 0.0;
            FftInPlace(re, im, fftSize, true);
        }

        private static void FftInPlace(double[] re, double[] im, int n, bool inverse)
        {
            int j = 0;
            for (int i = 1; i < n; i++)
            {
                int bit = n >> 1;
                while ((j & bit) != 0)
                {
                    j ^= bit;
                    bit >>= 1;
                }
                j ^= bit;
                if (i < j)
                {
                    double tr = re[i]; re[i] = re[j]; re[j] = tr;
                    double ti = im[i]; im[i] = im[j]; im[j] = ti;
                }
            }

            double sign = inverse ? 1.0 : -1.0;
            for (int len = 2; len <= n; len <<= 1)
            {
                double ang = sign * 2.0 * Math.PI / len;
                double wLenRe = Math.Cos(ang);
                double wLenIm = Math.Sin(ang);
                int half = len >> 1;
                for (int i = 0; i < n; i += len)
                {
                    double wRe = 1.0, wIm = 0.0;
                    for (int k = 0; k < half; k++)
                    {
                        double uRe = re[i + k], uIm = im[i + k];
                        double vRe = re[i + k + half] * wRe - im[i + k + half] * wIm;
                        double vIm = re[i + k + half] * wIm + im[i + k + half] * wRe;
                        re[i + k] = uRe + vRe;
                        im[i + k] = uIm + vIm;
                        re[i + k + half] = uRe - vRe;
                        im[i + k + half] = uIm - vIm;
                        double nextRe = wRe * wLenRe - wIm * wLenIm;
                        wIm = wRe * wLenIm + wIm * wLenRe;
                        wRe = nextRe;
                    }
                }
            }

            if (inverse)
            {
                double invN = 1.0 / n;
                for (int i = 0; i < n; i++)
                {
                    re[i] *= invN;
                    im[i] *= invN;
                }
            }
        }
    }
}
