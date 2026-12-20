using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace PhysSE.Core
{
    /// <summary>
    /// 機構物理現象モデル (MechanismSynthesizer)。
    /// 実録音（木製ドア＋円筒錠・ドア閉鎖）の物理・スペクトル解析に基づき、
    /// デジタル感の原因だった「長い正弦波モードの鳴り」を排し、
    /// - 0.8〜1.8 ms でスパッと減衰する超急峻な広帯域ハードクリック（4k〜12kHz の硬質エッジ）
    /// - 金属筐体・木製ドア・銃フレームに伝わる過減衰低中域ボディ（60〜260Hz、減衰 18〜65ms）
    /// - 実銃コッキングの 40ms 引き側摺動 → 40ms 解放前進閉鎖の 2 段衝撃構造
    /// を合成する。
    /// </summary>
    public static class MechanismSynthesizer
    {
        private const float DenormalGuard = 1e-24f;

        /// <summary>
        /// 鍵・円筒錠解錠の機構音（一瞬の硬質ラッチ解除「カチッ・ガチャン」＋ドア板への低域伝達）。
        /// </summary>
        public static void SynthesizeKeyUnlock(
            float[] buffer,
            int sr,
            float tempo,
            float force,
            float tightness,
            float resSup,
            int seed)
        {
            if (buffer == null || buffer.Length == 0) return;

            int n = buffer.Length;
            float safeTempo = MathEx.Clamp(MathEx.Sanitize(tempo, 1.0f), 0.35f, 3.0f);
            float safeForce = MathEx.Clamp(MathEx.Sanitize(force, 1.0f), 0.2f, 2.2f);
            float safeTight = MathEx.Clamp01(MathEx.Sanitize(tightness, 0.55f));
            float safeSup = MathEx.Clamp01(MathEx.Sanitize(resSup, 0f));

            var rng = new DeterministicRng(seed ^ 0x3A19F041);

            // 1. 鍵を回す極短金属擦れ（32ms、高域金属質感中心）
            AddHardSlideBurst(buffer, sr, 0.015f / safeTempo, 0.032f / safeTempo,
                lowHz: 2000f, highHz: 8500f, amp: 0.62f * safeForce, rng);

            // 2. カム乗り越えの鋭い「カ」（0.9ms 超硬質クリック）
            AddBroadbandHardClick(buffer, sr, 0.044f / safeTempo,
                centerHz: 4200f, decayMs: 0.90f, metalBodyHz: 1950f, metalMix: 0.22f * (1f - safeSup * 0.4f),
                amp: 0.95f * safeForce, rng);

            // 3. バネ解放によるシリンダー＆ボルト解除の「チャッ！」（主衝撃 + 4.5ms バウンス）
            float tBolt = 0.092f / safeTempo;
            AddBroadbandHardClick(buffer, sr, tBolt,
                centerHz: 4800f, decayMs: 1.05f, metalBodyHz: 1380f, metalMix: 0.26f * (1f - safeSup * 0.4f),
                amp: 1.55f * safeForce, rng);

            AddBroadbandHardClick(buffer, sr, tBolt + 0.0045f / safeTempo,
                centerHz: 5800f, decayMs: 0.85f, metalBodyHz: 2450f, metalMix: 0.20f * (1f - safeSup * 0.4f),
                amp: 1.05f * safeForce, rng);

            // ドア板への低域伝達はごく軽く（0.14）抑え、「ドア閉め」ではなく「鍵の解除」が主役になるようにする
            AddStructuralBodyThud(buffer, sr, tBolt + 0.002f,
                lowHz: 145f, midHz: 290f, decaySec: MathEx.Lerp(0.028f, 0.018f, safeTight),
                amp: 0.14f * safeForce, rng);

            // 4. 24ms 後の戻りバネ小クリック（チッ）
            AddBroadbandHardClick(buffer, sr, tBolt + 0.024f / safeTempo,
                centerHz: 4500f, decayMs: 0.75f, metalBodyHz: 2150f, metalMix: 0.15f,
                amp: 0.52f * safeForce, rng);

            ApplyDcAndFade(buffer, sr, n);
        }

        /// <summary>
        /// 銃のスライドコッキング機構音（約 40ms 引き側摺動＋硬質ストップ → バネ解放による約 40ms 前進閉鎖）。
        /// </summary>
        public static void SynthesizeGunCocking(
            float[] buffer,
            int sr,
            float tempo,
            float force,
            float tightness,
            float resSup,
            int seed)
        {
            if (buffer == null || buffer.Length == 0) return;

            int n = buffer.Length;
            float safeTempo = MathEx.Clamp(MathEx.Sanitize(tempo, 1.0f), 0.35f, 3.0f);
            float safeForce = MathEx.Clamp(MathEx.Sanitize(force, 1.0f), 0.2f, 2.2f);
            float safeTight = MathEx.Clamp01(MathEx.Sanitize(tightness, 0.7f));
            float safeSup = MathEx.Clamp01(MathEx.Sanitize(resSup, 0f));

            var rng = new DeterministicRng(seed ^ 0x61C88647);

            // === Phase 1: 引き側（約 45ms の高速金属レール摺動＋2段引っかかり） ===
            float tPull = 0.015f / safeTempo;
            AddHardSlideBurst(buffer, sr, tPull, 0.045f / safeTempo,
                lowHz: 1600f, highHz: 7800f, amp: 0.72f * safeForce, rng);

            // ハンマー/シアー乗り越えの微小カチッ
            AddBroadbandHardClick(buffer, sr, tPull + 0.022f / safeTempo,
                centerHz: 4800f, decayMs: 0.85f, metalBodyHz: 1950f, metalMix: 0.18f,
                amp: 0.75f * safeForce, rng);

            // 後端ストップ激突（チャキッ！）
            float tRear = tPull + 0.048f / safeTempo;
            AddBroadbandHardClick(buffer, sr, tRear,
                centerHz: 3600f, decayMs: 1.25f, metalBodyHz: 980f, metalMix: 0.24f * (1f - safeSup * 0.4f),
                amp: 1.15f * safeForce, rng);
            AddStructuralBodyThud(buffer, sr, tRear,
                lowHz: 175f, midHz: 360f, decaySec: 0.016f,
                amp: 0.48f * safeForce, rng);

            // === Phase 2: バネ解放・前進閉鎖（約 38ms の高速戻し → 薬室・ロッキングラグ2重硬質衝撃） ===
            float tFwd = tRear + 0.072f / safeTempo;
            AddHardSlideBurst(buffer, sr, tFwd, 0.032f / safeTempo,
                lowHz: 2000f, highHz: 9200f, amp: 0.82f * safeForce, rng);

            float tLock = tFwd + 0.032f / safeTempo;
            // 1段目：スライド＆バレルロッキング激突（「ガ」）
            AddBroadbandHardClick(buffer, sr, tLock,
                centerHz: 3200f, decayMs: 1.45f, metalBodyHz: 720f, metalMix: 0.28f * (1f - safeSup * 0.4f),
                amp: 1.55f * safeForce, rng);
            // 3.5ms 後：ロッキングラグ完全嵌合の2段目（「チャン！」）
            AddBroadbandHardClick(buffer, sr, tLock + 0.0038f / safeTempo,
                centerHz: 5200f, decayMs: 1.10f, metalBodyHz: 1580f, metalMix: 0.22f * (1f - safeSup * 0.4f),
                amp: 1.25f * safeForce, rng);

            // 銃フレーム・バレル全体の重い剛体衝撃（140〜320Hz、18ms でスパッと収束）
            AddStructuralBodyThud(buffer, sr, tLock,
                lowHz: 145f, midHz: 310f, decaySec: MathEx.Lerp(0.022f, 0.014f, safeTight),
                amp: 0.88f * safeForce, rng);

            ApplyDcAndFade(buffer, sr, n);
        }

        /// <summary>
        /// 木製ドア開閉（控えめなラッチ解除 → 軽いドア開閉空気移動 → 実測準拠の「カチッ→60ms後ドンッ！」閉鎖）。
        /// </summary>
        public static void SynthesizeDoorOpenClose(
            float[] buffer,
            int sr,
            float tempo,
            float force,
            float tightness,
            float resSup,
            int seed)
        {
            if (buffer == null || buffer.Length == 0) return;

            int n = buffer.Length;
            float safeTempo = MathEx.Clamp(MathEx.Sanitize(tempo, 1.0f), 0.35f, 3.0f);
            float safeForce = MathEx.Clamp(MathEx.Sanitize(force, 1.0f), 0.2f, 2.2f);
            float safeTight = MathEx.Clamp01(MathEx.Sanitize(tightness, 0.45f));

            var rng = new DeterministicRng(seed ^ 0x517CC1B7);

            // 1. ドアノブ・ラッチ解除（コッキング同様の歯切れ良い極短クリックを控えめ音量で「カ・チャ」）
            AddHardSlideBurst(buffer, sr, 0.022f / safeTempo, 0.022f / safeTempo,
                lowHz: 1800f, highHz: 6800f, amp: 0.18f * safeForce, rng);
            AddBroadbandHardClick(buffer, sr, 0.042f / safeTempo,
                centerHz: 3900f, decayMs: 0.85f, metalBodyHz: 1650f, metalMix: 0.22f,
                amp: 0.42f * safeForce, rng);
            AddBroadbandHardClick(buffer, sr, 0.078f / safeTempo,
                centerHz: 4900f, decayMs: 0.80f, metalBodyHz: 2250f, metalMix: 0.18f,
                amp: 0.34f * safeForce, rng);

            // 2. ドアが開く低い空気移動
            AddAirDisplacement(buffer, sr, 0.14f / safeTempo, 0.42f / safeTempo, 115f, 0.28f * safeForce, rng);

            // 3. 閉じる風圧 → 実測通りの2段閉鎖（ラッチ枠当たり「カチッ」→ 60ms後にドア本体「ドンッ！」）
            float tLatchHit = 0.88f / safeTempo;
            AddAirDisplacement(buffer, sr, tLatchHit - 0.18f / safeTempo, 0.20f / safeTempo, 95f, 0.38f * safeForce, rng);

            // 3a. ラッチが受け金具に当たる歯切れ良い「カチッ」（4ms 先行）
            AddBroadbandHardClick(buffer, sr, tLatchHit,
                centerHz: 3400f, decayMs: 1.0f, metalBodyHz: 1250f, metalMix: 0.22f,
                amp: 0.58f * safeForce, rng);
            AddStructuralBodyThud(buffer, sr, tLatchHit,
                lowHz: 110f, midHz: 240f, decaySec: 0.010f,
                amp: 0.28f * safeForce, rng);

            // 3b. 60ms 後：木製ドア本体の重厚閉鎖（実測 Centroid 110Hz / 60-160Hz 主体 / 減衰 25-65ms）
            float tSlam = tLatchHit + 0.058f / safeTempo;
            AddStructuralBodyThud(buffer, sr, tSlam,
                lowHz: 74f, midHz: 155f, decaySec: MathEx.Lerp(0.048f, 0.028f, safeTight),
                amp: 1.65f * safeForce, rng);
            AddBroadbandHardClick(buffer, sr, tSlam,
                centerHz: 850f, decayMs: 2.2f, metalBodyHz: 320f, metalMix: 0.08f,
                amp: 0.35f * safeForce, rng);

            // ラッチ完全嵌合の小クリック
            AddBroadbandHardClick(buffer, sr, tSlam + 0.035f / safeTempo,
                centerHz: 2200f, decayMs: 1.0f, metalBodyHz: 1050f, metalMix: 0.12f,
                amp: 0.25f * safeForce, rng);

            ApplyDcAndFade(buffer, sr, n);
        }

        /// <summary>
        /// 銃のマガジン交換〜コッキング一連の機構音（キャッチ解除→抜き→挿入ロック→スライドコッキング）。
        /// </summary>
        public static void SynthesizeGunReload(
            float[] buffer,
            int sr,
            float tempo,
            float force,
            float tightness,
            float resSup,
            int seed)
        {
            if (buffer == null || buffer.Length == 0) return;

            int n = buffer.Length;
            float safeTempo = MathEx.Clamp(MathEx.Sanitize(tempo, 1.0f), 0.35f, 3.0f);
            float safeForce = MathEx.Clamp(MathEx.Sanitize(force, 1.0f), 0.2f, 2.2f);
            float safeTight = MathEx.Clamp01(MathEx.Sanitize(tightness, 0.7f));
            float safeSup = MathEx.Clamp01(MathEx.Sanitize(resSup, 0f));

            var rng = new DeterministicRng(seed ^ 0x4E82A19F);

            // 1. マガジンキャッチ押下 → 抜き出し摺動
            AddBroadbandHardClick(buffer, sr, 0.020f / safeTempo,
                centerHz: 4200f, decayMs: 0.9f, metalBodyHz: 1850f, metalMix: 0.18f,
                amp: 0.85f * safeForce, rng);
            AddHardSlideBurst(buffer, sr, 0.055f / safeTempo, 0.110f / safeTempo,
                lowHz: 1100f, highHz: 5200f, amp: 0.55f * safeForce, rng);

            // 2. 新マガジン挿入 → カチッとロック＋フレーム衝撃
            float tInsert = 0.38f / safeTempo;
            AddHardSlideBurst(buffer, sr, tInsert, 0.105f / safeTempo,
                lowHz: 1200f, highHz: 5800f, amp: 0.65f * safeForce, rng);
            float tMagLock = tInsert + 0.105f / safeTempo;
            AddBroadbandHardClick(buffer, sr, tMagLock,
                centerHz: 3400f, decayMs: 1.25f, metalBodyHz: 950f, metalMix: 0.24f * (1f - safeSup * 0.4f),
                amp: 1.35f * safeForce, rng);
            AddStructuralBodyThud(buffer, sr, tMagLock,
                lowHz: 155f, midHz: 320f, decaySec: 0.018f,
                amp: 0.58f * safeForce, rng);

            // 3. スライドコッキング（0.68s 以降）
            float tCockBase = 0.68f / safeTempo;
            int cockOffset = (int)(tCockBase * sr);
            if (cockOffset < n - 32)
            {
                float[] sub = new float[n - cockOffset];
                SynthesizeGunCocking(sub, sr, safeTempo, safeForce, safeTight, safeSup, seed + 77);
                for (int i = 0; i < sub.Length; i++) buffer[cockOffset + i] += sub[i];
            }

            ApplyDcAndFade(buffer, sr, n);
        }

        internal static List<RawStemBuffer> SynthesizeStems(
            CompoundActionKind kind,
            int sr,
            int totalSamples,
            float tempo,
            float force,
            float tightness,
            float resSup,
            int seed)
        {
            var stems = new List<RawStemBuffer>();
            int n = Math.Max(64, totalSamples);
            float safeTempo = MathEx.Clamp(MathEx.Sanitize(tempo, 1.0f), 0.35f, 3.0f);
            float safeForce = MathEx.Clamp(MathEx.Sanitize(force, 1.0f), 0.2f, 2.2f);
            float safeSup = MathEx.Clamp01(MathEx.Sanitize(resSup, 0f));

            void AddPhase(string name, Action<float[]> renderPhase)
            {
                float[] buf = new float[n];
                renderPhase(buf);
                ApplyDcAndFade(buf, sr, n);
                var extracted = StemPackaging.ExtractTrimmedMonoStem(name, buf, sr);
                if (extracted != null) stems.Add(extracted);
            }

            switch (kind)
            {
                case CompoundActionKind.KeyUnlock:
                {
                    float safeTight = MathEx.Clamp01(MathEx.Sanitize(tightness, 0.55f));
                    var rng = new DeterministicRng(seed ^ 0x3A19F041);
                    float tBolt = 0.092f / safeTempo;

                    AddPhase("1. Slide", b => AddHardSlideBurst(b, sr, 0.015f / safeTempo, 0.032f / safeTempo, 2000f, 8500f, 0.62f * safeForce, rng));
                    AddPhase("2. Cam Click", b => AddBroadbandHardClick(b, sr, 0.044f / safeTempo, 4200f, 0.90f, 1950f, 0.22f * (1f - safeSup * 0.4f), 0.95f * safeForce, rng));
                    AddPhase("3. Bolt Release", b =>
                    {
                        AddBroadbandHardClick(b, sr, tBolt, 4800f, 1.05f, 1380f, 0.26f * (1f - safeSup * 0.4f), 1.55f * safeForce, rng);
                        AddBroadbandHardClick(b, sr, tBolt + 0.0045f / safeTempo, 5800f, 0.85f, 2450f, 0.20f * (1f - safeSup * 0.4f), 1.05f * safeForce, rng);
                        AddStructuralBodyThud(b, sr, tBolt + 0.002f, 145f, 290f, MathEx.Lerp(0.028f, 0.018f, safeTight), 0.14f * safeForce, rng);
                    });
                    AddPhase("4. Return Click", b => AddBroadbandHardClick(b, sr, tBolt + 0.024f / safeTempo, 4500f, 0.75f, 2150f, 0.15f, 0.52f * safeForce, rng));
                    break;
                }

                case CompoundActionKind.GunCocking:
                {
                    float safeTight = MathEx.Clamp01(MathEx.Sanitize(tightness, 0.7f));
                    var rng = new DeterministicRng(seed ^ 0x61C88647);
                    float tPull = 0.015f / safeTempo;
                    float tRear = tPull + 0.048f / safeTempo;
                    float tFwd = tRear + 0.072f / safeTempo;
                    float tLock = tFwd + 0.032f / safeTempo;

                    AddPhase("1. Pull Slide", b =>
                    {
                        AddHardSlideBurst(b, sr, tPull, 0.045f / safeTempo, 1600f, 7800f, 0.72f * safeForce, rng);
                        AddBroadbandHardClick(b, sr, tPull + 0.022f / safeTempo, 4800f, 0.85f, 1950f, 0.18f, 0.75f * safeForce, rng);
                    });
                    AddPhase("2. Rear Stop", b =>
                    {
                        AddBroadbandHardClick(b, sr, tRear, 3600f, 1.25f, 980f, 0.24f * (1f - safeSup * 0.4f), 1.15f * safeForce, rng);
                        AddStructuralBodyThud(b, sr, tRear, 175f, 360f, 0.016f, 0.48f * safeForce, rng);
                    });
                    AddPhase("3. Return Slide", b => AddHardSlideBurst(b, sr, tFwd, 0.032f / safeTempo, 2000f, 9200f, 0.82f * safeForce, rng));
                    AddPhase("4. Lock Impact", b =>
                    {
                        AddBroadbandHardClick(b, sr, tLock, 3200f, 1.45f, 720f, 0.28f * (1f - safeSup * 0.4f), 1.55f * safeForce, rng);
                        AddBroadbandHardClick(b, sr, tLock + 0.0038f / safeTempo, 5200f, 1.10f, 1580f, 0.22f * (1f - safeSup * 0.4f), 1.25f * safeForce, rng);
                        AddStructuralBodyThud(b, sr, tLock, 145f, 310f, MathEx.Lerp(0.022f, 0.014f, safeTight), 0.88f * safeForce, rng);
                    });
                    break;
                }

                case CompoundActionKind.DoorOpenClose:
                {
                    float safeTight = MathEx.Clamp01(MathEx.Sanitize(tightness, 0.45f));
                    var rng = new DeterministicRng(seed ^ 0x517CC1B7);
                    float tLatchHit = 0.88f / safeTempo;
                    float tSlam = tLatchHit + 0.058f / safeTempo;

                    AddPhase("1. Latch Release", b =>
                    {
                        AddHardSlideBurst(b, sr, 0.022f / safeTempo, 0.022f / safeTempo, 1800f, 6800f, 0.18f * safeForce, rng);
                        AddBroadbandHardClick(b, sr, 0.042f / safeTempo, 3900f, 0.85f, 1650f, 0.22f, 0.42f * safeForce, rng);
                        AddBroadbandHardClick(b, sr, 0.078f / safeTempo, 4900f, 0.80f, 2250f, 0.18f, 0.34f * safeForce, rng);
                    });
                    AddPhase("2. Open Airflow", b => AddAirDisplacement(b, sr, 0.14f / safeTempo, 0.42f / safeTempo, 115f, 0.28f * safeForce, rng));
                    AddPhase("3. Close Airflow", b => AddAirDisplacement(b, sr, tLatchHit - 0.18f / safeTempo, 0.20f / safeTempo, 95f, 0.38f * safeForce, rng));
                    AddPhase("4. Latch Strike", b =>
                    {
                        AddBroadbandHardClick(b, sr, tLatchHit, 3400f, 1.0f, 1250f, 0.22f, 0.58f * safeForce, rng);
                        AddStructuralBodyThud(b, sr, tLatchHit, 110f, 240f, 0.010f, 0.28f * safeForce, rng);
                    });
                    AddPhase("5. Body Slam", b =>
                    {
                        AddStructuralBodyThud(b, sr, tSlam, 74f, 155f, MathEx.Lerp(0.048f, 0.028f, safeTight), 1.65f * safeForce, rng);
                        AddBroadbandHardClick(b, sr, tSlam, 850f, 2.2f, 320f, 0.08f, 0.35f * safeForce, rng);
                        AddBroadbandHardClick(b, sr, tSlam + 0.035f / safeTempo, 2200f, 1.0f, 1050f, 0.12f, 0.25f * safeForce, rng);
                    });
                    break;
                }

                case CompoundActionKind.GunReload:
                {
                    float safeTight = MathEx.Clamp01(MathEx.Sanitize(tightness, 0.7f));
                    var rng = new DeterministicRng(seed ^ 0x4E82A19F);
                    float tInsert = 0.38f / safeTempo;
                    float tMagLock = tInsert + 0.105f / safeTempo;
                    float tCockBase = 0.68f / safeTempo;

                    AddPhase("1. Catch & Pull", b =>
                    {
                        AddBroadbandHardClick(b, sr, 0.020f / safeTempo, 4200f, 0.9f, 1850f, 0.18f, 0.85f * safeForce, rng);
                        AddHardSlideBurst(b, sr, 0.055f / safeTempo, 0.110f / safeTempo, 1100f, 5200f, 0.55f * safeForce, rng);
                    });
                    AddPhase("2. Insert Slide", b => AddHardSlideBurst(b, sr, tInsert, 0.105f / safeTempo, 1200f, 5800f, 0.65f * safeForce, rng));
                    AddPhase("3. Seat & Lock", b =>
                    {
                        AddBroadbandHardClick(b, sr, tMagLock, 3400f, 1.25f, 950f, 0.24f * (1f - safeSup * 0.4f), 1.35f * safeForce, rng);
                        AddStructuralBodyThud(b, sr, tMagLock, 155f, 320f, 0.018f, 0.58f * safeForce, rng);
                    });

                    int cockOffset = (int)(tCockBase * sr);
                    if (cockOffset < n - 32)
                    {
                        var cockStems = SynthesizeStems(CompoundActionKind.GunCocking, sr, n - cockOffset, safeTempo, safeForce, safeTight, safeSup, seed + 77);
                        for (int i = 0; i < cockStems.Count; i++)
                        {
                            cockStems[i].StartOffsetSec += tCockBase;
                            cockStems[i].Name = $"4.{i + 1} {cockStems[i].Name}";
                            stems.Add(cockStems[i]);
                        }
                    }
                    break;
                }
            }

            return stems;
        }

        /// <summary>
        /// ラッチ単体出力用。
        /// </summary>
        public static void SynthesizeLatchMechanism(
            float[] buffer, int sr, float startSec, float force, float pitchScale, float resSup, int seed)
        {
            var rng = new DeterministicRng(seed ^ 0x19E2D4A3);
            AddBroadbandHardClick(buffer, sr, startSec,
                centerHz: 3400f * pitchScale, decayMs: 1.0f, metalBodyHz: 1200f * pitchScale,
                metalMix: 0.18f * (1f - resSup * 0.5f), amp: 0.85f * force, rng);
        }

        /// <summary>
        /// 実録音解析から導出した「<1.5ms で消える広帯域ハードクリック」。
        /// 長い正弦波リンギングを避け、0.1ms 立ち上がりの鋭い広帯域インパルス＋極短の非調和金属過渡のみを重ねる。
        /// </summary>
        private static void AddBroadbandHardClick(
            float[] buffer,
            int sr,
            float startSec,
            float centerHz,
            float decayMs,
            float metalBodyHz,
            float metalMix,
            float amp,
            DeterministicRng rng)
        {
            int startIdx = (int)(startSec * sr);
            if (startIdx < 0 || startIdx >= buffer.Length) return;

            float invSr = 1.0f / sr;
            float decSec = MathEx.Clamp(decayMs * 0.001f, 0.0005f, 0.008f);
            float bodyDecSec = decSec * 3.2f;
            int len = Math.Min(buffer.Length - startIdx, Math.Max(16, (int)(bodyDecSec * 8.0f * sr)));

            // 高域へ抜ける広帯域クリック整形（1.2kHz〜11kHz）
            var hp = new SvfFilter();
            var bp = new SvfFilter();
            hp.SetCoefficients(MathEx.Clamp(centerHz * 0.35f, 450f, 2400f), 0.65f, sr);
            bp.SetCoefficients(MathEx.Clamp(centerHz, 700f, sr * 0.38f), 0.95f, sr);

            // ごく短い（2〜5ms）金属的質感用の非調和 4 モード（サイン波臭さを防ぐため極めて短く小さく添える）
            float[] ratios = { 1.00f, 1.63f, 2.41f, 3.37f };
            float[] ph = new float[4];
            float[] freqs = new float[4];
            for (int m = 0; m < 4; m++)
                freqs[m] = MathEx.Clamp(metalBodyHz * ratios[m] * rng.Range(0.96f, 1.04f), 180f, sr * 0.40f);

            for (int i = 0; i < len; i++)
            {
                float t = i * invSr;
                float atk = t < 0.00012f ? (t / 0.00012f) : 1.0f;
                float env = atk * (float)Math.Exp(-t / decSec);

                // 最初の 0.25ms に非線形コンタクトスパイク
                float spike = t < 0.00025f ? (1.0f - t / 0.00025f) * (0.45f + 0.55f * rng.NextGaussian()) : 0f;
                float w = rng.NextGaussian();
                float broad = (hp.ProcessHighPass(w) * 0.55f + bp.ProcessBandPass(w) * 0.75f + spike * 0.85f) * env;

                float metal = 0f;
                if (metalMix > 1e-3f && t < bodyDecSec * 6.0f)
                {
                    float mEnv = atk * (float)Math.Exp(-t / bodyDecSec);
                    for (int m = 0; m < 4; m++)
                    {
                        ph[m] += 2f * (float)Math.PI * freqs[m] * invSr;
                        metal += (float)Math.Sin(ph[m]) * (1.0f / (1.0f + m * 0.6f));
                    }
                    metal *= mEnv * metalMix * 0.28f;
                }

                float s = (broad * 0.82f + metal) * amp;
                if (MathEx.IsFinite(s)) buffer[startIdx + i] += s;
            }
        }

        /// <summary>
        /// 鍵・銃スライドの短い金属摺動（狭い共振ピークを避け、広帯域に擦れる砂鉄/金属接触質感）。
        /// </summary>
        private static void AddHardSlideBurst(
            float[] buffer,
            int sr,
            float startSec,
            float durSec,
            float lowHz,
            float highHz,
            float amp,
            DeterministicRng rng)
        {
            int startIdx = (int)(startSec * sr);
            if (startIdx < 0 || startIdx >= buffer.Length) return;
            int len = Math.Min(buffer.Length - startIdx, Math.Max(16, (int)(durSec * sr)));

            var hp = new SvfFilter();
            var lp = new SvfFilter();
            hp.SetCoefficients(MathEx.Clamp(lowHz, 400f, sr * 0.35f), 0.65f, sr);
            lp.SetCoefficients(MathEx.Clamp(highHz, 1500f, sr * 0.42f), 0.65f, sr);

            float gritAlpha = DspPrimitives.ComputeOnePoleAlpha(180f, sr);
            float grit = 0f;

            for (int i = 0; i < len; i++)
            {
                float u = (float)i / Math.Max(1, len - 1);
                float env = (float)Math.Sin(Math.PI * u);
                grit += gritAlpha * (rng.NextGaussian() - grit);
                if (Math.Abs(grit) < DenormalGuard) grit = 0f;
                float mod = MathEx.Clamp(1.0f + grit * 1.4f, 0.25f, 2.1f);

                float w = rng.NextGaussian();
                float s = lp.ProcessLowPass(hp.ProcessHighPass(w)) * env * mod * 0.35f * amp;
                if (MathEx.IsFinite(s)) buffer[startIdx + i] += s;
            }
        }

        /// <summary>
        /// 木製ドア・銃フレーム等の筐体質量ボディ（サイン波を使わず、過減衰 Friedlander 圧力波＋2次低域フィルタ）。
        /// </summary>
        private static void AddStructuralBodyThud(
            float[] buffer,
            int sr,
            float startSec,
            float lowHz,
            float midHz,
            float decaySec,
            float amp,
            DeterministicRng rng)
        {
            int startIdx = (int)(startSec * sr);
            if (startIdx < 0 || startIdx >= buffer.Length) return;
            float invSr = 1.0f / sr;
            int len = Math.Min(buffer.Length - startIdx, Math.Max(32, (int)(decaySec * 8.0f * sr)));

            float tPlus = MathEx.Clamp(decaySec * 0.28f, 0.0025f, 0.014f);
            var lpLow = new SvfFilter();
            var bpMid = new SvfFilter();
            lpLow.SetCoefficients(MathEx.Clamp(lowHz, 45f, 280f), 0.80f, sr);
            bpMid.SetCoefficients(MathEx.Clamp(midHz, 100f, 520f), 1.05f, sr);

            for (int i = 0; i < len; i++)
            {
                float t = i * invSr;
                float tau = t / tPlus;
                float pulse = (1.0f - tau) * (float)Math.Exp(-2.0f * tau);
                float env = (float)Math.Exp(-t / decaySec);
                float w = rng.NextGaussian();
                float body = lpLow.ProcessLowPass(w + pulse * 0.8f) * 1.15f + bpMid.ProcessBandPass(w) * 0.45f;
                float s = (pulse * 0.42f + body * env) * amp;
                if (MathEx.IsFinite(s)) buffer[startIdx + i] += s;
            }
        }

        private static void AddAirDisplacement(
            float[] buffer, int sr, float startSec, float durSec, float lpHz, float amp, DeterministicRng rng)
        {
            int startIdx = (int)(startSec * sr);
            if (startIdx < 0 || startIdx >= buffer.Length) return;
            int len = Math.Min(buffer.Length - startIdx, Math.Max(16, (int)(durSec * sr)));
            var lp = new SvfFilter();
            lp.SetCoefficients(MathEx.Clamp(lpHz, 45f, 360f), 0.68f, sr);
            for (int i = 0; i < len; i++)
            {
                float u = (float)i / Math.Max(1, len - 1);
                float env = (float)Math.Sin(Math.PI * u);
                float s = lp.ProcessLowPass(rng.NextGaussian()) * env * env * 0.55f * amp;
                if (MathEx.IsFinite(s)) buffer[startIdx + i] += s;
            }
        }

        private static void ApplyDcAndFade(float[] buffer, int sr, int n)
        {
            float dcAlpha = DspPrimitives.ComputeOnePoleAlpha(22f, sr);
            float dc = 0f;
            int fade = Math.Min(n / 10, (int)(0.008f * sr));
            for (int i = 0; i < n; i++)
            {
                float s = buffer[i];
                dc += dcAlpha * (s - dc);
                if (Math.Abs(dc) < DenormalGuard) dc = 0f;
                s -= dc;
                if (i < fade) s *= (float)i / Math.Max(1, fade);
                else if (i >= n - fade) s *= (float)(n - 1 - i) / Math.Max(1, fade);
                buffer[i] = MathEx.IsFinite(s) ? s : 0f;
            }
        }

    }
}
