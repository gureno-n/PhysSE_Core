using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace PhysSE.Core
{
    /// <summary>
    /// ゲームの物理エンジン（Unity Rigidbody / Unreal Chaos 等）から渡されるリアルタイム物理量。
    /// 構造体（値型）のため毎フレーム・毎衝突の受け渡しでヒープ確保が発生しない。
    /// </summary>
    [Serializable]
    public struct PhysicsModulation
    {
        /// <summary>衝突相対速度 [m/s]。基準値より速いほど大音量・高域強調・ドライブ増。</summary>
        public float ImpactSpeedMs;
        /// <summary>物体の代表サイズ [m]。大きいほど低ピッチ・長い減衰、小さいほど高ピッチ。</summary>
        public float ObjectSizeM;
        /// <summary>接触力・法線荷重 [N]（0 以下の場合は速度から自動推定）。</summary>
        public float ContactForceN;
        /// <summary>擦れ・スライド速度 [m/s]（0 以下の場合は TempoScale へ非適用）。</summary>
        public float SlideSpeedMs;
        /// <summary>連打時のロボット感（マシンガン効果）を防ぐバリエーション番号・シード差分。</summary>
        public int VariationIndex;

        /// <summary>レシピ設計時の基準速度 [m/s]（既定 3.0 m/s）。</summary>
        public float ReferenceSpeedMs;
        /// <summary>レシピ設計時の基準サイズ [m]（既定 0.25 m）。</summary>
        public float ReferenceSizeM;
        /// <summary>Unity 等の 3D 空間音響 (AudioSource SpatialBlend=1) 用にドライ・モノラル出力を強制するか。</summary>
        public bool ForceDryMono;

        public static PhysicsModulation CreateDefault(float impactSpeedMs = 3.0f, float objectSizeM = 0.25f, int variationIndex = 0)
        {
            return new PhysicsModulation
            {
                ImpactSpeedMs = impactSpeedMs,
                ObjectSizeM = objectSizeM,
                ContactForceN = 0f,
                SlideSpeedMs = 0f,
                VariationIndex = variationIndex,
                ReferenceSpeedMs = 3.0f,
                ReferenceSizeM = 0.25f,
                ForceDryMono = true
            };
        }
    }

    /// <summary>
    /// キャッシュ済み、またはオンデマンド合成されたランタイム再生用 PCM バッファ。
    /// </summary>
    public sealed class CachedAtomicAudio
    {
        public string CacheKey { get; }
        public float[] Samples { get; }
        public int Channels { get; }
        public int SampleRate { get; }
        public float DurationSec => SampleRate > 0 && Channels > 0 ? (float)(Samples.Length / Channels) / SampleRate : 0f;
        public int ByteSize => Samples != null ? Samples.Length * sizeof(float) : 0;
        public bool WasCacheHit { get; internal set; }
        public double SynthTimeMs { get; internal set; }

        public CachedAtomicAudio(string cacheKey, float[] samples, int channels, int sampleRate, bool wasCacheHit, double synthTimeMs)
        {
            CacheKey = cacheKey;
            Samples = samples ?? Array.Empty<float>();
            Channels = channels;
            SampleRate = sampleRate;
            WasCacheHit = wasCacheHit;
            SynthTimeMs = synthTimeMs;
        }
    }

    /// <summary>
    /// <see cref="PhysicsModulation"/> を <see cref="AtomicRecipe"/> の音響パラメータへ物理則ベースで写像する。
    /// </summary>
    public static class AtomicRecipeModulator
    {
        /// <summary>
        /// ベースレシピを複製し、衝突速度・サイズ・接触力・スライド速度・バリエーションを反映したレシピを返す。
        /// </summary>
        public static AtomicRecipe Apply(AtomicRecipe baseRecipe, in PhysicsModulation phys)
        {
            if (baseRecipe == null) throw new ArgumentNullException(nameof(baseRecipe));

            AtomicRecipe r = baseRecipe.Clone();

            float refSpeed = phys.ReferenceSpeedMs > 0.05f ? phys.ReferenceSpeedMs : 3.0f;
            float refSize = phys.ReferenceSizeM > 0.005f ? phys.ReferenceSizeM : 0.25f;

            float speed = MathEx.Clamp(MathEx.Sanitize(phys.ImpactSpeedMs, refSpeed), 0.05f, 60.0f);
            float size = MathEx.Clamp(MathEx.Sanitize(phys.ObjectSizeM, refSize), 0.01f, 5.0f);

            // 1. 速度連動: 音響エネルギーは速度の ~0.75 乗に比例、高速ほど高域・飽和が増加
            float speedRatio = speed / refSpeed;
            float gainScale = MathEx.Clamp((float)Math.Pow(speedRatio, 0.72), 0.15f, 1.85f);
            float brightnessBoost = MathEx.Clamp((float)Math.Pow(speedRatio, 0.28), 0.65f, 1.65f);
            float driveBoost = MathEx.Clamp((speedRatio - 1.0f) * 0.22f, -0.15f, 0.45f);

            // 2. サイズ連動: 固有振動数は代表寸法の -0.65 乗に比例（大きいほど低く、減衰が長い）
            float sizePitch = MathEx.Clamp((float)Math.Pow(refSize / size, 0.65), 0.35f, 2.8f);
            float decayScale = MathEx.Clamp((float)Math.Pow(size / refSize, 0.35), 0.55f, 2.0f);

            // 3. 接触力（任意）: 強い荷重ほど摩擦の粗さ・ドライブが乗る
            float forceBonus = 0f;
            if (phys.ContactForceN > 0.1f)
            {
                forceBonus = MathEx.Clamp((float)Math.Log10(1.0 + phys.ContactForceN * 0.05) * 0.25f, 0f, 0.45f);
            }

            // 4. スライド速度（任意）: テンポと粒子発生レートを連動
            float tempoMul = 1.0f;
            if (phys.SlideSpeedMs > 0.05f)
            {
                tempoMul = MathEx.Clamp(phys.SlideSpeedMs / Math.Max(0.5f, refSpeed * 0.5f), 0.45f, 2.5f);
            }

            // 5. バリエーション番号で決定論的にシードと微小ピッチ揺らぎを付与
            int varIdx = phys.VariationIndex;
            r.Seed = unchecked(baseRecipe.Seed + varIdx * 7919);
            float microPitch = varIdx == 0 ? 1.0f : (1.0f + (((unchecked(varIdx * 2654435761u) >> 24) / 255.0f) - 0.5f) * 0.08f);

            r.PitchScale = MathEx.Clamp(baseRecipe.PitchScale * sizePitch * microPitch, 0.25f, 4.0f);
            r.TempoScale = MathEx.Clamp(baseRecipe.TempoScale * tempoMul, 0.25f, 4.0f);

            if (phys.ForceDryMono)
            {
                r.Channels = 1;
                r.ReverbMix = 0f;
            }

            // AutoNormalize は物理強弱（弱い衝突は小さく、強い衝突は大きく）を潰さないよう
            // ベースレシピの TargetPeakDb を速度ゲインに応じて相対調整する
            if (r.AutoNormalize)
            {
                float deltaDb = MathEx.LinearToDb(gainScale);
                r.TargetPeakDb = MathEx.Clamp(baseRecipe.TargetPeakDb + MathEx.Clamp(deltaDb, -18f, 0f), -24f, -0.5f);
            }

            if (r.Layers != null)
            {
                for (int i = 0; i < r.Layers.Count; i++)
                {
                    var layer = r.Layers[i];
                    if (layer == null) continue;

                    if (!r.AutoNormalize)
                        layer.Gain = MathEx.Clamp(layer.Gain * gainScale, 0f, 3.0f);

                    layer.Drive = MathEx.Clamp01(layer.Drive + driveBoost + forceBonus * 0.5f);

                    switch (layer.Kind)
                    {
                        case AtomicPrimitiveKind.HardClick:
                            if (layer.FreqStartHz > 0f)
                                layer.FreqStartHz = MathEx.Clamp(layer.FreqStartHz * brightnessBoost, 80f, 18000f);
                            break;
                        case AtomicPrimitiveKind.ModalBody:
                            if (layer.DecayMs > 0f)
                                layer.DecayMs = MathEx.Clamp(layer.DecayMs * decayScale, 6f, 4000f);
                            if (layer.Roughness >= 0f)
                                layer.Roughness = MathEx.Clamp01(layer.Roughness + Math.Max(0f, speedRatio - 1.0f) * 0.15f);
                            break;
                        case AtomicPrimitiveKind.FrictionSlide:
                            if (layer.Roughness >= 0f)
                                layer.Roughness = MathEx.Clamp01(layer.Roughness + forceBonus);
                            break;
                        case AtomicPrimitiveKind.ShockPulse:
                            if (layer.DecayMs > 0f)
                                layer.DecayMs = MathEx.Clamp(layer.DecayMs * decayScale, 8f, 2000f);
                            break;
                        case AtomicPrimitiveKind.MaterialImpact:
                            if (layer.SpeedMs > 0f)
                                layer.SpeedMs = MathEx.Clamp(layer.SpeedMs * speedRatio, 0.1f, 80f);
                            break;
                        case AtomicPrimitiveKind.MaterialFriction:
                            if (layer.SpeedMs > 0f)
                                layer.SpeedMs = MathEx.Clamp(layer.SpeedMs * tempoMul, 0.05f, 20f);
                            if (layer.Roughness >= 0f)
                                layer.Roughness = MathEx.Clamp01(layer.Roughness + forceBonus);
                            break;
                        case AtomicPrimitiveKind.MechLatch:
                            if (layer.FreqStartHz > 0f)
                                layer.FreqStartHz = MathEx.Clamp(layer.FreqStartHz * brightnessBoost, 400f, 16000f);
                            break;
                        case AtomicPrimitiveKind.RailSlide:
                            if (layer.Roughness >= 0f)
                                layer.Roughness = MathEx.Clamp01(layer.Roughness + forceBonus * 0.6f);
                            break;
                        case AtomicPrimitiveKind.RatchetTrain:
                            if (layer.RateStartHz > 0f)
                                layer.RateStartHz = MathEx.Clamp(layer.RateStartHz * tempoMul, 2f, AtomicRecipeSynthesizer.RatchetMaxRateHz);
                            if (layer.RateEndHz > 0.1f)
                                layer.RateEndHz = MathEx.Clamp(layer.RateEndHz * tempoMul, 2f, AtomicRecipeSynthesizer.RatchetMaxRateHz);
                            break;
                        case AtomicPrimitiveKind.CoilSpring:
                            if (layer.DecayMs > 0f)
                                layer.DecayMs = MathEx.Clamp(layer.DecayMs * decayScale, 30f, 3000f);
                            break;
                        case AtomicPrimitiveKind.RotorHousing:
                            if (layer.FreqStartHz > 0f)
                                layer.FreqStartHz = MathEx.Clamp(layer.FreqStartHz * tempoMul, 8f, 4000f);
                            if (layer.FreqEndHz > 0.1f)
                                layer.FreqEndHz = MathEx.Clamp(layer.FreqEndHz * tempoMul, 8f, 4000f);
                            break;
                    }
                }
            }

            return r;
        }
    }

    /// <summary>
    /// 2 階層ランタイムキャッシュ（Tier 1: レシピ辞書 / Tier 2: 量子化 PCM LRU キャッシュ）。
    /// - LLM が生成したレシピを ID 登録しておけば、ゲーム実行中の LLM 再呼び出しはゼロ。
    /// - 速度・サイズを量子化バケット化することで、ヒット時は 0.01ms 未満・ミス時も数 ms で再生可能。
    /// - lock 保護済みのため、Unity のバックグラウンドワーカースレッドからのプリウォームにも対応。
    /// </summary>
    public sealed class AtomicRecipeCache
    {
        private readonly object _sync = new object();
        private readonly Dictionary<string, AtomicRecipe> _recipes = new Dictionary<string, AtomicRecipe>(StringComparer.Ordinal);
        private readonly Dictionary<string, long> _recipeGenerations = new Dictionary<string, long>(StringComparer.Ordinal);
        private readonly Dictionary<string, LinkedListNode<CacheEntry>> _pcmMap = new Dictionary<string, LinkedListNode<CacheEntry>>(StringComparer.Ordinal);
        private readonly LinkedList<CacheEntry> _lruList = new LinkedList<CacheEntry>();
        private long _nextGeneration;

        private readonly long _maxPcmBytes;
        private long _currentPcmBytes;

        public int RecipeCount { get { lock (_sync) return _recipes.Count; } }
        public int CachedClipCount { get { lock (_sync) return _pcmMap.Count; } }
        public long CurrentPcmBytes { get { lock (_sync) return _currentPcmBytes; } }
        public long MaxPcmBytes => _maxPcmBytes;

        private sealed class CacheEntry
        {
            public string Key;
            public CachedAtomicAudio Audio;
        }

        public AtomicRecipeCache(int maxPcmMegabytes = 16)
        {
            _maxPcmBytes = Math.Max(1, maxPcmMegabytes) * 1024L * 1024L;
        }

        /// <summary>LLM 等が生成したレシピを登録（同名 ID は上書きし関連 PCM を破棄）。</summary>
        public void RegisterRecipe(string recipeId, AtomicRecipe recipe)
        {
            if (string.IsNullOrWhiteSpace(recipeId)) throw new ArgumentException("recipeId is required.", nameof(recipeId));
            if (recipe == null) throw new ArgumentNullException(nameof(recipe));

            lock (_sync)
            {
                _recipes[recipeId] = recipe.Clone();
                _recipeGenerations[recipeId] = ++_nextGeneration;
                InvalidatePcmByPrefixLocked(recipeId + "|");
            }
        }

        public bool TryGetRecipe(string recipeId, out AtomicRecipe recipe)
        {
            lock (_sync)
            {
                if (_recipes.TryGetValue(recipeId, out var found))
                {
                    recipe = found.Clone();
                    return true;
                }
                recipe = null;
                return false;
            }
        }

        /// <summary>
        /// 物理量に応じてキャッシュ取得または即時合成を行う。
        /// <paramref name="bypassPcmCache"/> が false の場合、速度・サイズを量子化して LRU キャッシュを共有する。
        /// </summary>
        public CachedAtomicAudio GetOrSynthesize(
            string recipeId,
            in PhysicsModulation phys,
            int variantPoolSize = 3,
            bool bypassPcmCache = false)
        {
            AtomicRecipe baseRecipe;
            long generation;
            lock (_sync)
            {
                if (!_recipes.TryGetValue(recipeId, out baseRecipe))
                    throw new KeyNotFoundException($"AtomicRecipe '{recipeId}' is not registered.");
                generation = _recipeGenerations.TryGetValue(recipeId, out long g) ? g : 0L;
            }

            PhysicsModulation effectivePhys = phys;
            int safePool = Math.Max(1, variantPoolSize);
            int wrappedVar = ((phys.VariationIndex % safePool) + safePool) % safePool;
            effectivePhys.VariationIndex = wrappedVar;

            // キャッシュキーと完全に一致する量子化代表値で合成し、呼び出し順依存を排除する
            PhysicsModulation quantizedPhys = bypassPcmCache ? effectivePhys : QuantizeModulation(effectivePhys);
            string key = BuildBucketKey(recipeId, generation, quantizedPhys);

            if (!bypassPcmCache)
            {
                lock (_sync)
                {
                    if (_pcmMap.TryGetValue(key, out var node))
                    {
                        _lruList.Remove(node);
                        _lruList.AddFirst(node);
                        var cached = node.Value.Audio;
                        float[] safeCopy = CloneSamples(cached.Samples);
                        return new CachedAtomicAudio(cached.CacheKey, safeCopy, cached.Channels, cached.SampleRate, wasCacheHit: true, synthTimeMs: 0.0);
                    }
                }
            }

            // キャッシュミス時はロック外で合成（他スレッドの読み取りをブロックしない）
            var sw = Stopwatch.StartNew();
            AtomicRecipe modulated = AtomicRecipeModulator.Apply(baseRecipe, quantizedPhys);
            RenderResult rendered = PhysSEEngine.RenderRecipe(modulated);
            sw.Stop();

            var cachedEntry = new CachedAtomicAudio(
                key,
                rendered.Samples,
                rendered.Channels,
                rendered.SampleRate,
                wasCacheHit: false,
                synthTimeMs: sw.Elapsed.TotalMilliseconds);

            if (!bypassPcmCache && cachedEntry.ByteSize <= _maxPcmBytes)
            {
                lock (_sync)
                {
                    // ロック外合成中に同じ ID が再登録されていた場合は旧世代の PCM を格納しない
                    if (_recipeGenerations.TryGetValue(recipeId, out long latestGen) && latestGen == generation)
                    {
                        InsertOrUpdateLruLocked(key, cachedEntry);
                    }
                }
            }

            // 呼び出し側の改変からキャッシュ本体を保護するためコピーを返す
            return new CachedAtomicAudio(
                key,
                bypassPcmCache ? rendered.Samples : CloneSamples(rendered.Samples),
                rendered.Channels,
                rendered.SampleRate,
                wasCacheHit: false,
                synthTimeMs: sw.Elapsed.TotalMilliseconds);
        }

        /// <summary>
        /// アイテム生成直後にバックグラウンドスレッドで 3 速度帯 × N バリエーションを先行合成する。
        /// 完了後、ゲーム中の衝突再生はすべて 0.01ms 未満のキャッシュヒットになる。
        /// </summary>
        public int PrewarmBuckets(string recipeId, float objectSizeM = 0.25f, int variantsPerTier = 2, bool forceDryMono = true)
        {
            float[] speedTiers = { 1.0f, 3.5f, 9.0f };
            int count = 0;
            int safeVars = MathEx.Clamp(variantsPerTier, 1, 6);

            for (int s = 0; s < speedTiers.Length; s++)
            {
                for (int v = 0; v < safeVars; v++)
                {
                    var phys = PhysicsModulation.CreateDefault(speedTiers[s], objectSizeM, v);
                    phys.ForceDryMono = forceDryMono;
                    GetOrSynthesize(recipeId, phys, variantPoolSize: safeVars, bypassPcmCache: false);
                    count++;
                }
            }
            return count;
        }

        public void ClearPcmCache()
        {
            lock (_sync)
            {
                _pcmMap.Clear();
                _lruList.Clear();
                _currentPcmBytes = 0;
            }
        }

        private static float[] CloneSamples(float[] src)
        {
            if (src == null || src.Length == 0) return Array.Empty<float>();
            float[] dst = new float[src.Length];
            Array.Copy(src, dst, src.Length);
            return dst;
        }

        private static int QuantizeSpeedBucket(float speedMs) =>
            speedMs < 1.5f ? 0 : (speedMs < 4.5f ? 1 : (speedMs < 10.0f ? 2 : 3));

        private static float SpeedBucketRep(int b) =>
            b == 0 ? 0.9f : (b == 1 ? 3.0f : (b == 2 ? 7.0f : 14.0f));

        private static int QuantizeSizeBucket(float sizeM) =>
            sizeM < 0.10f ? 0 : (sizeM < 0.35f ? 1 : (sizeM < 1.0f ? 2 : 3));

        private static float SizeBucketRep(int b) =>
            b == 0 ? 0.06f : (b == 1 ? 0.22f : (b == 2 ? 0.65f : 1.50f));

        private static int QuantizeForceBucket(float forceN) =>
            forceN < 1.0f ? 0 : (forceN < 8.0f ? 1 : (forceN < 25.0f ? 2 : 3));

        private static float ForceBucketRep(int b) =>
            b == 0 ? 0.0f : (b == 1 ? 4.0f : (b == 2 ? 15.0f : 40.0f));

        private static int QuantizeSlideBucket(float slideMs) =>
            slideMs < 0.05f ? 0 : (slideMs < 0.6f ? 1 : (slideMs < 2.0f ? 2 : 3));

        private static float SlideBucketRep(int b) =>
            b == 0 ? 0.0f : (b == 1 ? 0.3f : (b == 2 ? 1.2f : 3.5f));

        private static float QuantizeRefValue(float v, float fallback)
        {
            float safe = MathEx.Sanitize(v, fallback);
            if (safe <= 1e-4f) safe = fallback;
            return (float)Math.Round(safe * 10.0f) * 0.1f;
        }

        private static PhysicsModulation QuantizeModulation(in PhysicsModulation p)
        {
            return new PhysicsModulation
            {
                ImpactSpeedMs = SpeedBucketRep(QuantizeSpeedBucket(MathEx.Sanitize(p.ImpactSpeedMs, 3.0f))),
                ObjectSizeM = SizeBucketRep(QuantizeSizeBucket(MathEx.Sanitize(p.ObjectSizeM, 0.25f))),
                ContactForceN = ForceBucketRep(QuantizeForceBucket(MathEx.Sanitize(p.ContactForceN, 0f))),
                SlideSpeedMs = SlideBucketRep(QuantizeSlideBucket(MathEx.Sanitize(p.SlideSpeedMs, 0f))),
                ReferenceSpeedMs = QuantizeRefValue(p.ReferenceSpeedMs, 3.5f),
                ReferenceSizeM = QuantizeRefValue(p.ReferenceSizeM, 0.25f),
                VariationIndex = p.VariationIndex,
                ForceDryMono = p.ForceDryMono
            };
        }

        private static string BuildBucketKey(string recipeId, long generation, in PhysicsModulation p)
        {
            int speedBucket = QuantizeSpeedBucket(p.ImpactSpeedMs);
            int sizeBucket = QuantizeSizeBucket(p.ObjectSizeM);
            int forceBucket = QuantizeForceBucket(p.ContactForceN);
            int slideBucket = QuantizeSlideBucket(p.SlideSpeedMs);
            int refSpdTenths = (int)Math.Round(QuantizeRefValue(p.ReferenceSpeedMs, 3.5f) * 10.0f);
            int refSizeTenths = (int)Math.Round(QuantizeRefValue(p.ReferenceSizeM, 0.25f) * 10.0f);
            int dryFlag = p.ForceDryMono ? 1 : 0;
            return $"{recipeId}|g{generation}|s{speedBucket}|z{sizeBucket}|f{forceBucket}|sl{slideBucket}|rs{refSpdTenths}|rz{refSizeTenths}|d{dryFlag}|v{p.VariationIndex}";
        }

        private void InsertOrUpdateLruLocked(string key, CachedAtomicAudio audio)
        {
            if (_pcmMap.TryGetValue(key, out var existing))
            {
                _currentPcmBytes -= existing.Value.Audio.ByteSize;
                _lruList.Remove(existing);
                _pcmMap.Remove(key);
            }

            while (_currentPcmBytes + audio.ByteSize > _maxPcmBytes && _lruList.Last != null)
            {
                var tail = _lruList.Last;
                _currentPcmBytes -= tail.Value.Audio.ByteSize;
                _pcmMap.Remove(tail.Value.Key);
                _lruList.RemoveLast();
            }

            var node = new LinkedListNode<CacheEntry>(new CacheEntry { Key = key, Audio = audio });
            _lruList.AddFirst(node);
            _pcmMap[key] = node;
            _currentPcmBytes += audio.ByteSize;
        }

        private void InvalidatePcmByPrefixLocked(string prefix)
        {
            var node = _lruList.First;
            while (node != null)
            {
                var next = node.Next;
                if (node.Value.Key.StartsWith(prefix, StringComparison.Ordinal))
                {
                    _currentPcmBytes -= node.Value.Audio.ByteSize;
                    _pcmMap.Remove(node.Value.Key);
                    _lruList.Remove(node);
                }
                node = next;
            }
        }
    }
}
