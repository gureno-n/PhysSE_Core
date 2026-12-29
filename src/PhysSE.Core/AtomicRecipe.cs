using System;
using System.Collections.Generic;

namespace PhysSE.Core
{
    /// <summary>
    /// LLM 汎用レシピを構成する 14 種のハイブリッド原子音響プリミティブ（DSP 8種＋実物理素材 2種＋機構 4種）。
    /// 既存プリセットに存在しない未知の音（SF・ファンタジー・日常フォーリー等）を
    /// 最小トークンのタイムライン構造でリアルタイム合成するための基底要素。
    /// </summary>
    public enum AtomicPrimitiveKind
    {
        /// <summary>0.4〜8ms の超短トランジェント（スイッチ・ラッチ・火花・歯噛み）。</summary>
        HardClick = 0,
        /// <summary>最大6モードの減衰共鳴体（金属・木・ガラス・結晶・鐘・筐体）。</summary>
        ModalBody = 1,
        /// <summary>帯域スイープ付き表面摩擦・スティックスリップ（錆蝶番・擦れ・抜刀・布）。</summary>
        FrictionSlide = 2,
        /// <summary>気流ノイズ＋カルマン渦ホイッスル（風切り・スイング・蒸気・プラズマ唸り）。</summary>
        VortexTone = 3,
        /// <summary>非対称 Friedlander 衝撃波＋低域ピッチドロップ（爆発・打撃・扉閉・重低音）。</summary>
        ShockPulse = 4,
        /// <summary>Minnaert 型高速ピッチスイープ共鳴（気泡・水滴・レーザー・UI ブリップ）。</summary>
        BubbleChirp = 5,
        /// <summary>ポアソン〜準周期の微小粒子列（炭酸泡・ジッパー歯・焚き火・砂利・電弧）。</summary>
        GrainBurst = 6,
        /// <summary>倍音・FM・SVF 搭載の汎用トーン発振器（SF チャージ・シールド・警報・魔法）。</summary>
        TonalOsc = 7,
        /// <summary>既存 MaterialLibrary + ModalSynthesizer を直接呼び出す実物理剛体衝突（鉄・木・石・ガラス等）。</summary>
        MaterialImpact = 8,
        /// <summary>既存 MaterialLibrary + FrictionSynthesizer を直接呼び出す実物理粗面摩擦・軋み（錆鉄門・木擦れ等）。</summary>
        MaterialFriction = 9,
        /// <summary>機構ラッチ・カム・ストップ衝撃（超急峻ハードクリック＋微小バウンス＋過減衰筐体質量）。</summary>
        MechLatch = 10,
        /// <summary>高速金属レール・ピストン・シリンダー摺動（狭い共振ピークのない乾いた広帯域金属擦れ）。</summary>
        RailSlide = 11,
        /// <summary>実物理 Modal 歯車クリック連打（金庫ダイヤル・ゼンマイ巻き・クロスボウ弦引き・チェーン）。</summary>
        RatchetTrain = 12,
        /// <summary>分散チャープ金属コイルバネ共鳴（リコイルスプリング・バネ罠・ドアストッパー・張力解放）。</summary>
        CoilSpring = 13,
        /// <summary>回転体・往復体の同期多次数励振＋固定筐体シェル共鳴（材質B・実寸B固定フォルマント放射）。</summary>
        RotorHousing = 14
    }

    /// <summary>
    /// 汎用レシピ内の 1 タイムラインレイヤー（フラット・省略可能設計）。
    /// </summary>
    [Serializable]
    public sealed class AtomicLayer
    {
        /// <summary>使用する原子プリミティブ種別。</summary>
        public AtomicPrimitiveKind Kind = AtomicPrimitiveKind.ModalBody;
        /// <summary>開始時刻 [秒]。</summary>
        public float TimeSec = 0f;
        /// <summary>持続時間 [秒]。</summary>
        public float DurationSec = 0.25f;
        /// <summary>レイヤー音量（線形 0.0〜3.0）。</summary>
        public float Gain = 0.8f;
        /// <summary>ステレオ定位 (-1.0=左, 0.0=中央, +1.0=右)。</summary>
        public float Pan = 0f;

        /// <summary>開始中心周波数 [Hz]（負値または 0 以下で各プリミティブ既定・物理自動算出）。</summary>
        public float FreqStartHz = -1f;
        /// <summary>終了中心周波数 [Hz]（0 以下の場合は FreqStartHz と同一または自動算出）。</summary>
        public float FreqEndHz = 0f;

        /// <summary>アタック／接触時間 [ms]（負値で各プリミティブ既定・物理自動算出）。</summary>
        public float AttackMs = -1f;
        /// <summary>減衰時間定数 [ms]（GrainBurst では 1 粒の長さ、HardClick では AttackMs 省略時の接触時間の基準、負値で自動）。</summary>
        public float DecayMs = -1f;
        /// <summary>フィルタ Q / 共鳴鋭さ (0.4〜32.0、負値で既定)。ModalBody では減衰時間倍率（Q=1.4 が従来値）。</summary>
        public float Q = -1f;

        /// <summary>非調和度 (0.0=調和倍音, 0.5=板・木, 1.0=金属鐘・結晶 / TonalOsc では FM 比、負値で各プリミティブ既定)。</summary>
        public float Inharmonicity = -1f;
        /// <summary>表面粗さ・ミクロザラつき／ノイズ配合 (0.0〜1.0、負値で素材デフォルト自動使用)。</summary>
        public float Roughness = -1f;
        /// <summary>表面の凹凸・マクロ起伏 (0.0〜1.0、負値で素材デフォルト自動使用)。</summary>
        public float Unevenness = -1f;
        /// <summary>非線形ドライブ・倍音飽和 (0.0〜1.0)。</summary>
        public float Drive = 0.0f;

        /// <summary>GrainBurst / RatchetTrain 開始時の発生密度 [回/秒]（負値で各プリミティブ既定）。</summary>
        public float RateStartHz = -1f;
        /// <summary>GrainBurst / RatchetTrain 終了時の発生密度 [回/秒]（0 以下の場合は RateStartHz と同一）。</summary>
        public float RateEndHz = 0f;
        /// <summary>GrainBurst / RatchetTrain の規則性 (0.0=完全ランダム/ポアソン, 1.0=規則的、負値で各プリミティブ既定)。</summary>
        public float Regularity = -1f;

        /// <summary>AM/FM 変調周波数 [Hz]（0 で無効）。</summary>
        public float ModRateHz = 0f;
        /// <summary>AM/FM 変調深さ (0.0〜1.0)。</summary>
        public float ModDepth = 0f;

        // --- ハイブリッド実物理素材レイヤー用 (MaterialImpact / MaterialFriction / 機構系) ---
        /// <summary>物体Aの実物理素材（MaterialLibrary 20素材）。</summary>
        public MaterialId MaterialA = MaterialId.Steel;
        /// <summary>物体Bの実物理素材（MaterialLibrary 20素材）。</summary>
        public MaterialId MaterialB = MaterialId.Steel;
        /// <summary>物体Aの形状。</summary>
        public ShapeKind ShapeA = ShapeKind.Plate;
        /// <summary>物体Bの形状。</summary>
        public ShapeKind ShapeB = ShapeKind.Box;
        /// <summary>物体Aの代表サイズ [mm] (1〜3000、負値で各プリミティブ既定)。</summary>
        public float SizeAMm = -1f;
        /// <summary>物体Bの代表サイズ [mm] (1〜3000、負値で各プリミティブ既定)。</summary>
        public float SizeBMm = -1f;
        /// <summary>従来の実効壁厚・板厚 [mm]。MaterialImpact での従来の A 側自動推定を含め互換性のため保持。</summary>
        public float WallThicknessMm = -1f;
        /// <summary>MaterialImpact の移動体 A (Box/Cylinder) の実効壁厚 [mm] (0.2〜500)。</summary>
        public float WallThicknessAMm = -1f;
        /// <summary>固定側 B の実効壁厚 [mm] (0.2〜500)。明示時は従来の WallThicknessMm より優先。</summary>
        public float WallThicknessBMm = -1f;

        internal bool HasExplicitWallA => MathEx.IsFinite(WallThicknessAMm) && WallThicknessAMm > 0f;
        internal bool HasExplicitWallB => MathEx.IsFinite(WallThicknessBMm) && WallThicknessBMm > 0f;
        internal float EffectiveWallThicknessB => HasExplicitWallB ? WallThicknessBMm : WallThicknessMm;
        /// <summary>初速または衝突相対速度 [m/s]（負値で各プリミティブ既定）。</summary>
        public float SpeedMs = -1f;
        /// <summary>運動終了時の終端相対速度 [m/s]（負値で SpeedMs 一定）。</summary>
        public float SpeedEndMs = -1f;
        /// <summary>法線接触荷重・予圧 (0〜1、負値で中立デフォルト 0.5)。</summary>
        public float NormalLoad = -1f;
        /// <summary>硬さ (0〜1、負値で素材デフォルト自動使用)。</summary>
        public float Hardness = -1f;
        /// <summary>共鳴長 (0〜1、負値で素材デフォルト自動使用)。</summary>
        public float Resonance = -1f;
        /// <summary>支持・拘束ダンピング (0.0=自由支持, 0.3=接地, 0.6=手持ち・ガイド保持, 0.85-1.0=強拘束; 負数で省略)</summary>
        public float SupportDecayMs = -1f;
        public float HardnessB = -1f, ResonanceB = -1f, RoughnessB = -1f, UnevennessB = -1f, SupportDecayBMs = -1f;

        public AtomicLayer Clone()
        {
            return new AtomicLayer
            {
                Kind = Kind,
                TimeSec = TimeSec,
                DurationSec = DurationSec,
                Gain = Gain,
                Pan = Pan,
                FreqStartHz = FreqStartHz,
                FreqEndHz = FreqEndHz,
                AttackMs = AttackMs,
                DecayMs = DecayMs,
                Q = Q,
                Inharmonicity = Inharmonicity,
                Roughness = Roughness,
                Unevenness = Unevenness,
                Drive = Drive,
                RateStartHz = RateStartHz,
                RateEndHz = RateEndHz,
                Regularity = Regularity,
                ModRateHz = ModRateHz,
                ModDepth = ModDepth,
                MaterialA = MaterialA,
                MaterialB = MaterialB,
                ShapeA = ShapeA,
                ShapeB = ShapeB,
                SizeAMm = SizeAMm,
                SizeBMm = SizeBMm,
                WallThicknessMm = WallThicknessMm,
                WallThicknessAMm = WallThicknessAMm,
                WallThicknessBMm = WallThicknessBMm,
                SpeedMs = SpeedMs,
                SpeedEndMs = SpeedEndMs,
                NormalLoad = NormalLoad,
                Hardness = Hardness,
                Resonance = Resonance,
                SupportDecayMs = SupportDecayMs,
                HardnessB = HardnessB,
                ResonanceB = ResonanceB,
                RoughnessB = RoughnessB,
                UnevennessB = UnevennessB,
                SupportDecayBMs = SupportDecayBMs
            };
        }
    }

    /// <summary>
    /// LLM またはゲームロジックが生成する汎用音響レシピ DTO。
    /// Pure C# (C# 9.0) で UnityEngine 非依存。
    /// </summary>
    [Serializable]
    public sealed class AtomicRecipe
    {
        public string Name = "Untitled Atomic Recipe";
        /// <summary>総尺 [秒]（0 以下の場合は全レイヤー終了時刻＋余韻から自動算出）。</summary>
        public float DurationSec = 0f;
        /// <summary>全体テンポ倍率 (0.25〜4.0)。大きいほど速い。</summary>
        public float TempoScale = 1.0f;
        /// <summary>全体ピッチ倍率 (0.25〜4.0)。ゲーム内の個体差バリエーション生成に有用。</summary>
        public float PitchScale = 1.0f;
        /// <summary>決定論的乱数シード。</summary>
        public int Seed = 1024;
        /// <summary>出力サンプルレート [Hz]。</summary>
        public int SampleRate = 48000;
        /// <summary>出力チャンネル数 (1=モノラル, 2=ステレオ)。</summary>
        public int Channels = 2;

        /// <summary>任意の 1D 音響管・筐体空洞共鳴（LengthM <= 0.002m でバイパス）。</summary>
        public CavityParams Cavity = new CavityParams();
        /// <summary>音源から観測点（マイク／耳）までの距離 [m]（既定 0.6m、0 以下で距離フィルタをバイパス）。</summary>
        public float ListenerDistanceM = 0.6f;
        /// <summary>任意の軽量ステレオ拡散リバーブ配合量 (0.0〜1.0)。</summary>
        public float ReverbMix = 0.0f;
        /// <summary>リバーブ残響時間 RT60 [秒] (0.15〜4.0)。</summary>
        public float ReverbRt60Sec = 0.8f;

        public bool AutoNormalize = true;
        public float TargetPeakDb = -1.0f;
        public bool TrimSilence = true;

        public List<AtomicLayer> Layers = new List<AtomicLayer>();
        /// <summary>Optional position-driven slider; independent from manually timed layers.</summary>
        public MechanismMotionRecipe SliderMotion;

        public AtomicRecipe Clone()
        {
            var copy = new AtomicRecipe
            {
                Name = Name,
                DurationSec = DurationSec,
                TempoScale = TempoScale,
                PitchScale = PitchScale,
                Seed = Seed,
                SampleRate = SampleRate,
                Channels = Channels,
                Cavity = (Cavity ?? new CavityParams()).Clone(),
                ListenerDistanceM = ListenerDistanceM,
                ReverbMix = ReverbMix,
                ReverbRt60Sec = ReverbRt60Sec,
                AutoNormalize = AutoNormalize,
                TargetPeakDb = TargetPeakDb,
                TrimSilence = TrimSilence,
                Layers = new List<AtomicLayer>(),
                SliderMotion = SliderMotion?.Clone()
            };

            if (Layers != null)
            {
                for (int i = 0; i < Layers.Count; i++)
                {
                    if (Layers[i] != null)
                        copy.Layers.Add(Layers[i].Clone());
                }
            }
            return copy;
        }
    }
}
