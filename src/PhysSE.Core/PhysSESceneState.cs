using System;
using System.Collections.Generic;

namespace PhysSE.Core
{
    public enum SynthesisMode
    {
        Single = 0,
        Compound = 1,
        Ambient = 2
    }

    public enum PhenomenonId
    {
        ContactFluid = 0,
        FlowingWater = 1,
        AirWind = 2,
        BalloonBurst = 3,
        FlameCombustion = 4,
        PaperSheet = 5,
        SpringRatchet = 6,
        SizzleCut = 7,
        CompoundAction = 8,
        AtomicRecipe = 9,
        InverseScene = 10
    }

    public enum CompoundActionKind
    {
        Custom = 0,
        KeyUnlock = 1,
        DoorOpenClose = 2,
        PageFlip = 3,
        VegetableChop = 4,
        FishSizzle = 5,
        GunCocking = 6,
        GunReload = 7,
        ClockworkWind = 8,
        SpringBoing = 9,
        PaperTear = 10
    }

    public enum CompoundStepKind
    {
        MetallicClick = 0,
        MetallicSlide = 1,
        StickSlipCreak = 2,
        WoodThud = 3,
        AirPuff = 4,
        RatchetBurst = 5,
        SpringTwang = 6,
        PaperFlip = 7
    }

    public enum MaterialCategory
    {
        Stone,
        Metal,
        Wood,
        Water,
        Soft,
        Other
    }

    public enum MaterialId
    {
        // 石
        Granite,
        Sandstone,
        Pebble,
        // 金属
        Steel,
        Aluminum,
        BrassBell,
        Gold,
        Silver,
        Copper,
        // 木
        HardwoodOak,
        SoftwoodCedar,
        HollowWoodBox,
        // 水
        Water,
        // その他
        Glass,
        HardPlastic,
        // 柔軟・多孔質
        Rubber,
        SoilSand,
        FoliageLeaf,
        ClothFabric,
        // 追加素材（既存 enum 値互換のため末尾配置）
        TemperedGlass,
        Concrete
    }

    public enum ShapeKind
    {
        Sphere,
        Box,
        Cylinder,
        Plate,
        WaterPool
    }

    public enum InteractionMode
    {
        Auto,
        Impact,
        Friction,
        ImpactAndSlide
    }

    public enum ExportUsagePreset
    {
        VRChatSpatialMonoDry,
        StandaloneStereoWet,
        Custom
    }

    public enum WavBitDepth
    {
        Pcm16 = 16,
        Pcm24 = 24,
        Float32 = 32
    }

    [Serializable]
    public sealed class CavityParams
    {
        /// <summary>1D 音響管・空洞の有効長 [m]。0.002m 以下でバイパス。</summary>
        public float LengthM = 0f;
        /// <summary>管内減衰・高域吸収 (0.0〜1.0)。高いほど共鳴が早く減衰し暗くなる。</summary>
        public float Damping = 0.35f;
        /// <summary>開口端放射の明るさ (0.0〜1.0)。高いほど高域放射が強まる。</summary>
        public float ApertureBrightness = 0.5f;
        /// <summary>空洞共鳴のウェット配合量 (0.0〜1.0)。</summary>
        public float WetMix = 0.75f;

        public CavityParams Clone()
        {
            return new CavityParams
            {
                LengthM = LengthM,
                Damping = Damping,
                ApertureBrightness = ApertureBrightness,
                WetMix = WetMix
            };
        }
    }

    [Serializable]
    public sealed class CombustionParams
    {
        /// <summary>解放エネルギー [J]。大きいほどスペクトル重心が低く重低音寄りで大振幅になる。</summary>
        public float ReleaseEnergyJ = 120f;
        /// <summary>開始時の燃焼パルスレート [Hz]。Start/End 共に 0.01Hz 以下で単発モード。</summary>
        public float PulseRateStartHz = 0f;
        /// <summary>終了時の燃焼パルスレート [Hz]。連続モード時に Start -> End へ滑らかにスイープ。</summary>
        public float PulseRateEndHz = 0f;
        /// <summary>パルスの規則性 (0.0=ポアソンランダム/焚き火, 0.85〜1.0=準周期/エンジン・パルスジェット)。</summary>
        public float Regularity = 0f;
        /// <summary>膨張・正圧持続時間 [ms]。衝撃波のパルス幅と低域衝撃に連動。</summary>
        public float ExpansionMs = 18f;
        /// <summary>乱流燃焼ノイズ（火炎の空気成分）の配合量 (0.0〜1.0)。</summary>
        public float TurbulenceMix = 0.35f;
        /// <summary>膨張パルス（Friedlander 衝撃波＋低域パフ）の配合量 (0.0〜1.0)。他を0で単体生成可。</summary>
        public float PulseMix = 1.0f;
        /// <summary>クラックル（パチパチ・裂開高域）の配合量 (0.0〜1.0)。他を0で単体生成可。</summary>
        public float CrackleMix = 1.0f;

        public CombustionParams Clone()
        {
            return new CombustionParams
            {
                ReleaseEnergyJ = ReleaseEnergyJ,
                PulseRateStartHz = PulseRateStartHz,
                PulseRateEndHz = PulseRateEndHz,
                Regularity = Regularity,
                ExpansionMs = ExpansionMs,
                TurbulenceMix = TurbulenceMix,
                PulseMix = PulseMix,
                CrackleMix = CrackleMix
            };
        }
    }

    [Serializable]
    public sealed class AirWindParams
    {
        /// <summary>開始時の相対風速 [m/s] (0.5〜100)。</summary>
        public float WindSpeedStartMs = 15f;
        /// <summary>終了時の相対風速 [m/s] (0.5〜100)。</summary>
        public float WindSpeedEndMs = 15f;
        /// <summary>障害物・隙間・電線などの代表寸法 [mm]。カルマン渦放出周波数を決定。</summary>
        public float ObstacleSizeMm = 45f;
        /// <summary>乱流強度 (0.0〜1.0)。低域ガスト・バタつき変調と渦鳴りの帯域幅を制御。</summary>
        public float Turbulence = 0.45f;
        /// <summary>非対称突風波（山と谷のうねり）の強さ (0.0=定常風, 0.65=自然な突風波, 1.0=強弱極大)。</summary>
        public float GustIntensity = 0.65f;
        /// <summary>気流ボディ（非対称ガスト波＋中低域風流）の配合量 (0.0〜1.0)。他を0で単体生成可。</summary>
        public float GustBodyMix = 1.0f;
        /// <summary>間欠的マルチカルマン渦（3系統エオルス音）の配合量 (0.0〜1.0)。他を0で単体生成可。</summary>
        public float VortexMix = 1.0f;
        /// <summary>低域風圧バフェッティング（突風ピーク時のボフッ/ゴォォ）の配合量 (0.0〜1.0)。他を0で単体生成可。</summary>
        public float BuffetingMix = 1.0f;
        /// <summary>葉のざわめきを加える量。0 は従来の風音合成。</summary>
        public float LeafRustleMix = 0f;
        public float LeafSizeMm = 65f;
        public float LeafDensity = 0.55f;

        public AirWindParams Clone()
        {
            return new AirWindParams
            {
                WindSpeedStartMs = WindSpeedStartMs,
                WindSpeedEndMs = WindSpeedEndMs,
                ObstacleSizeMm = ObstacleSizeMm,
                Turbulence = Turbulence,
                GustIntensity = GustIntensity,
                GustBodyMix = GustBodyMix,
                VortexMix = VortexMix,
                BuffetingMix = BuffetingMix,
                LeafRustleMix = LeafRustleMix,
                LeafSizeMm = LeafSizeMm,
                LeafDensity = LeafDensity
            };
        }
    }

    [Serializable]
    public sealed class PaperSheetParams
    {
        public float ThicknessMm = 0.12f;
        public float Stiffness = 0.55f;
        public float GestureSpeed = 1.0f;
        public int EventCount = 1;
        public float FrictionMix = 1.0f;
        public float SnapMix = 1.0f;
        public float FlutterMix = 1.0f;

        public PaperSheetParams Clone()
        {
            return new PaperSheetParams
            {
                ThicknessMm = ThicknessMm,
                Stiffness = Stiffness,
                GestureSpeed = GestureSpeed,
                EventCount = EventCount,
                FrictionMix = FrictionMix,
                SnapMix = SnapMix,
                FlutterMix = FlutterMix
            };
        }
    }

    [Serializable]
    public sealed class SpringRatchetParams
    {
        public float CoilSizeMm = 28f;
        public float Tension = 0.55f;
        public float TeethRateStartHz = 18f;
        public float TeethRateEndHz = 10f;
        public float RatchetMix = 1.0f;
        public float SpringMix = 0.5f;
        public float FrictionMix = 0.35f;

        public SpringRatchetParams Clone()
        {
            return new SpringRatchetParams
            {
                CoilSizeMm = CoilSizeMm,
                Tension = Tension,
                TeethRateStartHz = TeethRateStartHz,
                TeethRateEndHz = TeethRateEndHz,
                RatchetMix = RatchetMix,
                SpringMix = SpringMix,
                FrictionMix = FrictionMix
            };
        }
    }

    [Serializable]
    public sealed class SizzleCutParams
    {
        public float Intensity = 0.7f;
        public float Crispness = 0.65f;
        public float PopRateHz = 85f;
        public int ChopCount = 3;
        public float TempoScale = 1.0f;
        public float SizzleMix = 0f;
        public float SteamMix = 0f;
        public float CutMix = 1.0f;
        public float BoardImpactMix = 0.85f;

        public SizzleCutParams Clone()
        {
            return new SizzleCutParams
            {
                Intensity = Intensity,
                Crispness = Crispness,
                PopRateHz = PopRateHz,
                ChopCount = ChopCount,
                TempoScale = TempoScale,
                SizzleMix = SizzleMix,
                SteamMix = SteamMix,
                CutMix = CutMix,
                BoardImpactMix = BoardImpactMix
            };
        }
    }

    [Serializable]
    public sealed class CompoundActionStep
    {
        public float TimeSec = 0f;
        public float DurationSec = 0.08f;
        public CompoundStepKind Kind = CompoundStepKind.MetallicClick;
        public float PitchHz = 1800f;
        public float Intensity = 1.0f;
        public float Damping = 0.5f;
        public float SpeedStart = 1.0f;
        public float SpeedEnd = 1.0f;

        public CompoundActionStep Clone()
        {
            return new CompoundActionStep
            {
                TimeSec = TimeSec,
                DurationSec = DurationSec,
                Kind = Kind,
                PitchHz = PitchHz,
                Intensity = Intensity,
                Damping = Damping,
                SpeedStart = SpeedStart,
                SpeedEnd = SpeedEnd
            };
        }
    }

    [Serializable]
    public sealed class CompoundActionParams
    {
        public CompoundActionKind ActionType = CompoundActionKind.KeyUnlock;
        public float TempoScale = 1.0f;
        public float ForceScale = 1.0f;
        public float Tightness = 0.5f;
        public int RepeatCount = 0; // 0 = preset default, 1–10 = explicit repeat count
        public List<CompoundActionStep> Steps = new List<CompoundActionStep>();

        public CompoundActionParams Clone()
        {
            var copy = new CompoundActionParams
            {
                ActionType = ActionType,
                TempoScale = TempoScale,
                ForceScale = ForceScale,
                Tightness = Tightness,
                RepeatCount = RepeatCount,
                Steps = new List<CompoundActionStep>()
            };
            if (Steps != null)
            {
                for (int i = 0; i < Steps.Count; i++)
                    if (Steps[i] != null) copy.Steps.Add(Steps[i].Clone());
            }
            return copy;
        }
    }

    [Serializable]
    public sealed class BodyParams
    {
        public string Label = "物体";
        public MaterialId Material = MaterialId.Steel;
        public ShapeKind Shape = ShapeKind.Sphere;
        public Vec3 Position = Vec3.Zero;
        public Vec3 Velocity = Vec3.Zero;
        /// <summary>大きさ (0.001m〜3.0m 程度)。小さいほど高音、大きいほど低音。</summary>
        public float Size = 0.25f;
        /// <summary>X方向サイズ (m)。0以下のときは Size と同一として扱う。</summary>
        public float SizeX = 0f;
        /// <summary>Y方向サイズ (m)。0以下のときは Size（WaterPool は高さ0.06m相当）として扱う。</summary>
        public float SizeY = 0f;
        /// <summary>Z方向サイズ (m)。0以下のときは Size と同一として扱う。</summary>
        public float SizeZ = 0f;
        /// <summary>硬さ (0.0〜1.0)。高いほどアタックが鋭く高域が増える。</summary>
        public float Hardness = 0.65f;
        /// <summary>響き・余韻 (0.0〜1.0)。高いほど減衰が長く残る。</summary>
        public float Resonance = 0.55f;
        /// <summary>外部支持・拘束による余韻減衰時間 T60 [ms] (&lt;0 または ∞ = 自由支持/制振なし, 0 = 余韻ゼロ/完全制振, 10-25 = 締結固定, 35-80 = 手持ち/ガイド, 120-300 = 机置き)</summary>
        public float SupportDecayMs = -1f;
        /// <summary>表面のザラザラ感 (0.0〜1.0)。摩擦音の質感に影響。</summary>
        public float Roughness = 0.35f;
        /// <summary>表面の巨視的な凹凸・へこみ (0.0〜1.0)。物体Bのゴリゴリ摩擦・形状凹凸に影響。</summary>
        public float Unevenness = 0.0f;
        /// <summary>水深 (m)。水たまり (~0.06m) 〜 標準水面 (~0.25m) 〜 深い水 (~1.8m)。水素材でのみ有効。</summary>
        public float WaterDepth = 0.25f;
        /// <summary>薄肉中空構造の肉厚 (m)。0以下のときは中実ソリッドとして質量算出する。</summary>
        public float WallThicknessM = 0f;
        /// <summary>薄い長方形板の共鳴モデル。null は従来の共鳴。</summary>
        public PlateResonanceSettings PlateResonance = null;
        /// <summary>この物体に働く重力加速度 [m/s²] (0=無重力, 9.81=地球標準)。固定物(IsStatic=true)では無視される。</summary>
        public float Gravity = 9.81f;
        /// <summary>固定物（床・壁・水面など動かない側）。</summary>
        public bool IsStatic;

        public bool HasExplicitAxisSizeX => SizeX > 0f;
        public bool HasExplicitAxisSizeY => SizeY > 0f;
        public bool HasExplicitAxisSizeZ => SizeZ > 0f;
        public bool HasCustomAxisSizes => SizeX > 0f || SizeY > 0f || SizeZ > 0f;

        public float GetAxisSizeX() => MathEx.Clamp(SizeX > 0f ? SizeX : Size, 0.001f, 3.0f);

        public float GetAxisSizeY()
        {
            if (SizeY > 0f) return MathEx.Clamp(SizeY, 0.001f, 3.0f);
            return Shape == ShapeKind.WaterPool ? 0.06f : MathEx.Clamp(Size, 0.001f, 3.0f);
        }

        public float GetAxisSizeZ() => MathEx.Clamp(SizeZ > 0f ? SizeZ : Size, 0.001f, 3.0f);

        public Vec3 GetAxisSizesVector() => new Vec3(GetAxisSizeX(), GetAxisSizeY(), GetAxisSizeZ());

        public float GetHorizontalCharacteristicSize()
        {
            float x = GetAxisSizeX();
            float z = GetAxisSizeZ();
            return MathEx.Clamp((float)Math.Sqrt(x * z), 0.001f, 3.0f);
        }

        public float GetEquivalentSize()
        {
            if (!HasCustomAxisSizes)
                return MathEx.Clamp(Size, 0.001f, 3.0f);

            float x = GetAxisSizeX();
            float z = GetAxisSizeZ();
            if (Shape == ShapeKind.WaterPool && !HasExplicitAxisSizeY)
                return MathEx.Clamp((float)Math.Sqrt(x * z), 0.001f, 3.0f);

            float y = GetAxisSizeY();
            return MathEx.Clamp((float)Math.Pow(x * y * z, 1.0 / 3.0), 0.001f, 3.0f);
        }

        public float GetMinAxisSize()
        {
            float x = GetAxisSizeX();
            float y = GetAxisSizeY();
            float z = GetAxisSizeZ();
            return Math.Min(x, Math.Min(y, z));
        }

        public float GetMaxAxisSize()
        {
            float x = GetAxisSizeX();
            float y = GetAxisSizeY();
            float z = GetAxisSizeZ();
            return Math.Max(x, Math.Max(y, z));
        }

        /// <summary>3軸サイズ差によるアスペクト比 (>= 1.0)。均一形状・WaterPool標準厚では 1.0。</summary>
        public float GetAspectStretchRatio()
        {
            if (!HasCustomAxisSizes) return 1.0f;
            float x = GetAxisSizeX();
            float y = Shape == ShapeKind.WaterPool && !HasExplicitAxisSizeY ? x : GetAxisSizeY();
            float z = GetAxisSizeZ();
            float mn = Math.Max(0.001f, Math.Min(x, Math.Min(y, z)));
            float mx = Math.Max(x, Math.Max(y, z));
            return MathEx.Clamp(mx / mn, 1.0f, 100.0f);
        }

        public void SetUniformSize(float sizeM)
        {
            Size = MathEx.Clamp(sizeM, 0.001f, 3.0f);
            SizeX = 0f;
            SizeY = 0f;
            SizeZ = 0f;
        }

        public void ScaleUniformlyTo(float targetSizeM)
        {
            float target = MathEx.Clamp(targetSizeM, 0.001f, 3.0f);
            if (!HasCustomAxisSizes)
            {
                Size = target;
                return;
            }

            float curRep = Shape == ShapeKind.WaterPool
                ? GetHorizontalCharacteristicSize()
                : GetEquivalentSize();
            float ratio = target / Math.Max(0.001f, curRep);
            SizeX = MathEx.Clamp(GetAxisSizeX() * ratio, 0.001f, 3.0f);
            SizeZ = MathEx.Clamp(GetAxisSizeZ() * ratio, 0.001f, 3.0f);
            if (Shape != ShapeKind.WaterPool)
                SizeY = MathEx.Clamp(GetAxisSizeY() * ratio, 0.001f, 3.0f);
            Size = Shape == ShapeKind.WaterPool ? GetHorizontalCharacteristicSize() : GetEquivalentSize();
        }

        public void SetAxisSize(int axis, float valueM)
        {
            float v = MathEx.Clamp(valueM, 0.001f, 3.0f);
            float curX = GetAxisSizeX();
            float curY = GetAxisSizeY();
            float curZ = GetAxisSizeZ();
            if (axis == 0) curX = v;
            else if (axis == 1) curY = v;
            else curZ = v;

            SizeX = curX;
            SizeY = curY;
            SizeZ = curZ;
            Size = Shape == ShapeKind.WaterPool
                ? MathEx.Clamp((float)Math.Sqrt(curX * curZ), 0.001f, 3.0f)
                : MathEx.Clamp((float)Math.Pow(curX * curY * curZ, 1.0 / 3.0), 0.001f, 3.0f);
        }

        public BodyParams Clone()
        {
            return new BodyParams
            {
                Label = Label,
                Material = Material,
                Shape = Shape,
                Position = Position,
                Velocity = Velocity,
                Size = Size,
                SizeX = SizeX,
                SizeY = SizeY,
                SizeZ = SizeZ,
                Hardness = Hardness,
                Resonance = Resonance,
                SupportDecayMs = SupportDecayMs,
                Roughness = Roughness,
                Unevenness = Unevenness,
                WaterDepth = WaterDepth,
                PlateResonance = PlateResonance,
                Gravity = Gravity,
                IsStatic = IsStatic
            };
        }
    }

    [Serializable]
    public sealed class MicrophoneParams
    {
        public Vec3 Position = new Vec3(0f, 1.3f, -2.4f);
        public float YawDeg = 0f;
        public float PitchDeg = -12f;
        /// <summary>ステレオ広がり (0.0=モノラル, 1.0=標準ステレオ)。</summary>
        public float StereoWidth = 0.85f;

        public MicrophoneParams Clone()
        {
            return new MicrophoneParams
            {
                Position = Position,
                YawDeg = YawDeg,
                PitchDeg = PitchDeg,
                StereoWidth = StereoWidth
            };
        }
    }

    [Serializable]
    public sealed class RoomParams
    {
        /// <summary>部屋サイズ (幅X, 高さY, 奥行Z) [m]。床は y=0。</summary>
        public Vec3 Dimensions = new Vec3(6.0f, 3.2f, 6.0f);
        /// <summary>壁の吸音率 (0.05=ライブな浴室・石壁, 0.85=吸音スタジオ)。</summary>
        public float Absorption = 0.35f;
        /// <summary>部屋の反響を有効にするか。</summary>
        public bool EnableReverb = true;
        /// <summary>物理床 (y=0) を有効にするか（落下・バウンド・転がり）。</summary>
        public bool EnableFloor = true;
        /// <summary>物理床 (y=0) の材質。既定はコンクリート。</summary>
        public MaterialId FloorMaterial = MaterialId.Concrete;
        /// <summary>物理床の硬さ (0.0〜1.0)。</summary>
        public float FloorHardness = 0.78f;
        /// <summary>物理床の響き・余韻 (0.0〜1.0)。</summary>
        public float FloorResonance = 0.22f;
        /// <summary>物理床の表面ザラつき (0.0〜1.0)。</summary>
        public float FloorRoughness = 0.68f;
        /// <summary>物理床の表面凹凸 (0.0〜1.0)。</summary>
        public float FloorUnevenness = 0.25f;

        public RoomParams Clone()
        {
            return new RoomParams
            {
                Dimensions = Dimensions,
                Absorption = Absorption,
                EnableReverb = EnableReverb,
                EnableFloor = EnableFloor,
                FloorMaterial = FloorMaterial,
                FloorHardness = FloorHardness,
                FloorResonance = FloorResonance,
                FloorRoughness = FloorRoughness,
                FloorUnevenness = FloorUnevenness
            };
        }
    }

    [Serializable]
    public sealed class SimulationOptions
    {
        public InteractionMode Mode = InteractionMode.Auto;
        public bool EnableImpact = true;
        public bool EnableFriction = false;
        public bool EnableDebrisOrSplash = true;
        /// <summary>形状と軌道に基づく最初の接触のみを扱う。false は従来の音響用近似。</summary>
        public bool StrictContacts = false;
        /// <summary>各音源イベントの位置を使って立体音響を計算する。</summary>
        public bool SpatializeEmissions = false;
        /// <summary>破片・水しぶきの量 (0.0〜1.0)。</summary>
        public float DebrisAmount = 0.6f;
        /// <summary>物体が擦れて移動する長さ [秒] (0.08〜3.0)。録音長とは独立。</summary>
        public float SlideDurationSec = 0.45f;
        /// <summary>録音・レンダリング長 [秒] (0.5〜5.0)。</summary>
        public float DurationSec = 1.8f;
        /// <summary>共鳴抑制 (0.0〜1.0)。受け側・板・床の低次箱鳴りや長い残響共振、摩擦鳴きを抑えます。</summary>
        public float ResonanceSuppression = 0.0f;
        /// <summary>水泡トーン抑制 (0.0〜1.0)。水面の単発・結合気泡による「ポチャン」調性ピークを抑えます。</summary>
        public float BubbleToneSuppression = 0.0f;
        /// <summary>単発物理音を任意ソースとして 3D 空間散布＋無限密度連続粒子床 (DenseBed) で環境音・群衆音化する汎用モード。</summary>
        public bool EnableAmbientScatter = false;
        /// <summary>連続粒子床 (DenseBed) の配合量 (0.0〜1.0)。</summary>
        public float DenseBedMix = 0.65f;
        /// <summary>中〜近景 3D 離散散布の発生密度 [回/秒] (0〜160)。</summary>
        public float ScatterRatePerSec = 24.0f;
        /// <summary>3D 空間散布の最大距離 [m] (1.5〜25.0)。</summary>
        public float ScatterDistanceMaxM = 12.0f;
        /// <summary>汎用 3D 拡散リバーブ (距離連動 D/R) のウェット量 (0.0〜1.0)。</summary>
        public float SpatialReverbMix = 0.32f;
        /// <summary>汎用 3D 拡散リバーブの残響時間 RT60 [秒] (0.2〜4.0)。</summary>
        public float SpatialReverbRt60Sec = 1.1f;
        public int Seed = 1024;

        public SimulationOptions Clone()
        {
            return new SimulationOptions
            {
                Mode = Mode,
                EnableImpact = EnableImpact,
                EnableFriction = EnableFriction,
                EnableDebrisOrSplash = EnableDebrisOrSplash,
                StrictContacts = StrictContacts,
                SpatializeEmissions = SpatializeEmissions,
                DebrisAmount = DebrisAmount,
                SlideDurationSec = SlideDurationSec,
                DurationSec = DurationSec,
                ResonanceSuppression = ResonanceSuppression,
                BubbleToneSuppression = BubbleToneSuppression,
                EnableAmbientScatter = EnableAmbientScatter,
                DenseBedMix = DenseBedMix,
                ScatterRatePerSec = ScatterRatePerSec,
                ScatterDistanceMaxM = ScatterDistanceMaxM,
                SpatialReverbMix = SpatialReverbMix,
                SpatialReverbRt60Sec = SpatialReverbRt60Sec,
                Seed = Seed
            };
        }
    }

    [Serializable]
    public sealed class ExportSettings
    {
        public int SampleRate = 48000;
        public WavBitDepth BitDepth = WavBitDepth.Pcm16;
        public ExportUsagePreset UsagePreset = ExportUsagePreset.VRChatSpatialMonoDry;
        public bool AutoNormalize = false;
        public float TargetPeakDb = -1.0f;
        public float OutputGainDb = 0.0f;
        public bool TrimSilence = true;
        public int BatchVelocitySteps = 3;
        public int BatchVariationsPerStep = 3;
        public string FileNamePrefix = "PhysSE";

        public ExportSettings Clone()
        {
            return new ExportSettings
            {
                SampleRate = SampleRate,
                BitDepth = BitDepth,
                UsagePreset = UsagePreset,
                AutoNormalize = AutoNormalize,
                TargetPeakDb = TargetPeakDb,
                OutputGainDb = OutputGainDb,
                TrimSilence = TrimSilence,
                BatchVelocitySteps = BatchVelocitySteps,
                BatchVariationsPerStep = BatchVariationsPerStep,
                FileNamePrefix = FileNamePrefix
            };
        }
    }

    /// <summary>
    /// Pure C# で完結するシーン状態 DTO。JSON 保存・Undo/Redo・オフラインレンダリングの単一ソース。
    /// </summary>
    [Serializable]
    public sealed class PhysSESceneState
    {
        public int SchemaVersion = 1;
        public string PresetName = "鉄球 × 御影石（衝突）";
        public SynthesisMode SynthesisMode = SynthesisMode.Single;
        public PhenomenonId Phenomenon = PhenomenonId.ContactFluid;
        /// <summary>連続現象（気流・連続燃焼など）の生成長 [秒] (0.05〜120.0)。</summary>
        public float ContinuousDurationSec = 3.0f;
        public BodyParams BodyA = new BodyParams();
        public BodyParams BodyB = new BodyParams();
        public MicrophoneParams Microphone = new MicrophoneParams();
        public RoomParams Room = new RoomParams();
        public SimulationOptions Simulation = new SimulationOptions();
        public ExportSettings Export = new ExportSettings();
        public CavityParams Cavity = new CavityParams();
        public CombustionParams Combustion = new CombustionParams();
        public AirWindParams AirWind = new AirWindParams();
        public FlowingWaterParams FlowingWater = new FlowingWaterParams();
        public PaperSheetParams PaperSheet = new PaperSheetParams();
        public SpringRatchetParams SpringRatchet = new SpringRatchetParams();
        public SizzleCutParams SizzleCut = new SizzleCutParams();
        public CompoundActionParams CompoundAction = new CompoundActionParams();
        public AtomicRecipe AtomicRecipe = new AtomicRecipe();
        public InverseSceneDocument InverseScene;

        public PhysSESceneState Clone()
        {
            return new PhysSESceneState
            {
                SchemaVersion = SchemaVersion,
                PresetName = PresetName,
                SynthesisMode = SynthesisMode,
                Phenomenon = Phenomenon,
                ContinuousDurationSec = ContinuousDurationSec,
                BodyA = (BodyA ?? new BodyParams()).Clone(),
                BodyB = (BodyB ?? new BodyParams()).Clone(),
                Microphone = (Microphone ?? new MicrophoneParams()).Clone(),
                Room = (Room ?? new RoomParams()).Clone(),
                Simulation = (Simulation ?? new SimulationOptions()).Clone(),
                Export = (Export ?? new ExportSettings()).Clone(),
                Cavity = (Cavity ?? new CavityParams()).Clone(),
                Combustion = (Combustion ?? new CombustionParams()).Clone(),
                AirWind = (AirWind ?? new AirWindParams()).Clone(),
                FlowingWater = (FlowingWater ?? new FlowingWaterParams()).Clone(),
                PaperSheet = (PaperSheet ?? new PaperSheetParams()).Clone(),
                SpringRatchet = (SpringRatchet ?? new SpringRatchetParams()).Clone(),
                SizzleCut = (SizzleCut ?? new SizzleCutParams()).Clone(),
                CompoundAction = (CompoundAction ?? new CompoundActionParams()).Clone(),
                AtomicRecipe = (AtomicRecipe ?? new AtomicRecipe()).Clone(),
                InverseScene = InverseScene == null ? null : InverseScene.Clone()
            };
        }

        /// <summary>用途プリセットを適用し、VRChat 向け/単体向けの整合性を取る。</summary>
        public void ApplyUsagePreset(ExportUsagePreset preset)
        {
            Export.UsagePreset = preset;
            if (preset == ExportUsagePreset.VRChatSpatialMonoDry)
            {
                Room.EnableReverb = false;
                Microphone.StereoWidth = 0f;
                Export.SampleRate = 48000;
                Export.BitDepth = WavBitDepth.Pcm16;
                Export.TrimSilence = true;
            }
            else if (preset == ExportUsagePreset.StandaloneStereoWet)
            {
                Room.EnableReverb = true;
                if (Microphone.StereoWidth < 0.1f)
                    Microphone.StereoWidth = 0.85f;
                Export.SampleRate = 48000;
            }
        }

        /// <summary>
        /// 物理床 (y=0) の等価パラメータを生成する。Room の独立した床素材・物性を使用する。
        /// </summary>
        public BodyParams CreateSyncedFloorBodyParams()
        {
            float span = Math.Max(Room.Dimensions.X, Room.Dimensions.Z);
            float floorSize = MathEx.Clamp(span * 0.5f, 1.4f, 4.0f);
            return new BodyParams
            {
                Label = "床",
                Material = Room.FloorMaterial,
                Shape = Room.FloorMaterial == MaterialId.Water ? ShapeKind.WaterPool : ShapeKind.Plate,
                Position = Vec3.Zero,
                Velocity = Vec3.Zero,
                Size = floorSize,
                Hardness = Room.FloorHardness,
                Resonance = Room.FloorResonance,
                Roughness = Room.FloorRoughness,
                Unevenness = Room.FloorUnevenness,
                WaterDepth = Room.FloorMaterial == MaterialId.Water ? 0.18f : 0.0f,
                IsStatic = true
            };
        }
    }
}
