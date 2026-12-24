using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace PhysSE.Core
{
    /// <summary>
    /// 複合アクション・機構シーケンサー (CompoundAction)。
    /// PhysSE 本来の物理モーダル合成器 (ModalSynthesizer) と表面粗さ摩擦合成器 (FrictionSynthesizer) を
    /// 機構ステップ列・速度カーブで直接駆動し、デジタルなサイン波感を排した重厚な生活音・機械操作音を生成する。
    /// </summary>
    public static class CompoundActionSynthesizer
    {
        private const float DenormalGuard = 1e-24f;

        public static float EstimateDurationSec(CompoundActionParams p)
        {
            if (p == null) return 1.5f;
            float tempo = MathEx.Clamp(MathEx.Sanitize(p.TempoScale, 1.0f), 0.35f, 3.0f);

            if (p.ActionType == CompoundActionKind.Custom && p.Steps != null && p.Steps.Count > 0)
            {
                float maxEnd = 0.25f;
                for (int i = 0; i < p.Steps.Count; i++)
                {
                    var st = p.Steps[i];
                    if (st == null) continue;
                    float end = (Math.Max(0f, st.TimeSec) + Math.Max(0.02f, st.DurationSec)) / tempo + 0.18f;
                    if (end > maxEnd) maxEnd = end;
                }
                return MathEx.Clamp(maxEnd, 0.3f, 20.0f);
            }

            if (p.ActionType == CompoundActionKind.PageFlip)
            {
                int flips = p.RepeatCount > 0 ? MathEx.Clamp(p.RepeatCount, 1, 10) : 2;
                return MathEx.Clamp((flips * 0.52f + 0.14f) / tempo, 0.25f, 20.0f);
            }

            if (p.ActionType == CompoundActionKind.VegetableChop)
            {
                int chops = p.RepeatCount > 0 ? MathEx.Clamp(p.RepeatCount, 1, 10) : 4;
                return MathEx.Clamp((chops * 0.36f + 0.14f) / tempo, 0.25f, 20.0f);
            }

            float baseSec = p.ActionType switch
            {
                CompoundActionKind.KeyUnlock => 1.05f,
                CompoundActionKind.DoorOpenClose => 1.85f,
                CompoundActionKind.FishSizzle => 2.50f,
                CompoundActionKind.GunCocking => 0.78f,
                CompoundActionKind.GunReload => 1.50f,
                CompoundActionKind.ClockworkWind => 1.35f,
                CompoundActionKind.SpringBoing => 1.25f,
                CompoundActionKind.PaperTear => 1.20f,
                _ => 1.20f
            };
            return MathEx.Clamp(baseSec / tempo, 0.35f, 20.0f);
        }

        public static void Synthesize(
            float[] monoBuffer,
            int sampleRate,
            CompoundActionParams parameters,
            int seed,
            float resonanceSuppression = 0f)
        {
            if (monoBuffer == null || monoBuffer.Length == 0) return;

            int sr = MathEx.Clamp(sampleRate, 8000, 192000);
            CompoundActionParams p = parameters ?? new CompoundActionParams();
            float resSup = MathEx.Clamp01(MathEx.Sanitize(resonanceSuppression, 0f));
            float tempo = MathEx.Clamp(MathEx.Sanitize(p.TempoScale, 1.0f), 0.35f, 3.0f);
            float force = MathEx.Clamp(MathEx.Sanitize(p.ForceScale, 1.0f), 0.2f, 2.2f);
            float tightness = MathEx.Clamp01(MathEx.Sanitize(p.Tightness, 0.5f));

            // 専用物理現象モデルへの直接委譲
            switch (p.ActionType)
            {
                case CompoundActionKind.KeyUnlock:
                    MechanismSynthesizer.SynthesizeKeyUnlock(monoBuffer, sr, tempo, force, tightness, resSup, seed);
                    return;

                case CompoundActionKind.GunCocking:
                    MechanismSynthesizer.SynthesizeGunCocking(monoBuffer, sr, tempo, force, tightness, resSup, seed);
                    return;

                case CompoundActionKind.DoorOpenClose:
                    MechanismSynthesizer.SynthesizeDoorOpenClose(monoBuffer, sr, tempo, force, tightness, resSup, seed);
                    return;

                case CompoundActionKind.GunReload:
                    MechanismSynthesizer.SynthesizeGunReload(monoBuffer, sr, tempo, force, tightness, resSup, seed);
                    return;
                case CompoundActionKind.PaperTear:
                    PaperSheetSynthesizer.SynthesizePaperTear(monoBuffer, sr, tempo, force, tightness, seed);
                    return;

                case CompoundActionKind.PageFlip:
                    PaperSheetSynthesizer.Synthesize(monoBuffer, sr, new PaperSheetParams
                    {
                        ThicknessMm = 0.12f,
                        Stiffness = MathEx.Lerp(0.45f, 0.72f, tightness),
                        GestureSpeed = tempo,
                        EventCount = p.RepeatCount > 0 ? MathEx.Clamp(p.RepeatCount, 1, 10) : 2,
                        FrictionMix = 0.95f,
                        SnapMix = 1.0f,
                        FlutterMix = 0.90f
                    }, seed, resSup);
                    ScaleBuffer(monoBuffer, force);
                    return;

                case CompoundActionKind.VegetableChop:
                    SizzleCutSynthesizer.Synthesize(monoBuffer, sr, new SizzleCutParams
                    {
                        Intensity = MathEx.Clamp01(0.68f * force),
                        Crispness = MathEx.Lerp(0.55f, 0.88f, tightness),
                        ChopCount = p.RepeatCount > 0 ? MathEx.Clamp(p.RepeatCount, 1, 10) : 4,
                        TempoScale = tempo,
                        CutMix = 1.0f,
                        BoardImpactMix = 0.92f,
                        SizzleMix = 0f,
                        SteamMix = 0f
                    }, seed, resSup);
                    return;

                case CompoundActionKind.FishSizzle:
                    SizzleCutSynthesizer.Synthesize(monoBuffer, sr, new SizzleCutParams
                    {
                        Intensity = MathEx.Clamp01(0.75f * force),
                        Crispness = MathEx.Lerp(0.50f, 0.85f, tightness),
                        PopRateHz = 115f * tempo,
                        SizzleMix = 1.0f,
                        SteamMix = 0.70f,
                        CutMix = 0f,
                        BoardImpactMix = 0f
                    }, seed, resSup);
                    return;

                case CompoundActionKind.ClockworkWind:
                    SpringRatchetSynthesizer.Synthesize(monoBuffer, sr, new SpringRatchetParams
                    {
                        CoilSizeMm = MathEx.Lerp(32f, 16f, tightness),
                        Tension = 0.65f,
                        TeethRateStartHz = 22f * tempo,
                        TeethRateEndHz = 9.5f * tempo,
                        RatchetMix = 1.0f,
                        SpringMix = 0.0f,
                        FrictionMix = 0.0f
                    }, seed, resSup);
                    ScaleBuffer(monoBuffer, force);
                    return;

                case CompoundActionKind.SpringBoing:
                    SpringRatchetSynthesizer.Synthesize(monoBuffer, sr, new SpringRatchetParams
                    {
                        CoilSizeMm = MathEx.Lerp(46f, 22f, tightness),
                        Tension = MathEx.Lerp(0.25f, 0.60f, tightness),
                        TeethRateStartHz = 0f,
                        TeethRateEndHz = 0f,
                        RatchetMix = 0f,
                        SpringMix = 1.0f,
                        FrictionMix = 0f
                    }, seed, resSup);
                    ScaleBuffer(monoBuffer, force);
                    return;
            }

            // Custom ステップ列を実物理モーダル＋実物理摩擦で合成
            if (p.Steps == null || p.Steps.Count == 0) return;
            List<CompoundActionStep> steps = p.Steps;

            var rng = new DeterministicRng(seed ^ 0x73B91C45);
            for (int i = 0; i < steps.Count; i++)
            {
                var st = steps[i];
                if (st == null) continue;
                float tSec = Math.Max(0f, st.TimeSec) / tempo;
                float durSec = Math.Max(0.012f, st.DurationSec) / tempo;
                int startIdx = (int)(tSec * sr);
                if (startIdx >= monoBuffer.Length) continue;

                float amp = MathEx.Clamp(st.Intensity, 0f, 3.0f) * force;
                if (amp <= 1e-4f) continue;

                ExecutePhysicalStep(monoBuffer, sr, tSec, durSec, st, amp, tightness, resSup, seed + i * 313, rng);
            }

            // DC 除去
            float dcAlpha = DspPrimitives.ComputeOnePoleAlpha(20f, sr);
            float dcState = 0f;
            for (int i = 0; i < monoBuffer.Length; i++)
            {
                float s = monoBuffer[i];
                dcState += dcAlpha * (s - dcState);
                if (Math.Abs(dcState) < DenormalGuard) dcState = 0f;
                monoBuffer[i] = MathEx.IsFinite(s - dcState) ? (s - dcState) : 0f;
            }
        }

        private static void ExecutePhysicalStep(
            float[] buffer,
            int sr,
            float tSec,
            float durSec,
            CompoundActionStep step,
            float amp,
            float tightness,
            float resSup,
            int stepSeed,
            DeterministicRng rng)
        {
            int startIdx = MathEx.Clamp((int)(tSec * sr), 0, Math.Max(0, buffer.Length - 1));
            int len = Math.Min(buffer.Length - startIdx, Math.Max(16, (int)(durSec * sr)));

            switch (step.Kind)
            {
                case CompoundStepKind.MetallicClick:
                {
                    // PitchHz に応じた実寸金属サイズ（低いほど重い・大きい鋼鉄機構）
                    float sizeA = MathEx.Clamp(110f / Math.Max(220f, step.PitchHz), 0.014f, 0.24f);
                    float sizeB = MathEx.Clamp(sizeA * 2.1f, 0.035f, 0.45f);
                    float damp = MathEx.Clamp01(step.Damping);

                    var bodyA = new BodyParams
                    {
                        Material = MaterialId.Steel,
                        Shape = ShapeKind.Box,
                        Size = sizeA,
                        Hardness = 0.96f,
                        Resonance = MathEx.Lerp(0.38f, 0.22f, damp),
                        Roughness = 0.30f
                    };
                    var bodyB = new BodyParams
                    {
                        Material = MaterialId.Steel,
                        Shape = ShapeKind.Box,
                        Size = sizeB,
                        Hardness = 0.94f,
                        Resonance = MathEx.Lerp(0.34f, 0.18f, damp),
                        Roughness = 0.34f,
                        IsStatic = true
                    };

                    // 一瞬だけ自然な金属鳴り（約20〜45ms）を残し、鐘のような長い残響はスパッと切る
                    float effSup = MathEx.Clamp01(Math.Max(resSup, MathEx.Lerp(0.34f, 0.52f, damp)));
                    var ev = new ImpactEvent(tSec, Vec3.Zero, Vec3.UnitY, 9.2f * amp, 2.2f, 1.85f * amp);
                    ModalSynthesizer.SynthesizeImpactPair(buffer, sr, ev, bodyA, bodyB, stepSeed, effSup);

                    // 機構ハウジングに伝わる重厚な低中域打撃ボディ（100〜360Hzの過減衰衝撃）
                    AddStructuralThump(buffer, sr, startIdx, MathEx.Clamp(step.PitchHz * 0.18f, 90f, 360f), 0.010f, 0.22f * amp, rng);
                    break;
                }

                case CompoundStepKind.MetallicSlide:
                {
                    // 本物の FrictionSynthesizer による金属摺動（表面粗さ地形プロファイル駆動）
                    float sizeA = MathEx.Clamp(140f / Math.Max(300f, step.PitchHz), 0.025f, 0.22f);
                    float sizeB = MathEx.Clamp(sizeA * 1.8f, 0.06f, 0.40f);
                    float damp = MathEx.Clamp01(step.Damping);
                    float avgSpd = MathEx.Clamp((step.SpeedStart + step.SpeedEnd) * 0.5f, 0.3f, 4.0f);

                    var bodyA = new BodyParams
                    {
                        Material = MaterialId.Steel,
                        Shape = ShapeKind.Box,
                        Size = sizeA,
                        Hardness = 0.94f,
                        Resonance = MathEx.Lerp(0.45f, 0.24f, damp),
                        Roughness = 0.48f,
                        Unevenness = 0.28f
                    };
                    var bodyB = new BodyParams
                    {
                        Material = MaterialId.Steel,
                        Shape = ShapeKind.Plate,
                        Size = sizeB,
                        Hardness = 0.92f,
                        Resonance = MathEx.Lerp(0.42f, 0.22f, damp),
                        Roughness = 0.54f,
                        Unevenness = 0.38f,
                        IsStatic = true
                    };

                    float effSup = MathEx.Clamp01(Math.Max(resSup, 0.36f));
                    var fev = new FrictionEvent(tSec, durSec, Vec3.Zero, Vec3.Zero, avgSpd * 3.2f, 1.45f * amp);
                    FrictionSynthesizer.SynthesizeFriction(buffer, sr, fev, bodyA, bodyB, stepSeed, effSup);
                    break;
                }

                case CompoundStepKind.StickSlipCreak:
                {
                    // デジタルなノコギリ波発振を廃止し、実物理の鉄蝶番×木製ドアの粗い摩擦＋断続スティックスリップで自然な軋みを作る
                    var bodyA = new BodyParams
                    {
                        Material = MaterialId.Steel,
                        Shape = ShapeKind.Cylinder,
                        Size = 0.085f,
                        Hardness = 0.80f,
                        Resonance = 0.38f,
                        Roughness = 0.78f,
                        Unevenness = 0.65f
                    };
                    var bodyB = new BodyParams
                    {
                        Material = MaterialId.HollowWoodBox,
                        Shape = ShapeKind.Plate,
                        Size = 0.85f,
                        Hardness = 0.62f,
                        Resonance = 0.42f,
                        Roughness = 0.75f,
                        Unevenness = 0.72f,
                        IsStatic = true
                    };

                    // 2〜3個の速度変化する短い摩擦バーストとして繋げることで「ギッ…ギィ…」の自然な間欠感を再現
                    float subDur1 = durSec * 0.42f;
                    float subDur2 = durSec * 0.45f;
                    var fev1 = new FrictionEvent(tSec, subDur1, Vec3.Zero, Vec3.Zero, 0.42f * Math.Max(0.3f, step.SpeedStart), 0.72f * amp);
                    var fev2 = new FrictionEvent(tSec + durSec * 0.48f, subDur2, Vec3.Zero, Vec3.Zero, 0.68f * Math.Max(0.3f, step.SpeedEnd), 0.88f * amp);
                    FrictionSynthesizer.SynthesizeFriction(buffer, sr, fev1, bodyA, bodyB, stepSeed, MathEx.Clamp01(Math.Max(resSup, 0.45f)));
                    FrictionSynthesizer.SynthesizeFriction(buffer, sr, fev2, bodyA, bodyB, stepSeed + 17, MathEx.Clamp01(Math.Max(resSup, 0.45f)));
                    break;
                }

                case CompoundStepKind.WoodThud:
                {
                    // 本物の ModalSynthesizer で重い中空木製ドア／硬木枠の重厚衝撃＋低域空気圧スラムを合成
                    float sizeA = MathEx.Clamp(95f / Math.Max(55f, step.PitchHz), 0.28f, 1.35f);
                    float sizeB = MathEx.Clamp(sizeA * 1.25f, 0.45f, 1.80f);
                    float damp = MathEx.Clamp01(step.Damping);

                    var bodyA = new BodyParams
                    {
                        Material = MaterialId.HollowWoodBox,
                        Shape = ShapeKind.Plate,
                        Size = sizeA,
                        Hardness = 0.68f,
                        Resonance = MathEx.Lerp(0.45f, 0.18f, damp),
                        Roughness = 0.45f
                    };
                    var bodyB = new BodyParams
                    {
                        Material = MaterialId.HardwoodOak,
                        Shape = ShapeKind.Box,
                        Size = sizeB,
                        Hardness = 0.72f,
                        Resonance = MathEx.Lerp(0.35f, 0.14f, damp),
                        Roughness = 0.40f,
                        IsStatic = true
                    };

                    float effSup = MathEx.Clamp01(Math.Max(resSup, 0.55f));
                    var ev = new ImpactEvent(tSec, Vec3.Zero, Vec3.UnitY, 4.8f * amp, 0.3f, 1.15f * amp);
                    ModalSynthesizer.SynthesizeImpactPair(buffer, sr, ev, bodyA, bodyB, stepSeed, effSup);

                    // 密閉空間・ドア閉鎖時の超低域空気圧スラム（「ドンッ！」の胸に響く重厚感）
                    AddStructuralThump(buffer, sr, startIdx, MathEx.Clamp(step.PitchHz * 0.72f, 42f, 130f), 0.028f, 0.34f * amp, rng);
                    break;
                }

                case CompoundStepKind.AirPuff:
                {
                    SynthesizeAirPuff(buffer, sr, startIdx, len, step.PitchHz, amp, rng);
                    break;
                }

                case CompoundStepKind.RatchetBurst:
                {
                    float[] sub = new float[len];
                    SpringRatchetSynthesizer.Synthesize(sub, sr, new SpringRatchetParams
                    {
                        CoilSizeMm = MathEx.Clamp(4800f / Math.Max(80f, step.PitchHz * 0.25f), 8f, 120f),
                        Tension = tightness,
                        TeethRateStartHz = Math.Max(4f, step.SpeedStart * 18f),
                        TeethRateEndHz = Math.Max(4f, step.SpeedEnd * 18f),
                        RatchetMix = 1.0f,
                        SpringMix = 0.12f,
                        FrictionMix = 0.25f
                    }, (int)(rng.NextFloat() * 999999f) + 1, resSup);
                    AddScaled(buffer, startIdx, sub, amp);
                    break;
                }

                case CompoundStepKind.SpringTwang:
                {
                    float[] sub = new float[len];
                    SpringRatchetSynthesizer.Synthesize(sub, sr, new SpringRatchetParams
                    {
                        CoilSizeMm = MathEx.Clamp(4800f / Math.Max(65f, step.PitchHz), 8f, 150f),
                        Tension = step.Damping,
                        TeethRateStartHz = 0f,
                        TeethRateEndHz = 0f,
                        RatchetMix = 0f,
                        SpringMix = 1.0f,
                        FrictionMix = 0f
                    }, (int)(rng.NextFloat() * 999999f) + 1, resSup);
                    AddScaled(buffer, startIdx, sub, amp);
                    break;
                }

                case CompoundStepKind.PaperFlip:
                {
                    float[] sub = new float[len];
                    PaperSheetSynthesizer.Synthesize(sub, sr, new PaperSheetParams
                    {
                        ThicknessMm = 0.12f,
                        Stiffness = tightness,
                        GestureSpeed = MathEx.Clamp(step.SpeedStart, 0.3f, 2.5f),
                        EventCount = 1
                    }, (int)(rng.NextFloat() * 999999f) + 1, resSup);
                    AddScaled(buffer, startIdx, sub, amp);
                    break;
                }
            }
        }

        /// <summary>
        /// サイン波ではなく過減衰 Friedlander 圧力パルス＋低域フィルタ済みノイズで、
        /// 機械ハウジング・ドア枠の「ドスン／ガツン」という物理的な質量感を加える。
        /// </summary>
        private static void AddStructuralThump(
            float[] buffer, int sr, int startIdx, float lpHz, float decaySec, float amp, DeterministicRng rng)
        {
            if (startIdx < 0 || startIdx >= buffer.Length) return;
            float invSr = 1.0f / sr;
            int len = Math.Min(buffer.Length - startIdx, Math.Max(16, (int)(decaySec * 7.5f * sr)));
            float tPlus = MathEx.Clamp(decaySec * 0.45f, 0.002f, 0.018f);

            var lp = new SvfFilter();
            lp.SetCoefficients(MathEx.Clamp(lpHz, 45f, 500f), 0.72f, sr);

            for (int i = 0; i < len; i++)
            {
                float t = i * invSr;
                float tau = t / tPlus;
                float pulse = (1.0f - tau) * (float)Math.Exp(-2.2f * tau);
                float nBody = lp.ProcessLowPass(rng.NextGaussian()) * (float)Math.Exp(-t / decaySec);
                float s = (pulse * 0.65f + nBody * 0.85f) * amp;
                if (MathEx.IsFinite(s)) buffer[startIdx + i] += s;
            }
        }

        private static void SynthesizeAirPuff(
            float[] buffer, int sr, int startIdx, int len,
            float baseHz, float amp, DeterministicRng rng)
        {
            var lp = new SvfFilter();
            lp.SetCoefficients(MathEx.Clamp(baseHz > 30f ? baseHz : 110f, 45f, 420f), 0.70f, sr);
            for (int i = 0; i < len; i++)
            {
                float u = (float)i / Math.Max(1, len - 1);
                float env = (float)Math.Sin(Math.PI * u);
                float s = lp.ProcessLowPass(rng.NextGaussian()) * env * env * 0.45f * amp;
                if (MathEx.IsFinite(s)) buffer[startIdx + i] += s;
            }
        }

        private static void ScaleBuffer(float[] buf, float scale)
        {
            if (Math.Abs(scale - 1.0f) < 1e-4f) return;
            for (int i = 0; i < buf.Length; i++) buf[i] *= scale;
        }

        private static void AddScaled(float[] dst, int startIdx, float[] src, float scale)
        {
            int count = Math.Min(src.Length, dst.Length - startIdx);
            for (int i = 0; i < count; i++)
            {
                float v = src[i] * scale;
                if (MathEx.IsFinite(v)) dst[startIdx + i] += v;
            }
        }

        internal static List<RawStemBuffer> SynthesizeRawStems(
            int sampleRate,
            int totalSamples,
            CompoundActionParams parameters,
            int seed,
            float resonanceSuppression = 0f,
            bool trimTrailingSilence = true)
        {
            var stems = new List<RawStemBuffer>();
            int sr = MathEx.Clamp(sampleRate, 8000, 192000);
            int n = Math.Max(64, totalSamples);
            CompoundActionParams p = parameters ?? new CompoundActionParams();
            float resSup = MathEx.Clamp01(MathEx.Sanitize(resonanceSuppression, 0f));
            float tempo = MathEx.Clamp(MathEx.Sanitize(p.TempoScale, 1.0f), 0.35f, 3.0f);
            float force = MathEx.Clamp(MathEx.Sanitize(p.ForceScale, 1.0f), 0.2f, 2.2f);
            float tightness = MathEx.Clamp01(MathEx.Sanitize(p.Tightness, 0.5f));

            void AddRaw(string name, float[] buf, float scale = 1f)
            {
                ScaleBuffer(buf, scale);
                var extracted = StemPackaging.ExtractTrimmedMonoStem(name, buf, sr, trimTrailingSilence: trimTrailingSilence);
                if (extracted != null) stems.Add(extracted);
            }

            switch (p.ActionType)
            {
                case CompoundActionKind.KeyUnlock:
                case CompoundActionKind.GunCocking:
                case CompoundActionKind.DoorOpenClose:
                case CompoundActionKind.GunReload:
                    return MechanismSynthesizer.SynthesizeStems(p.ActionType, sr, n, tempo, force, tightness, resSup, seed);

                case CompoundActionKind.PageFlip:
                {
                    int flips = p.RepeatCount > 0 ? MathEx.Clamp(p.RepeatCount, 1, 10) : 2;
                    float stiffness = MathEx.Lerp(0.45f, 0.72f, tightness);
                    float[] bFric = new float[n];
                    PaperSheetSynthesizer.Synthesize(bFric, sr, new PaperSheetParams { ThicknessMm = 0.12f, Stiffness = stiffness, GestureSpeed = tempo, EventCount = flips, FrictionMix = 0.95f, SnapMix = 0f, FlutterMix = 0f }, seed, resSup);
                    AddRaw("1. Sheet Friction", bFric, force);

                    float[] bSnap = new float[n];
                    PaperSheetSynthesizer.Synthesize(bSnap, sr, new PaperSheetParams { ThicknessMm = 0.12f, Stiffness = stiffness, GestureSpeed = tempo, EventCount = flips, FrictionMix = 0f, SnapMix = 1.0f, FlutterMix = 0f }, seed, resSup);
                    AddRaw("2. Sheet Snap", bSnap, force);

                    float[] bFlut = new float[n];
                    PaperSheetSynthesizer.Synthesize(bFlut, sr, new PaperSheetParams { ThicknessMm = 0.12f, Stiffness = stiffness, GestureSpeed = tempo, EventCount = flips, FrictionMix = 0f, SnapMix = 0f, FlutterMix = 0.90f }, seed, resSup);
                    AddRaw("3. Sheet Flutter", bFlut, force);
                    return stems;
                }

                case CompoundActionKind.VegetableChop:
                {
                    int chops = p.RepeatCount > 0 ? MathEx.Clamp(p.RepeatCount, 1, 10) : 4;
                    float intensity = MathEx.Clamp01(0.68f * force);
                    float crisp = MathEx.Lerp(0.55f, 0.88f, tightness);
                    float[] bCut = new float[n];
                    SizzleCutSynthesizer.Synthesize(bCut, sr, new SizzleCutParams { Intensity = intensity, Crispness = crisp, ChopCount = chops, TempoScale = tempo, CutMix = 1.0f, BoardImpactMix = 0f, SizzleMix = 0f, SteamMix = 0f }, seed, resSup);
                    AddRaw("1. Fiber Cut", bCut);

                    float[] bBoard = new float[n];
                    SizzleCutSynthesizer.Synthesize(bBoard, sr, new SizzleCutParams { Intensity = intensity, Crispness = crisp, ChopCount = chops, TempoScale = tempo, CutMix = 0f, BoardImpactMix = 0.92f, SizzleMix = 0f, SteamMix = 0f }, seed, resSup);
                    AddRaw("2. Board Impact", bBoard);
                    return stems;
                }

                case CompoundActionKind.FishSizzle:
                {
                    float intensity = MathEx.Clamp01(0.75f * force);
                    float crisp = MathEx.Lerp(0.50f, 0.85f, tightness);
                    float popRate = 115f * tempo;
                    float[] bSiz = new float[n];
                    SizzleCutSynthesizer.Synthesize(bSiz, sr, new SizzleCutParams { Intensity = intensity, Crispness = crisp, PopRateHz = popRate, SizzleMix = 1.0f, SteamMix = 0f, CutMix = 0f, BoardImpactMix = 0f }, seed, resSup);
                    AddRaw("1. Surface Sizzle", bSiz);

                    float[] bSteam = new float[n];
                    SizzleCutSynthesizer.Synthesize(bSteam, sr, new SizzleCutParams { Intensity = intensity, Crispness = crisp, PopRateHz = popRate, SizzleMix = 0f, SteamMix = 0.70f, CutMix = 0f, BoardImpactMix = 0f }, seed, resSup);
                    AddRaw("2. Steam Vapor", bSteam);
                    return stems;
                }

                case CompoundActionKind.PaperTear:
                case CompoundActionKind.ClockworkWind:
                case CompoundActionKind.SpringBoing:
                {
                    float[] bAll = new float[n];
                    Synthesize(bAll, sr, p, seed, resSup);
                    AddRaw(p.ActionType.ToString(), bAll);
                    return stems;
                }
            }

            if (p.Steps == null || p.Steps.Count == 0) return stems;

            var rng = new DeterministicRng(seed ^ 0x73B91C45);
            for (int i = 0; i < p.Steps.Count; i++)
            {
                var st = p.Steps[i];
                if (st == null) continue;
                float tSec = Math.Max(0f, st.TimeSec) / tempo;
                float durSec = Math.Max(0.012f, st.DurationSec) / tempo;
                float amp = MathEx.Clamp(st.Intensity, 0f, 3.0f) * force;
                if (amp <= 1e-4f) continue;

                float clipSec = MathEx.Clamp(durSec + 0.35f, 0.05f, 20.0f);
                int clipLen = Math.Max(32, (int)(clipSec * sr));
                float[] stepBuf = new float[clipLen];
                ExecutePhysicalStep(stepBuf, sr, 0f, durSec, st, amp, tightness, resSup, seed + i * 313, rng);

                float dcAlpha = DspPrimitives.ComputeOnePoleAlpha(20f, sr);
                float dcState = 0f;
                for (int s = 0; s < stepBuf.Length; s++)
                {
                    float v = stepBuf[s];
                    dcState += dcAlpha * (v - dcState);
                    if (Math.Abs(dcState) < DenormalGuard) dcState = 0f;
                    stepBuf[s] = MathEx.IsFinite(v - dcState) ? (v - dcState) : 0f;
                }

                float[] trimmed = trimTrailingSilence ? StemPackaging.TrimTrailingSilence(stepBuf, 1, sr) : stepBuf;
                if (trimmed.Length == 0) continue;

                stems.Add(new RawStemBuffer
                {
                    Name = $"#{i + 1} {st.Kind}",
                    StartOffsetSec = tSec,
                    Pan = 0f,
                    Samples = trimmed,
                    Channels = 1,
                    SampleRate = sr,
                    SourceIndex = i
                });
            }

            return stems;
        }

    }
}
