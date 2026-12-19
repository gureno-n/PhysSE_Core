using System;
using System.Collections.Generic;

namespace PhysSE.Core
{
    public readonly struct ModalMode
    {
        /// <summary>基準周波数に対する比率 (1.0 が基本波)。</summary>
        public readonly float FreqRatio;
        /// <summary>モード振幅の相対ゲイン。</summary>
        public readonly float Gain;
        /// <summary>減衰倍率（高いほど速く減衰する）。</summary>
        public readonly float DecayScale;

        public ModalMode(float freqRatio, float gain, float decayScale)
        {
            FreqRatio = freqRatio;
            Gain = gain;
            DecayScale = decayScale;
        }
    }

    public sealed class MaterialDefinition
    {
        public MaterialId Id { get; }
        public MaterialCategory Category { get; }
        public string DisplayNameJa { get; }
        public string SummaryJa { get; }
        public float ColorR { get; }
        public float ColorG { get; }
        public float ColorB { get; }
        /// <summary>ヤング率 [GPa]。</summary>
        public float YoungsModulusGpa { get; }
        /// <summary>密度 [kg/m^3]。</summary>
        public float DensityKgM3 { get; }
        /// <summary>基準サイズ (0.25m) における基本共振周波数 [Hz]。</summary>
        public float BaseFrequencyHz { get; }
        /// <summary>基本減衰率 [1/sec]。</summary>
        public float BaseDamping { get; }
        /// <summary>脆さ・破片の飛びやすさ (0.0〜1.0)。</summary>
        public float Brittleness { get; }
        /// <summary>物理的に脆性破壊（破片飛散）を起こす素材か。</summary>
        public bool CanBrittleFracture { get; }
        /// <summary>破壊開始の臨界接触応力指標 [MPa]。延性材は PositiveInfinity。</summary>
        public float FractureStressThresholdMpa { get; }
        /// <summary>反発係数 (0.05〜0.78)。</summary>
        public float Restitution { get; }
        /// <summary>液体（水モデル）かどうか。</summary>
        public bool IsLiquid { get; }
        /// <summary>ガラス系素材（普通ガラス・強化ガラス）かどうか。</summary>
        public bool IsGlass => Id == MaterialId.Glass || Id == MaterialId.TemperedGlass;
        public float DefaultHardness { get; }
        public float DefaultResonance { get; }
        public float DefaultRoughness { get; }
        public float DefaultUnevenness { get; }
        /// <summary>気孔率・空気透過性・水撃吸収度 (0.0〜1.0)。土砂・布・葉で高い。</summary>
        public float Porosity { get; }
        /// <summary>粘弾性内部損失 (0.0〜1.0)。高いほどクリックや板鳴りを抑え柔らかい低域踏圧を生む。</summary>
        public float ViscoelasticLoss { get; }
        /// <summary>表面・内部の粒状/繊維テクスチャ度合い (0.0〜1.0)。土砂のザクザク感・葉の繊維感。</summary>
        public float Granularity { get; }
        /// <summary>低気孔・高粘弾性エラストマー度合い (0.0〜1.0)。ゴム靴底等で高く、多孔質材では 0。</summary>
        public float ElastomerScore =>
            MathEx.Clamp01((ViscoelasticLoss - 0.50f) / 0.35f)
            * MathEx.Clamp01((0.35f - Porosity) / 0.28f);
        public IReadOnlyList<ModalMode> Modes { get; }

        public MaterialDefinition(
            MaterialId id,
            MaterialCategory category,
            string displayNameJa,
            string summaryJa,
            float colorR, float colorG, float colorB,
            float youngsModulusGpa,
            float densityKgM3,
            float baseFrequencyHz,
            float baseDamping,
            float brittleness,
            bool canBrittleFracture,
            float fractureStressThresholdMpa,
            float restitution,
            bool isLiquid,
            float defaultHardness,
            float defaultResonance,
            float defaultRoughness,
            float defaultUnevenness,
            ModalMode[] modes,
            float porosity = 0.0f,
            float viscoelasticLoss = 0.0f,
            float granularity = 0.0f)
        {
            Id = id;
            Category = category;
            DisplayNameJa = displayNameJa;
            SummaryJa = summaryJa;
            ColorR = colorR;
            ColorG = colorG;
            ColorB = colorB;
            YoungsModulusGpa = youngsModulusGpa;
            DensityKgM3 = densityKgM3;
            BaseFrequencyHz = baseFrequencyHz;
            BaseDamping = baseDamping;
            Brittleness = brittleness;
            CanBrittleFracture = canBrittleFracture;
            FractureStressThresholdMpa = fractureStressThresholdMpa;
            Restitution = restitution;
            IsLiquid = isLiquid;
            DefaultHardness = defaultHardness;
            DefaultResonance = defaultResonance;
            DefaultRoughness = defaultRoughness;
            DefaultUnevenness = defaultUnevenness;
            Modes = modes;
            Porosity = porosity;
            ViscoelasticLoss = viscoelasticLoss;
            Granularity = granularity;
        }
    }

    public sealed class ScenePresetInfo
    {
        public string Name { get; }
        public string DescriptionJa { get; }
        public Func<PhysSESceneState> Factory { get; }

        public ScenePresetInfo(string name, string descriptionJa, Func<PhysSESceneState> factory)
        {
            Name = name;
            DescriptionJa = descriptionJa;
            Factory = factory;
        }
    }

    /// <summary>
    /// 石・金属（鉄・アルミ・真鍮・金・銀・銅）・木・水・柔軟/多孔質（ゴム・土砂・草葉・布）・その他の全19種の物理材質データと標準プリセット。
    /// </summary>
    public static class MaterialLibrary
    {
        private static readonly Dictionary<MaterialId, MaterialDefinition> _map;
        private static readonly List<MaterialDefinition> _ordered;

        static MaterialLibrary()
        {
            _ordered = new List<MaterialDefinition>
            {
                // --- 石 (4種) ---
                new MaterialDefinition(
                    MaterialId.Concrete, MaterialCategory.Stone,
                    "石：コンクリート", "硬く内部減衰の大きいコンクリート。床・壁・舗装面の打撃や足音に。",
                    0.58f, 0.59f, 0.60f,
                    30f, 2400f, 430f, 32.0f, 0.50f, true, 40.0f, 0.42f, false, 0.78f, 0.22f, 0.68f, 0.25f,
                    BuildModes(26, 1.0f, 1.33f, 0.65f, 1.38f, seed: 104),
                    porosity: 0.14f, viscoelasticLoss: 0.08f, granularity: 0.22f),

                new MaterialDefinition(
                    MaterialId.Granite, MaterialCategory.Stone,
                    "石：御影石（硬い石）", "重く硬い岩石。カツンと澄んだ高域と重みのある低域。",
                    0.50f, 0.52f, 0.56f,
                    55f, 2700f, 520f, 18.0f, 0.40f, true, 140.0f, 0.56f, false, 0.85f, 0.35f, 0.55f, 0.20f,
                    BuildModes(28, 1.0f, 1.38f, 0.72f, 1.15f, seed: 101)),

                new MaterialDefinition(
                    MaterialId.Sandstone, MaterialCategory.Stone,
                    "石：砂岩（ザラついた石）", "内部減衰が大きく乾いた質感。摩擦音や足音に向く。",
                    0.72f, 0.63f, 0.48f,
                    18f, 2200f, 360f, 34.0f, 0.70f, true, 8.0f, 0.30f, false, 0.62f, 0.20f, 0.85f, 0.55f,
                    BuildModes(26, 1.0f, 1.29f, 0.58f, 1.45f, seed: 102)),

                new MaterialDefinition(
                    MaterialId.Pebble, MaterialCategory.Stone,
                    "石：小石・玉石", "高音寄りでコロコロした軽快な石の音。水面落下にも最適。",
                    0.60f, 0.62f, 0.64f,
                    48f, 2600f, 920f, 24.0f, 0.35f, true, 160.0f, 0.58f, false, 0.80f, 0.42f, 0.35f, 0.18f,
                    BuildModes(26, 1.0f, 1.44f, 0.85f, 1.10f, seed: 103)),

                // --- 金属 (6種：延性金属のため脆性破壊しない) ---
                new MaterialDefinition(
                    MaterialId.Steel, MaterialCategory.Metal,
                    "金属：鉄・スチール", "硬く鋭い金属打撃音。塊・球らしい締まった余韻。",
                    0.66f, 0.71f, 0.78f,
                    200f, 7850f, 640f, 14.0f, 0.0f, false, float.PositiveInfinity, 0.62f, false, 0.92f, 0.40f, 0.20f, 0.0f,
                    BuildMetallicModes(32, 1.0f, seed: 201)),

                new MaterialDefinition(
                    MaterialId.Aluminum, MaterialCategory.Metal,
                    "金属：アルミ（軽金属）", "軽く明るいキンとした音。素早く収束する軽金属の響き。",
                    0.78f, 0.82f, 0.86f,
                    69f, 2700f, 890f, 18.5f, 0.0f, false, float.PositiveInfinity, 0.54f, false, 0.76f, 0.36f, 0.22f, 0.0f,
                    BuildMetallicModes(30, 1.0f, seed: 202)),

                new MaterialDefinition(
                    MaterialId.BrassBell, MaterialCategory.Metal,
                    "金属：真鍮・鐘", "調和の取れた美しい金属共鳴。チャイム・鈴・鐘に最適。",
                    0.86f, 0.70f, 0.32f,
                    105f, 8500f, 540f, 3.8f, 0.0f, false, float.PositiveInfinity, 0.58f, false, 0.80f, 0.78f, 0.12f, 0.0f,
                    BuildBellModes()),

                new MaterialDefinition(
                    MaterialId.Gold, MaterialCategory.Metal,
                    "金属：金（ゴールド）", "高密度で重く低い金属音。内部損失が大きく落ち着いた短い余韻。",
                    0.96f, 0.78f, 0.24f,
                    79f, 19300f, 310f, 16.5f, 0.0f, false, float.PositiveInfinity, 0.34f, false, 0.58f, 0.34f, 0.14f, 0.0f,
                    BuildWarmMetallicModes(28, 1.0f, seed: 204)),

                new MaterialDefinition(
                    MaterialId.Silver, MaterialCategory.Metal,
                    "金属：銀（シルバー）", "澄んだ透明感のある中高域。内部損失に応じた自然で締まった銀の響き。",
                    0.88f, 0.90f, 0.94f,
                    83f, 10490f, 480f, 12.0f, 0.0f, false, float.PositiveInfinity, 0.56f, false, 0.72f, 0.46f, 0.12f, 0.0f,
                    BuildSilverModes(30, seed: 205)),

                new MaterialDefinition(
                    MaterialId.Copper, MaterialCategory.Metal,
                    "金属：銅（カッパー）", "中低域に芯があり温かく締まった金属音。銅板・銅パイプの響き。",
                    0.84f, 0.47f, 0.30f,
                    117f, 8960f, 455f, 15.5f, 0.0f, false, float.PositiveInfinity, 0.42f, false, 0.68f, 0.38f, 0.18f, 0.0f,
                    BuildWarmMetallicModes(28, 1.0f, seed: 206)),

                // --- 木 (3種) ---
                new MaterialDefinition(
                    MaterialId.HardwoodOak, MaterialCategory.Wood,
                    "木：硬木（オーク・堅木）", "コンッと芯のある乾いた打撃音。ドアノックや積木に。",
                    0.56f, 0.38f, 0.22f,
                    12f, 750f, 340f, 26.0f, 0.20f, true, 190.0f, 0.42f, false, 0.55f, 0.32f, 0.45f, 0.12f,
                    BuildWoodModes(24, seed: 301)),

                new MaterialDefinition(
                    MaterialId.SoftwoodCedar, MaterialCategory.Wood,
                    "木：軟木（杉・パイン）", "柔らかく温かみのある軽い木音。擦れ音も自然。",
                    0.74f, 0.56f, 0.36f,
                    7.5f, 420f, 250f, 38.0f, 0.22f, true, 190.0f, 0.32f, false, 0.38f, 0.25f, 0.62f, 0.22f,
                    BuildWoodModes(24, seed: 302)),

                new MaterialDefinition(
                    MaterialId.HollowWoodBox, MaterialCategory.Wood,
                    "木：中空の木箱", "箱鳴り（低域ボンド音）が強い木製ボックス・床・太鼓的響き。",
                    0.64f, 0.46f, 0.28f,
                    9.0f, 520f, 165f, 15.0f, 0.24f, true, 190.0f, 0.38f, false, 0.48f, 0.58f, 0.55f, 0.15f,
                    BuildHollowBoxModes()),

                // --- 水 (1種に統合：サイズ・形状・水深で水滴〜水たまり〜深い水まで連続変化) ---
                new MaterialDefinition(
                    MaterialId.Water, MaterialCategory.Water,
                    "水：水", "サイズ・形状・水深により、小さな水滴（ピチッ／ポチャン）から水たまり・深い水（バシャッ／ドボン）まで連続変化する水。",
                    0.20f, 0.62f, 0.88f,
                    2.2f, 1000f, 420f, 14.0f, 0.90f, false, float.PositiveInfinity, 0.05f, true, 0.22f, 0.50f, 0.05f, 0.0f,
                    BuildModes(16, 0.6f, 1.35f, 0.4f, 2.0f, seed: 401)),

                // --- 柔軟・多孔質 (4種) ---
                new MaterialDefinition(
                    MaterialId.Rubber, MaterialCategory.Soft,
                    "柔軟・多孔質：ゴム（靴底・弾性材）", "粘弾性減衰による低い踏圧音と弾性沈み込み。靴底・防振ゴムに最適。",
                    0.22f, 0.23f, 0.26f,
                    0.045f, 1150f, 115f, 145.0f, 0.0f, false, float.PositiveInfinity, 0.42f, false, 0.24f, 0.06f, 0.65f, 0.08f,
                    BuildSoftDampedModes(18, highCutBias: 1.55f, seed: 601),
                    porosity: 0.08f, viscoelasticLoss: 0.88f, granularity: 0.12f),

                new MaterialDefinition(
                    MaterialId.SoilSand, MaterialCategory.Soft,
                    "柔軟・多孔質：土・砂利土", "多孔質の地面。踏むとザクッと沈み込み、雨粒は柔らかな湿り地面音になる。",
                    0.54f, 0.42f, 0.29f,
                    0.060f, 1580f, 185f, 195.0f, 0.35f, false, float.PositiveInfinity, 0.14f, false, 0.28f, 0.04f, 0.92f, 0.58f,
                    BuildSoftDampedModes(18, highCutBias: 1.85f, seed: 602),
                    porosity: 0.86f, viscoelasticLoss: 0.72f, granularity: 0.92f),

                new MaterialDefinition(
                    MaterialId.FoliageLeaf, MaterialCategory.Soft,
                    "柔軟・多孔質：草木・落ち葉", "軽く薄い植物の葉・芝。水滴を柔らかく弾き、踏むとカササッと鳴る。",
                    0.34f, 0.58f, 0.26f,
                    0.090f, 360f, 320f, 175.0f, 0.0f, false, float.PositiveInfinity, 0.12f, false, 0.20f, 0.05f, 0.78f, 0.35f,
                    BuildSoftDampedModes(18, highCutBias: 1.35f, seed: 603),
                    porosity: 0.62f, viscoelasticLoss: 0.78f, granularity: 0.72f),

                new MaterialDefinition(
                    MaterialId.ClothFabric, MaterialCategory.Soft,
                    "柔軟・多孔質：布・生地", "高い気孔率と内部損失を持つ繊維素材。衣擦れ・テント・クッションに。",
                    0.76f, 0.72f, 0.68f,
                    0.018f, 320f, 140f, 225.0f, 0.0f, false, float.PositiveInfinity, 0.10f, false, 0.14f, 0.03f, 0.74f, 0.05f,
                    BuildSoftDampedModes(16, highCutBias: 2.15f, seed: 604),
                    porosity: 0.90f, viscoelasticLoss: 0.92f, granularity: 0.45f),

                // --- その他 (3種) ---
                new MaterialDefinition(
                    MaterialId.Glass, MaterialCategory.Other,
                    "その他：ガラス", "チリンと高く澄んだ響き。割れると大小の板状破片に砕け短く滑って止まる一般ガラス。",
                    0.74f, 0.91f, 0.95f,
                    70f, 2500f, 1150f, 12.0f, 0.95f, true, 16.0f, 0.48f, false, 0.88f, 0.45f, 0.08f, 0.0f,
                    BuildMetallicModes(30, 1.0f, seed: 501)),

                new MaterialDefinition(
                    MaterialId.TemperedGlass, MaterialCategory.Other,
                    "その他：強化ガラス", "割れにくいが高衝撃で臨界を超えると細かい粒状に一気に粉砕しジャラッと散乱する強化ガラス。",
                    0.62f, 0.86f, 0.96f,
                    72f, 2500f, 1220f, 11.0f, 0.98f, true, 22.0f, 0.54f, false, 0.92f, 0.45f, 0.06f, 0.0f,
                    BuildMetallicModes(30, 1.04f, seed: 503)),

                new MaterialDefinition(
                    MaterialId.HardPlastic, MaterialCategory.Other,
                    "その他：硬質プラスチック", "カチッとした短いアタック。ボタン・玩具・樹脂ケースに。",
                    0.82f, 0.80f, 0.84f,
                    3.2f, 1180f, 680f, 42.0f, 0.0f, false, float.PositiveInfinity, 0.52f, false, 0.78f, 0.22f, 0.18f, 0.0f,
                    BuildPlasticModes(24, seed: 502), viscoelasticLoss: 0.22f)
            };

            _readOnlyAll = new System.Collections.ObjectModel.ReadOnlyCollection<MaterialDefinition>(_ordered);
            _map = new Dictionary<MaterialId, MaterialDefinition>();
            foreach (var def in _ordered)
                _map[def.Id] = def;
        }

        private static readonly System.Collections.ObjectModel.ReadOnlyCollection<MaterialDefinition> _readOnlyAll;
        public static IReadOnlyList<MaterialDefinition> All => _readOnlyAll;

        public static MaterialDefinition Get(MaterialId id)
        {
            return _map.TryGetValue(id, out var def) ? def : _ordered[0];
        }

        private static ModalMode[] BuildModes(int count, float baseScale, float ratioStep, float decayGrow, float highDecayBias, int seed)
        {
            var rng = new DeterministicRng(seed);
            var modes = new ModalMode[count];
            float ratio = baseScale;
            for (int i = 0; i < count; i++)
            {
                float jitter = rng.Range(0.95f, 1.06f);
                float f = ratio * jitter;
                float g = (1.0f / (1.0f + i * 0.28f)) * rng.Range(0.55f, 1.25f);
                float d = (1.0f + i * 0.16f * decayGrow) * highDecayBias * rng.Range(0.85f, 1.25f);
                modes[i] = new ModalMode(f, g, d);
                ratio *= (1.0f + (ratioStep - 1.0f) * (0.45f / (1f + i * 0.18f)));
            }
            return modes;
        }

        private static ModalMode[] BuildMetallicModes(int count, float baseScale, int seed)
        {
            var rng = new DeterministicRng(seed);
            var modes = new ModalMode[count];
            // 金属は非整数次倍音が密に並び、高域もすぐには消えにくい
            float[] anchors = { 1.0f, 1.59f, 2.14f, 2.76f, 3.31f, 4.12f, 4.88f, 5.73f };
            for (int i = 0; i < count; i++)
            {
                float f = i < anchors.Length
                    ? anchors[i] * baseScale * rng.Range(0.985f, 1.015f)
                    : (anchors[anchors.Length - 1] + (i - anchors.Length + 1) * 0.68f) * baseScale * rng.Range(0.96f, 1.04f);
                float g = (1.0f / (1.0f + i * 0.16f)) * rng.Range(0.65f, 1.25f);
                float d = (0.85f + i * 0.22f) * rng.Range(0.85f, 1.20f);
                modes[i] = new ModalMode(f, g, d);
            }
            return modes;
        }

        private static ModalMode[] BuildWarmMetallicModes(int count, float baseScale, int seed)
        {
            var rng = new DeterministicRng(seed);
            var modes = new ModalMode[count];
            // 金・銅：基本〜中低次モードに厚みを持ち、高次倍音が滑らかに早く減衰する温かい金属特性
            float[] anchors = { 1.0f, 1.49f, 2.02f, 2.63f, 3.18f, 3.89f, 4.55f, 5.30f };
            for (int i = 0; i < count; i++)
            {
                float f = i < anchors.Length
                    ? anchors[i] * baseScale * rng.Range(0.988f, 1.012f)
                    : (anchors[anchors.Length - 1] + (i - anchors.Length + 1) * 0.62f) * baseScale * rng.Range(0.96f, 1.04f);
                float g = (i < 4 ? 1.08f : 0.85f) / (1.0f + i * 0.22f) * rng.Range(0.75f, 1.20f);
                float d = (0.88f + i * 0.30f) * rng.Range(0.90f, 1.15f);
                modes[i] = new ModalMode(f, g, d);
            }
            return modes;
        }

        private static ModalMode[] BuildSilverModes(int count, int seed)
        {
            var rng = new DeterministicRng(seed);
            var modes = new ModalMode[count];
            // 銀：銀貨・銀器のように澄んで高域まで綺麗に響くモード配列
            float[] anchors = { 1.0f, 1.72f, 2.38f, 3.12f, 3.94f, 4.78f, 5.65f, 6.55f };
            for (int i = 0; i < count; i++)
            {
                float f = i < anchors.Length
                    ? anchors[i] * rng.Range(0.990f, 1.010f)
                    : (anchors[anchors.Length - 1] + (i - anchors.Length + 1) * 0.74f) * rng.Range(0.97f, 1.03f);
                float g = (1.0f / (1.0f + i * 0.14f)) * rng.Range(0.75f, 1.20f);
                float d = (0.80f + i * 0.20f) * rng.Range(0.88f, 1.15f);
                modes[i] = new ModalMode(f, g, d);
            }
            return modes;
        }

        private static ModalMode[] BuildBellModes()
        {
            // 鐘・真鍮のクラシックなモーダル比率（ヒュー、プライム、ティアース、クイント、ノミナル、オクターブ群）
            float[] ratios =
            {
                0.50f, 1.00f, 1.20f, 1.50f, 2.00f, 2.40f, 2.98f, 3.56f,
                4.08f, 4.72f, 5.44f, 6.18f, 7.05f, 8.12f, 9.20f, 10.45f,
                11.8f, 13.2f, 14.9f, 16.5f
            };
            float[] gains =
            {
                0.65f, 1.00f, 0.85f, 0.72f, 0.90f, 0.55f, 0.48f, 0.40f,
                0.36f, 0.28f, 0.24f, 0.20f, 0.17f, 0.14f, 0.11f, 0.09f,
                0.07f, 0.06f, 0.05f, 0.04f
            };
            var modes = new ModalMode[ratios.Length];
            for (int i = 0; i < ratios.Length; i++)
            {
                modes[i] = new ModalMode(ratios[i], gains[i], 0.55f + i * 0.12f);
            }
            return modes;
        }

        private static ModalMode[] BuildPlasticModes(int count, int seed)
        {
            var rng = new DeterministicRng(seed);
            var modes = new ModalMode[count];
            // 等方性硬質ポリマー（ABS/PC/POM）：中〜中高域の板・シェルモードが明瞭に立ち上がり、粘弾性内部損失で高次ほど速く減衰
            float[] anchors = { 1.0f, 1.56f, 2.24f, 2.98f, 3.82f, 4.75f, 5.80f };
            for (int i = 0; i < count; i++)
            {
                float f = i < anchors.Length
                    ? anchors[i] * rng.Range(0.97f, 1.03f)
                    : (anchors[anchors.Length - 1] + (i - anchors.Length + 1) * 0.82f) * rng.Range(0.95f, 1.05f);
                float midEmphasis = (i >= 1 && i <= 4) ? 1.18f : 0.88f;
                float g = (midEmphasis / (1.0f + i * 0.26f)) * rng.Range(0.75f, 1.15f);
                float d = (1.15f + i * 0.42f) * rng.Range(0.88f, 1.15f);
                modes[i] = new ModalMode(f, g, d);
            }
            return modes;
        }

        private static ModalMode[] BuildWoodModes(int count, int seed)
        {
            var rng = new DeterministicRng(seed);
            var modes = new ModalMode[count];
            // 木材は低次の1〜4次が支配的で高域の減衰が速い
            float[] lowAnchors = { 1.0f, 1.48f, 2.05f, 2.71f, 3.42f };
            for (int i = 0; i < count; i++)
            {
                float f = i < lowAnchors.Length
                    ? lowAnchors[i] * rng.Range(0.96f, 1.04f)
                    : (3.6f + (i - lowAnchors.Length) * 0.72f) * rng.Range(0.94f, 1.06f);
                float g = (1.0f / (1.0f + i * 0.34f)) * rng.Range(0.6f, 1.2f);
                float d = (0.9f + i * 0.24f) * rng.Range(0.85f, 1.2f);
                modes[i] = new ModalMode(f, g, d);
            }
            return modes;
        }

        private static ModalMode[] BuildHollowBoxModes()
        {
            float[] ratios =
            {
                0.72f, 1.00f, 1.33f, 1.68f, 2.12f, 2.58f, 3.15f, 3.82f,
                4.50f, 5.25f, 6.10f, 7.00f, 8.10f, 9.30f, 10.6f, 12.0f,
                13.5f, 15.1f, 16.8f, 18.6f
            };
            var modes = new ModalMode[ratios.Length];
            for (int i = 0; i < ratios.Length; i++)
            {
                float g = (i < 3 ? 1.05f : 0.85f) / (1.0f + i * 0.25f);
                float d = 0.65f + i * 0.20f;
                modes[i] = new ModalMode(ratios[i], g, d);
            }
            return modes;
        }

        private static ModalMode[] BuildSoftDampedModes(int count, float highCutBias, int seed)
        {
            var rng = new DeterministicRng(seed);
            var modes = new ModalMode[count];
            float ratio = 0.88f;
            for (int i = 0; i < count; i++)
            {
                float f = ratio * rng.Range(0.92f, 1.09f);
                float g = (1.0f / (1.0f + i * 0.52f)) * rng.Range(0.65f, 1.15f);
                float d = (1.15f + i * 0.42f * highCutBias) * rng.Range(0.88f, 1.18f);
                modes[i] = new ModalMode(f, g, d);
                ratio += 0.26f + i * 0.04f;
            }
            return modes;
        }
    }

    public static class ScenePresetLibrary
    {
        public static IReadOnlyList<ScenePresetInfo> Presets { get; } = new List<ScenePresetInfo>
        {
            new ScenePresetInfo(
                "鉄球 × 御影石（衝突）",
                "鉄のボールが硬い石床にコツンとぶつかる定番のテスト音。",
                () => CreateBase(
                    "鉄球 × 御影石（衝突）",
                    MaterialId.Steel, ShapeKind.Sphere, new Vec3(-0.90f, 0.75f, 0f), new Vec3(3.60f, -1.80f, 0.22f), 0.22f, false,
                    MaterialId.Granite, ShapeKind.Box, new Vec3(0.45f, 0.425f, 0f), Vec3.Zero, 0.85f, true,
                    InteractionMode.Impact, enableImpact: true, enableFriction: false, enableDebris: true, debrisAmt: 0.18f, duration: 1.2f, slideDuration: 0.35f)),

            new ScenePresetInfo(
                "木の箱を床で引きずる（摩擦）",
                "木箱が硬木の床の上をズズッと滑る摩擦＋微振動音。",
                () =>
                {
                    var st = CreateBase(
                        "木の箱を床で引きずる（摩擦）",
                        MaterialId.HollowWoodBox, ShapeKind.Box, new Vec3(-0.70f, 0.448f, -0.09f), new Vec3(0.7863101f, -0.0357413664f, 0.142965466f), 0.381f, false,
                        MaterialId.HardwoodOak, ShapeKind.Plate, new Vec3(0.0f, 0.130f, 0f), Vec3.Zero, 1.60f, true,
                        InteractionMode.Friction, enableImpact: false, enableFriction: true, enableDebris: false, debrisAmt: 0.2f, duration: 1.5f, slideDuration: 0.55f);
                    st.BodyA.Hardness = 0.407f;
                    st.BodyA.Resonance = 0.127f;
                    st.BodyA.Roughness = 0.307f;
                    st.BodyA.Unevenness = 0.0f;
                    st.BodyA.WaterDepth = 0.25f;
                    st.BodyB.Hardness = 0.741f;
                    st.BodyB.Resonance = 0.0f;
                    st.BodyB.Roughness = 0.651f;
                    st.BodyB.Unevenness = 0.063f;
                    st.BodyB.WaterDepth = 0.25f;
                    st.Room.EnableFloor = true;
                    return st;
                }),

            new ScenePresetInfo(
                "ガラスが砕け散る（衝突＋破片）",
                "硬い石にガラスがぶつかり、破片が床に飛び散り落ちる音。",
                () => CreateBase(
                    "ガラスが砕け散る（衝突＋破片）",
                    MaterialId.Glass, ShapeKind.Plate, new Vec3(-0.60f, 0.95f, 0.12f), new Vec3(2.84f, -2.72f, -0.62f), 0.32f, false,
                    MaterialId.Granite, ShapeKind.Box, new Vec3(0.15f, 0.450f, 0f), Vec3.Zero, 0.90f, true,
                    InteractionMode.Impact, enableImpact: true, enableFriction: false, enableDebris: true, debrisAmt: 0.95f, duration: 1.9f, slideDuration: 0.35f)),

            new ScenePresetInfo(
                "小石を水たまりに落とす（浅い水＋しぶき）",
                "浅い水たまりに小石が落ち、軽快に水しぶきが弾ける音。",
                () =>
                {
                    var st = CreateBase(
                        "小石を水たまりに落とす（浅い水＋しぶき）",
                        MaterialId.Pebble, ShapeKind.Sphere, new Vec3(-0.15f, 1.15f, 0f), new Vec3(0.78f, -3.30f, 0.36f), 0.16f, false,
                        MaterialId.Water, ShapeKind.WaterPool, new Vec3(0f, 0.06f, 0f), Vec3.Zero, 1.50f, true,
                        InteractionMode.Impact, enableImpact: true, enableFriction: false, enableDebris: true, debrisAmt: 0.80f, duration: 1.6f, slideDuration: 0.35f);
                    st.BodyB.WaterDepth = 0.10f;
                    st.BodyB.Resonance = 0.38f;
                    return st;
                }),

            new ScenePresetInfo(
                "真鍮の鐘を鳴らす（金属共鳴）",
                "鉄のハンマーが真鍮の鐘を叩き、澄んだ余韻が長く響く音。",
                () => CreateBase(
                    "真鍮の鐘を鳴らす（金属共鳴）",
                    MaterialId.Steel, ShapeKind.Sphere, new Vec3(-0.85f, 0.95f, 0f), new Vec3(2.54f, 0f, 0.26f), 0.14f, false,
                    MaterialId.BrassBell, ShapeKind.Cylinder, new Vec3(0.05f, 0.95f, 0f), Vec3.Zero, 0.42f, true,
                    InteractionMode.Impact, enableImpact: true, enableFriction: false, enableDebris: false, debrisAmt: 0f, duration: 2.6f, slideDuration: 0.35f)),

            new ScenePresetInfo(
                "VRChat ドアノック（硬木）",
                "VRChat ギミック向け。反響なしのドライで芯のある木製ノック音。",
                () =>
                {
                    var st = CreateBase(
                        "VRChat ドアノック（硬木）",
                        MaterialId.HardwoodOak, ShapeKind.Sphere, new Vec3(-1.42694569f, 1.19206321f, 0f), new Vec3(2.19f, -0.22f, 0.18f), 0.254f, false,
                        MaterialId.HollowWoodBox, ShapeKind.Plate, new Vec3(0.08f, 1.10f, 0f), Vec3.Zero, 1.76f, true,
                        InteractionMode.Impact, enableImpact: true, enableFriction: false, enableDebris: false, debrisAmt: 0f, duration: 0.9f, slideDuration: 0.25f);
                    st.BodyA.Hardness = 0.55f;
                    st.BodyA.Resonance = 0.32f;
                    st.BodyA.Roughness = 0.45f;
                    st.BodyA.Unevenness = 0.0f;
                    st.BodyA.WaterDepth = 0.25f;
                    st.BodyB.Hardness = 0.48f;
                    st.BodyB.Resonance = 0.58f;
                    st.BodyB.Roughness = 0.55f;
                    st.BodyB.Unevenness = 0.15f;
                    st.BodyB.WaterDepth = 0.25f;
                    st.Room.EnableFloor = false;
                    return st;
                }),

            new ScenePresetInfo(
                "砂利の足音（小石×砂岩）",
                "靴底と砂岩・小石のざらついた踏み込み＋擦れ（改善予定ベース設定）。",
                () =>
                {
                    var st = CreateBase(
                        "砂利の足音（小石×砂岩）",
                        MaterialId.Sandstone, ShapeKind.Sphere, new Vec3(-0.35f, 0.50f, 0f), new Vec3(0.5096781f, -0.8919367f, 0.14f), 0.278f, false,
                        MaterialId.Sandstone, ShapeKind.Plate, new Vec3(0f, 0.112f, 0f), Vec3.Zero, 1.40f, true,
                        InteractionMode.ImpactAndSlide, enableImpact: false, enableFriction: true, enableDebris: false, debrisAmt: 0.70f, duration: 1.0f, slideDuration: 0.15f);
                    st.BodyA.Hardness = 0.603f;
                    st.BodyA.Resonance = 0.20f;
                    st.BodyA.Roughness = 0.741f;
                    st.BodyA.Unevenness = 0.0f;
                    st.BodyA.WaterDepth = 0.25f;
                    st.BodyB.Hardness = 0.62f;
                    st.BodyB.Resonance = 0.20f;
                    st.BodyB.Roughness = 0.709f;
                    st.BodyB.Unevenness = 0.873f;
                    st.BodyB.WaterDepth = 0.25f;
                    st.Room.EnableFloor = false;
                    return st;
                }),

            new ScenePresetInfo(
                "硬質プラのスイッチ音",
                "ボタンや樹脂製パーツがカチッと噛み合う短いクリック音。",
                () => CreateBase(
                    "硬質プラのスイッチ音",
                    MaterialId.HardPlastic, ShapeKind.Box, new Vec3(-0.30f, 0.85f, 0f), new Vec3(2.56f, -0.16f, 0.24f), 0.12f, false,
                    MaterialId.HardPlastic, ShapeKind.Box, new Vec3(0.05f, 0.85f, 0f), Vec3.Zero, 0.20f, true,
                    InteractionMode.Impact, enableImpact: true, enableFriction: false, enableDebris: false, debrisAmt: 0f, duration: 0.7f, slideDuration: 0.20f)),

            new ScenePresetInfo(
                "水滴 × 鉄板（しずく）",
                "1cmの水滴が鉄板に落ち、水撃と金属板の響き＋飛沫が鳴る最小単位音。",
                () => CreateBase(
                    "水滴 × 鉄板（しずく）",
                    MaterialId.Water, ShapeKind.Sphere, new Vec3(-0.12f, 0.85f, 0f), new Vec3(0.58f, -3.14f, 0.28f), 0.01f, false,
                    MaterialId.Steel, ShapeKind.Plate, new Vec3(0f, 0.08f, 0f), Vec3.Zero, 0.65f, true,
                    InteractionMode.Impact, enableImpact: true, enableFriction: false, enableDebris: true, debrisAmt: 0.55f, duration: 0.9f, slideDuration: 0.20f)),

            new ScenePresetInfo(
                "水滴 × 水たまり（ポチャン）",
                "しずくが水面に落ち、気泡の上昇とともにポチャンと響く自然な水滴音。",
                () =>
                {
                    var st = CreateBase(
                        "水滴 × 水たまり（ポチャン）",
                        MaterialId.Water, ShapeKind.Sphere, new Vec3(-0.08f, 0.90f, 0f), new Vec3(0.42f, -2.75f, 0.24f), 0.03f, false,
                        MaterialId.Water, ShapeKind.WaterPool, new Vec3(0f, 0.06f, 0f), Vec3.Zero, 1.20f, true,
                        InteractionMode.Impact, enableImpact: true, enableFriction: false, enableDebris: true, debrisAmt: 0.50f, duration: 1.0f, slideDuration: 0.20f);
                    st.BodyB.WaterDepth = 0.18f;
                    st.BodyB.Resonance = 0.55f;
                    return st;
                }),

            new ScenePresetInfo(
                "小石を深い水に落とす（ドボン）",
                "深い池や井戸へ小石が落ち、低い気泡共振と豊かな水中バブルが響く音。",
                () =>
                {
                    var st = CreateBase(
                        "小石を深い水に落とす（ドボン）",
                        MaterialId.Pebble, ShapeKind.Sphere, new Vec3(-0.15f, 1.20f, 0f), new Vec3(0.82f, -3.50f, 0.36f), 0.18f, false,
                        MaterialId.Water, ShapeKind.WaterPool, new Vec3(0f, 0.06f, 0f), Vec3.Zero, 1.60f, true,
                        InteractionMode.Impact, enableImpact: true, enableFriction: false, enableDebris: true, debrisAmt: 0.85f, duration: 1.8f, slideDuration: 0.35f);
                    st.BodyB.WaterDepth = 1.80f;
                    st.BodyB.Resonance = 0.82f;
                    return st;
                }),

            new ScenePresetInfo(
                "靴底ゴム × 土・砂利土（足音）",
                "ゴム靴底が土・砂利地面を踏み込み軽く蹴り出す自然な足音。",
                () =>
                {
                    var st = CreateBase(
                        "靴底ゴム × 土・砂利土（足音）",
                        MaterialId.Rubber, ShapeKind.Box, new Vec3(-0.22f, 0.34f, 0f), new Vec3(1.15f, -1.85f, 0.12f), 0.11f, false,
                        MaterialId.SoilSand, ShapeKind.Plate, new Vec3(0f, 0.112f, 0f), Vec3.Zero, 1.40f, true,
                        InteractionMode.ImpactAndSlide, enableImpact: true, enableFriction: true, enableDebris: false, debrisAmt: 0.25f, duration: 0.9f, slideDuration: 0.08f);
                    st.Simulation.ResonanceSuppression = 0.55f;
                    st.Room.EnableFloor = false;
                    return st;
                }),

            new ScenePresetInfo(
                "水滴 × 草葉（葉落ち雨粒）",
                "4.5mm の雨粒が柔らかい草葉に当たり、硬い板鳴りなくサッと弾ける音。",
                () =>
                {
                    var st = CreateBase(
                        "水滴 × 草葉（葉落ち雨粒）",
                        MaterialId.Water, ShapeKind.Sphere, new Vec3(-0.12f, 0.55f, 0f), new Vec3(0.72f, -5.80f, 0.32f), 0.0045f, false,
                        MaterialId.FoliageLeaf, ShapeKind.Plate, new Vec3(0f, 0.05f, 0f), Vec3.Zero, 0.35f, true,
                        InteractionMode.Impact, enableImpact: true, enableFriction: false, enableDebris: true, debrisAmt: 0.35f, duration: 0.7f, slideDuration: 0.15f);
                    st.Simulation.ResonanceSuppression = 0.65f;
                    st.Room.EnableFloor = false;
                    return st;
                }),

            new ScenePresetInfo(
                "水滴 × 土砂（地面の雨粒）",
                "6.5mm の大粒雨が多孔質な土面に落ち、鋭いクリックを抑えてしっとりと吸収される音。",
                () =>
                {
                    var st = CreateBase(
                        "水滴 × 土砂（地面の雨粒）",
                        MaterialId.Water, ShapeKind.Sphere, new Vec3(-0.14f, 0.60f, 0f), new Vec3(0.76f, -6.40f, 0.30f), 0.0065f, false,
                        MaterialId.SoilSand, ShapeKind.Plate, new Vec3(0f, 0.08f, 0f), Vec3.Zero, 0.80f, true,
                        InteractionMode.Impact, enableImpact: true, enableFriction: false, enableDebris: true, debrisAmt: 0.45f, duration: 0.7f, slideDuration: 0.15f);
                    st.Simulation.ResonanceSuppression = 0.45f;
                    st.Room.EnableFloor = false;
                    return st;
                })
        };

        private static PhysSESceneState CreateBase(
            string presetName,
            MaterialId matA, ShapeKind shapeA, Vec3 posA, Vec3 velA, float sizeA, bool staticA,
            MaterialId matB, ShapeKind shapeB, Vec3 posB, Vec3 velB, float sizeB, bool staticB,
            InteractionMode mode, bool enableImpact, bool enableFriction, bool enableDebris, float debrisAmt, float duration, float slideDuration = 0.45f)
        {
            var defA = MaterialLibrary.Get(matA);
            var defB = MaterialLibrary.Get(matB);

            var state = new PhysSESceneState
            {
                PresetName = presetName,
                BodyA = new BodyParams
                {
                    Label = "物体 A",
                    Material = matA,
                    Shape = shapeA,
                    Position = posA,
                    Velocity = velA,
                    Size = sizeA,
                    Hardness = defA.DefaultHardness,
                    Resonance = defA.DefaultResonance,
                    Roughness = defA.DefaultRoughness,
                    Unevenness = defA.DefaultUnevenness,
                    IsStatic = staticA
                },
                BodyB = new BodyParams
                {
                    Label = "物体 B",
                    Material = matB,
                    Shape = shapeB,
                    Position = posB,
                    Velocity = velB,
                    Size = sizeB,
                    Hardness = defB.DefaultHardness,
                    Resonance = defB.DefaultResonance,
                    Roughness = defB.DefaultRoughness,
                    Unevenness = defB.DefaultUnevenness,
                    IsStatic = staticB
                },
                Microphone = new MicrophoneParams
                {
                    Position = new Vec3(0f, 1.35f, -2.35f),
                    YawDeg = 0f,
                    PitchDeg = -14f,
                    StereoWidth = 0f
                },
                Room = new RoomParams
                {
                    Dimensions = new Vec3(6.0f, 3.2f, 6.0f),
                    Absorption = 0.35f,
                    EnableReverb = false
                },
                Simulation = new SimulationOptions
                {
                    Mode = mode,
                    EnableImpact = enableImpact,
                    EnableFriction = enableFriction,
                    EnableDebrisOrSplash = enableDebris,
                    DebrisAmount = debrisAmt,
                    SlideDurationSec = slideDuration,
                    DurationSec = duration,
                    Seed = 1024
                }
            };

            state.ApplyUsagePreset(ExportUsagePreset.VRChatSpatialMonoDry);
            return state;
        }
    }
}
