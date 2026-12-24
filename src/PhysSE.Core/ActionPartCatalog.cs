using System;
using System.Collections.Generic;

namespace PhysSE.Core
{
    public enum ActionPartCategory
    {
        SlideFriction = 0,
        LockSwitch = 1,
        RotateGear = 2,
        SpringImpact = 3,
        AirDrive = 4
    }

    public enum ActionPartVisualKind
    {
        SlideRail = 0,
        LockSwitch = 1,
        CoilSpring = 2,
        RatchetGear = 3,
        ResonatorPulse = 4,
        SheetBlade = 5
    }

    /// <summary>
    /// 動作パーツを展開した個別プリミティブレイヤーに対するピンポイント微調整パッチ。
    /// null の項目は展開元の物理値を維持する。
    /// </summary>
    public sealed class ActionPartLayerOverride
    {
        public int LayerIndex;
        public bool Mute;
        public float? TimeOffsetSec;
        public float? TimeSec;
        public float? DurationSec;
        public float? Gain;
        public float? GainScale;
        public float? Pan;
        public float? FreqStartHz;
        public float? FreqEndHz;
        public float? AttackMs;
        public float? DecayMs;
        public float? Q;
        public float? Inharmonicity;
        public float? Roughness;
        public float? Unevenness;
        public float? Drive;
        public float? RateStartHz;
        public float? RateEndHz;
        public float? Regularity;
        public float? ModRateHz;
        public float? ModDepth;
        public MaterialId? MaterialA;
        public MaterialId? MaterialB;
        public ShapeKind? ShapeA;
        public ShapeKind? ShapeB;
        public float? SizeAMm;
        public float? SizeBMm;
        public float? WallThicknessMm;
        public float? WallThicknessAMm;
        public float? WallThicknessBMm;
        public float? SpeedMs;
        public float? SpeedEndMs;
        public float? NormalLoad;
        public float? Hardness;
        public float? Resonance;
        public float? SupportDecayMs;
    }

    /// <summary>
    /// タイムライン上へ配置する 1 動作パーツの物理パラメータと任意のレイヤー微調整指定。
    /// </summary>
    public sealed class ActionPartPlacement
    {
        public string PartId = "";
        public float TimeSec = 0f;
        public float Gain = 1.0f;
        public float Pan = 0.0f;
        public MaterialId MaterialA = MaterialId.Steel;
        public ShapeKind ShapeA = ShapeKind.Box;
        public MaterialId MaterialB = MaterialId.Aluminum;
        public ShapeKind ShapeB = ShapeKind.Box;
        public float TempoScale = 1.0f;
        public float ForceScale = 1.0f;
        public float DurationSec = 0f;
        public float Tightness = 0.5f;
        public List<ActionPartLayerOverride> LayerOverrides = new List<ActionPartLayerOverride>();
    }

    public sealed class ActionPartExpandedRange
    {
        public int PartIndex;
        public string PartId = "";
        public string DisplayNameJa = "";
        public string DisplayNameEn = "";
        public float TimeSec;
        public int LayerStartIndex;
        public int LayerCount;
    }

    public sealed class ActionPartComposeResult
    {
        public AtomicRecipe Recipe;
        public List<ActionPartExpandedRange> PartRanges = new List<ActionPartExpandedRange>();
    }

    /// <summary>
    /// 汎用機構プリミティブ群を 1 つの意味のある物理動作として束ねた「動作パーツ」定義。
    /// 特定 SE 向けの分岐や決め打ちは持たず、材質 A/B・形状 A/B・速度/力・締まりの汎用物理パラメータのみで合成する。
    /// </summary>
    public sealed class ActionPartDefinition
    {
        private readonly Func<MaterialId, ShapeKind, MaterialId, ShapeKind, float, float, float, List<AtomicLayer>> _layerFactory;

        public string Id { get; }
        public float DefaultDurationSec { get; }
        public ActionPartCategory Category { get; }
        public string DisplayNameJa { get; }
        public string DisplayNameEn { get; }
        public string Summary { get; }
        public ActionPartVisualKind VisualKind { get; }
        public bool AllowDirectManipulation { get; }

        public ActionPartDefinition(
            string id,
            ActionPartCategory category,
            string displayNameJa,
            string displayNameEn,
            string summary,
            ActionPartVisualKind visualKind,
            bool allowDirectManipulation,
            Func<MaterialId, ShapeKind, MaterialId, ShapeKind, float, float, float, List<AtomicLayer>> layerFactory)
        {
            Id = id ?? throw new ArgumentNullException(nameof(id));
            Category = category;
            DisplayNameJa = displayNameJa ?? throw new ArgumentNullException(nameof(displayNameJa));
            DisplayNameEn = displayNameEn ?? throw new ArgumentNullException(nameof(displayNameEn));
            Summary = summary ?? throw new ArgumentNullException(nameof(summary));
            VisualKind = visualKind;
            AllowDirectManipulation = allowDirectManipulation;
            _layerFactory = layerFactory ?? throw new ArgumentNullException(nameof(layerFactory));
            DefaultDurationSec = ActionSpan(BuildLayers());
        }

        internal static float ActionSpan(List<AtomicLayer> layers)
        {
            float end = 0f;
            foreach (var layer in layers)
                if (layer != null)
                    end = Math.Max(end, Math.Max(0f, layer.TimeSec) + Math.Max(0.005f, layer.DurationSec));
            return end;
        }

        public List<AtomicLayer> BuildLayers(
            MaterialId matA = MaterialId.Steel,
            ShapeKind shapeA = ShapeKind.Box,
            MaterialId matB = MaterialId.Aluminum,
            ShapeKind shapeB = ShapeKind.Box,
            float tempoScale = 1.0f,
            float forceScale = 1.0f,
            float tightness = 0.5f,
            float durationSec = 0f)
        {
            float tempo = MathEx.Clamp(MathEx.Sanitize(tempoScale, 1.0f), 0.25f, 4.0f);
            float force = MathEx.Clamp(MathEx.Sanitize(forceScale, 1.0f), 0.2f, 2.5f);
            float tight = MathEx.Clamp01(MathEx.Sanitize(tightness, 0.5f));
            List<AtomicLayer> layers = _layerFactory(matA, shapeA, matB, shapeB, tempo, force, tight);
            if (layers == null) return new List<AtomicLayer>();
            if (durationSec > 0f)
            {
                float span = ActionSpan(layers);
                if (span <= 0f) return layers;
                float target = MathEx.Clamp(durationSec, 0.05f, 5f) / tempo;
                float scale = target / span;
                foreach (var layer in layers)
                {
                    if (layer == null) continue;
                    layer.TimeSec = MathEx.Clamp(layer.TimeSec * scale, 0f, target - 0.005f);
                    layer.DurationSec = Math.Max(0.005f, layer.DurationSec * scale);
                }
            }
            return layers;
        }

        public PhysSESceneState BuildStandaloneSceneState(PhysSESceneState baseState)
            => BuildStandaloneSceneState(baseState, 0f);

        public PhysSESceneState BuildStandaloneSceneState(PhysSESceneState baseState, float durationSec = 0f)
        {
            PhysSESceneState state = baseState != null
                ? baseState.Clone()
                : ScenePresetLibrary.Presets[0].Factory();

            MaterialId matA = state.BodyA != null ? state.BodyA.Material : MaterialId.Steel;
            ShapeKind shapeA = state.BodyA != null ? state.BodyA.Shape : ShapeKind.Box;
            MaterialId matB = state.BodyB != null ? state.BodyB.Material : MaterialId.Aluminum;
            ShapeKind shapeB = state.BodyB != null ? state.BodyB.Shape : ShapeKind.Box;
            float tempo = state.CompoundAction != null ? MathEx.Clamp(state.CompoundAction.TempoScale, 0.25f, 4.0f) : 1.0f;
            float force = state.CompoundAction != null ? MathEx.Clamp(state.CompoundAction.ForceScale, 0.2f, 2.5f) : 1.0f;
            float tight = state.CompoundAction != null ? MathEx.Clamp01(state.CompoundAction.Tightness) : 0.5f;

            bool forceMonoDry = state.Export != null && state.Export.UsagePreset == ExportUsagePreset.VRChatSpatialMonoDry;
            int sr = state.Export != null ? MathEx.Clamp(state.Export.SampleRate, 22050, 96000) : 48000;
            int seed = state.Simulation != null ? state.Simulation.Seed : 1024;

            List<AtomicLayer> layers = BuildLayers(matA, shapeA, matB, shapeB, tempo, force, tight, durationSec);
            float maxEnd = ActionSpan(layers);

            state.PresetName = DisplayNameJa;
            state.SynthesisMode = SynthesisMode.Compound;
            state.Phenomenon = PhenomenonId.AtomicRecipe;
            state.Simulation.EnableAmbientScatter = false;
            state.Simulation.DurationSec = MathEx.Clamp(maxEnd + 0.18f, 0.25f, 8.0f);
            // Render copies the export trim setting onto the recipe.
            if (state.Export == null) state.Export = new ExportSettings();
            state.Export.TrimSilence = false;
            state.CompoundAction = new CompoundActionParams
            {
                ActionType = CompoundActionKind.Custom,
                TempoScale = 1.0f,
                ForceScale = 1.0f,
                Tightness = tight
            };
            state.AtomicRecipe = new AtomicRecipe
            {
                Name = Id,
                SampleRate = sr,
                Channels = forceMonoDry ? 1 : 2,
                DurationSec = MathEx.Clamp(maxEnd + 0.16f, 0.20f, 10.0f),
                TempoScale = 1.0f,
                PitchScale = 1.0f,
                Seed = seed,
                ListenerDistanceM = 0.42f,
                ReverbMix = forceMonoDry ? 0f : 0.04f,
                ReverbRt60Sec = 0.25f,
                AutoNormalize = true,
                TargetPeakDb = -1.5f,
                TrimSilence = false,
                Cavity = new CavityParams(),
                Layers = layers
            };
            return state;
        }
    }

    /// <summary>
    /// PhysSE_3D と PhysSE.McpServer が単一共有する汎用物理動作パーツカタログ（5 カテゴリ・17 種）および展開・合成エンジン。
    /// </summary>
    public static class ActionPartCatalog
    {
        public static readonly string[] ForbiddenUiPrimitiveTokens =
        {
            "HardClick",
            "ModalBody",
            "FrictionSlide",
            "VortexTone",
            "ShockPulse",
            "BubbleChirp",
            "GrainBurst",
            "TonalOsc",
            "MaterialImpact",
            "MaterialFriction",
            "MechLatch",
            "RailSlide",
            "RatchetTrain",
            "CoilSpring",
            "RotorHousing",
            "SpringSnap"
        };

        private static readonly ActionPartDefinition[] AllDefinitions = BuildCatalog();
        private static readonly Dictionary<string, ActionPartDefinition> ById = BuildIdLookup(AllDefinitions);

        public static IReadOnlyList<ActionPartDefinition> All => AllDefinitions;

        public static List<ActionPartDefinition> GetByCategory(ActionPartCategory category)
        {
            var list = new List<ActionPartDefinition>();
            for (int i = 0; i < AllDefinitions.Length; i++)
            {
                if (AllDefinitions[i].Category == category)
                    list.Add(AllDefinitions[i]);
            }
            return list;
        }

        public static ActionPartDefinition FindById(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            return ById.TryGetValue(id.Trim(), out ActionPartDefinition def) ? def : null;
        }

        public static bool TryParseCategory(string text, out ActionPartCategory category)
        {
            category = ActionPartCategory.SlideFriction;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string s = text.Trim();

            if (Enum.TryParse(s, ignoreCase: true, out category) && Enum.IsDefined(typeof(ActionPartCategory), category))
                return true;

            string norm = s.Replace("_", "").Replace("-", "").Replace(" ", "");
            if (Enum.TryParse(norm, ignoreCase: true, out category) && Enum.IsDefined(typeof(ActionPartCategory), category))
                return true;

            if (string.Equals(norm, "ClickLatch", StringComparison.OrdinalIgnoreCase)
                || string.Equals(s, "ロック・スイッチ", StringComparison.Ordinal))
            {
                category = ActionPartCategory.LockSwitch;
                return true;
            }
            if (string.Equals(s, "スライド・摺動", StringComparison.Ordinal) || string.Equals(s, "摺動", StringComparison.Ordinal))
            {
                category = ActionPartCategory.SlideFriction;
                return true;
            }
            if (string.Equals(s, "回転・歯車", StringComparison.Ordinal) || string.Equals(s, "回転", StringComparison.Ordinal))
            {
                category = ActionPartCategory.RotateGear;
                return true;
            }
            if (string.Equals(s, "バネ・衝撃", StringComparison.Ordinal) || string.Equals(s, "バネ衝撃", StringComparison.Ordinal))
            {
                category = ActionPartCategory.SpringImpact;
                return true;
            }
            if (string.Equals(s, "空気・駆動", StringComparison.Ordinal) || string.Equals(s, "空気駆動", StringComparison.Ordinal))
            {
                category = ActionPartCategory.AirDrive;
                return true;
            }
            return false;
        }

        public static string GetCategoryId(ActionPartCategory category)
        {
            switch (category)
            {
                case ActionPartCategory.SlideFriction: return "slide_friction";
                case ActionPartCategory.LockSwitch: return "lock_switch";
                case ActionPartCategory.RotateGear: return "rotate_gear";
                case ActionPartCategory.SpringImpact: return "spring_impact";
                case ActionPartCategory.AirDrive: return "air_drive";
                default: return "action_part";
            }
        }

        public static string GetCategoryLabelJa(ActionPartCategory category)
        {
            switch (category)
            {
                case ActionPartCategory.SlideFriction: return "スライド・摺動";
                case ActionPartCategory.LockSwitch: return "ロック・スイッチ";
                case ActionPartCategory.RotateGear: return "回転・歯車";
                case ActionPartCategory.SpringImpact: return "バネ・衝撃";
                case ActionPartCategory.AirDrive: return "空気・駆動";
                default: return "動作パーツ";
            }
        }

        public static string GetCategoryChipLabelJa(ActionPartCategory category)
        {
            switch (category)
            {
                case ActionPartCategory.SlideFriction: return "摺動";
                case ActionPartCategory.LockSwitch: return "ロック・スイッチ";
                case ActionPartCategory.RotateGear: return "回転";
                case ActionPartCategory.SpringImpact: return "バネ衝撃";
                case ActionPartCategory.AirDrive: return "空気駆動";
                default: return "動作";
            }
        }

        public static string GetCategoryLabelEn(ActionPartCategory category)
        {
            switch (category)
            {
                case ActionPartCategory.SlideFriction: return "Slide & Friction";
                case ActionPartCategory.LockSwitch: return "Lock & Switch";
                case ActionPartCategory.RotateGear: return "Rotate & Gear";
                case ActionPartCategory.SpringImpact: return "Spring & Impact";
                case ActionPartCategory.AirDrive: return "Air & Drive";
                default: return "Action Part";
            }
        }

        public static bool ContainsInternalPrimitiveName(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            for (int i = 0; i < ForbiddenUiPrimitiveTokens.Length; i++)
            {
                if (text.IndexOf(ForbiddenUiPrimitiveTokens[i], StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// 1 件の動作パーツ配置を汎用 AtomicLayer 列へ展開し、時間・音量・定位・個別オーバーライドを適用する。
        /// </summary>
        public static List<AtomicLayer> ExpandPlacement(ActionPartPlacement placement)
        {
            if (placement == null) throw new ArgumentNullException(nameof(placement));
            ActionPartDefinition def = FindById(placement.PartId);
            if (def == null)
            {
                throw new ArgumentException($"Unknown action part id: '{placement.PartId}'.");
            }

            float baseTime = MathEx.Clamp(MathEx.Sanitize(placement.TimeSec, 0f), 0f, 30f);
            float gainMul = MathEx.Clamp(MathEx.Sanitize(placement.Gain, 1.0f), 0f, 3.0f);
            float panShift = MathEx.Clamp(MathEx.Sanitize(placement.Pan, 0f), -1f, 1f);

            List<AtomicLayer> raw = def.BuildLayers(
                placement.MaterialA,
                placement.ShapeA,
                placement.MaterialB,
                placement.ShapeB,
                placement.TempoScale,
                placement.ForceScale,
                placement.Tightness,
                placement.DurationSec);

            Dictionary<int, ActionPartLayerOverride> overrideMap = null;
            if (placement.LayerOverrides != null && placement.LayerOverrides.Count > 0)
            {
                overrideMap = new Dictionary<int, ActionPartLayerOverride>(placement.LayerOverrides.Count);
                for (int i = 0; i < placement.LayerOverrides.Count; i++)
                {
                    var ov = placement.LayerOverrides[i];
                    if (ov == null) continue;
                    if (ov.LayerIndex < 0 || ov.LayerIndex >= raw.Count)
                    {
                        throw new ArgumentException(
                            $"layerOverrides[{i}].layerIndex={ov.LayerIndex} is out of range [0..{raw.Count - 1}] for action part '{def.Id}'.");
                    }
                    overrideMap[ov.LayerIndex] = ov;
                }
            }

            var expanded = new List<AtomicLayer>(raw.Count);
            for (int i = 0; i < raw.Count; i++)
            {
                AtomicLayer layer = raw[i];
                if (layer == null) continue;

                layer.TimeSec = MathEx.Clamp(baseTime + Math.Max(0f, layer.TimeSec), 0f, 30f);
                layer.Gain = MathEx.Clamp(layer.Gain * gainMul, 0f, 3.0f);
                layer.Pan = MathEx.Clamp(layer.Pan + panShift, -1f, 1f);

                if (overrideMap != null && overrideMap.TryGetValue(i, out ActionPartLayerOverride ov))
                {
                    if (ov.Mute) continue;
                    ApplyLayerOverride(layer, ov);
                }

                expanded.Add(layer);
            }

            return expanded;
        }

        /// <summary>
        /// 動作パーツ列（基本単位）と任意の追加 AtomicLayer 列（ハイブリッド微調整・ゼロ構築併用）から AtomicRecipe を組み立てる。
        /// </summary>
        public static ActionPartComposeResult ComposeRecipe(
            AtomicRecipe baseOptions,
            IReadOnlyList<ActionPartPlacement> actionParts,
            IReadOnlyList<AtomicLayer> extraLayers = null)
        {
            AtomicRecipe recipe = baseOptions != null ? baseOptions.Clone() : new AtomicRecipe();
            recipe.Layers = new List<AtomicLayer>();
            var result = new ActionPartComposeResult { Recipe = recipe };

            if (actionParts != null)
            {
                for (int i = 0; i < actionParts.Count; i++)
                {
                    ActionPartPlacement placement = actionParts[i];
                    if (placement == null) continue;
                    ActionPartDefinition def = FindById(placement.PartId);
                    if (def == null)
                        throw new ArgumentException($"actionParts[{i}].partId '{placement.PartId}' is not a valid action part.");

                    List<AtomicLayer> partLayers = ExpandPlacement(placement);
                    int startIdx = recipe.Layers.Count;
                    if (startIdx + partLayers.Count > AtomicRecipeSynthesizer.MaxLayers)
                    {
                        throw new ArgumentException(
                            $"Expanded layer count exceeds maximum ({AtomicRecipeSynthesizer.MaxLayers}).");
                    }

                    recipe.Layers.AddRange(partLayers);
                    result.PartRanges.Add(new ActionPartExpandedRange
                    {
                        PartIndex = i,
                        PartId = def.Id,
                        DisplayNameJa = def.DisplayNameJa,
                        DisplayNameEn = def.DisplayNameEn,
                        TimeSec = MathEx.Clamp(MathEx.Sanitize(placement.TimeSec, 0f), 0f, 30f),
                        LayerStartIndex = startIdx,
                        LayerCount = partLayers.Count
                    });
                }
            }

            if (extraLayers != null)
            {
                for (int i = 0; i < extraLayers.Count; i++)
                {
                    if (extraLayers[i] == null) continue;
                    if (recipe.Layers.Count >= AtomicRecipeSynthesizer.MaxLayers)
                    {
                        throw new ArgumentException(
                            $"Total layer count (actionParts + layers) exceeds maximum ({AtomicRecipeSynthesizer.MaxLayers}).");
                    }
                    recipe.Layers.Add(extraLayers[i].Clone());
                }
            }

            if (result.PartRanges.Count > 0)
            {
                recipe.TrimSilence = false;
                if (recipe.DurationSec <= 0.02f)
                {
                    float tempo = MathEx.Clamp(MathEx.Sanitize(recipe.TempoScale, 1f), 0.25f, 4f);
                    float end = ActionPartDefinition.ActionSpan(recipe.Layers) / tempo;
                    recipe.DurationSec = MathEx.Clamp(end + 0.16f, 0.20f, 30f);
                }
            }
            return result;
        }

        private static void ApplyLayerOverride(AtomicLayer layer, ActionPartLayerOverride ov)
        {
            if (ov.TimeSec.HasValue)
                layer.TimeSec = MathEx.Clamp(MathEx.Sanitize(ov.TimeSec.Value, layer.TimeSec), 0f, 30f);
            else if (ov.TimeOffsetSec.HasValue)
                layer.TimeSec = MathEx.Clamp(layer.TimeSec + MathEx.Sanitize(ov.TimeOffsetSec.Value, 0f), 0f, 30f);

            if (ov.DurationSec.HasValue)
                layer.DurationSec = MathEx.Clamp(MathEx.Sanitize(ov.DurationSec.Value, layer.DurationSec), 0.005f, 30f);
            if (ov.Gain.HasValue)
                layer.Gain = MathEx.Clamp(MathEx.Sanitize(ov.Gain.Value, layer.Gain), 0f, 3.0f);
            else if (ov.GainScale.HasValue)
                layer.Gain = MathEx.Clamp(layer.Gain * MathEx.Sanitize(ov.GainScale.Value, 1f), 0f, 3.0f);
            if (ov.Pan.HasValue)
                layer.Pan = MathEx.Clamp(MathEx.Sanitize(ov.Pan.Value, layer.Pan), -1f, 1f);
            if (ov.FreqStartHz.HasValue) layer.FreqStartHz = MathEx.Clamp(ov.FreqStartHz.Value, 20f, 20000f);
            if (ov.FreqEndHz.HasValue) layer.FreqEndHz = MathEx.Clamp(ov.FreqEndHz.Value, 0f, 20000f);
            if (ov.AttackMs.HasValue) layer.AttackMs = MathEx.Clamp(ov.AttackMs.Value, 0.05f, 2000f);
            if (ov.DecayMs.HasValue) layer.DecayMs = MathEx.Clamp(ov.DecayMs.Value, 0.35f, 4000f);
            if (ov.Q.HasValue) layer.Q = MathEx.Clamp(ov.Q.Value, 0.4f, 32f);
            if (ov.Inharmonicity.HasValue) layer.Inharmonicity = MathEx.Clamp01(ov.Inharmonicity.Value);
            if (ov.Roughness.HasValue) layer.Roughness = MathEx.Clamp01(ov.Roughness.Value);
            if (ov.Unevenness.HasValue) layer.Unevenness = MathEx.Clamp01(ov.Unevenness.Value);
            if (ov.Drive.HasValue) layer.Drive = MathEx.Clamp01(ov.Drive.Value);
            if (ov.RateStartHz.HasValue) layer.RateStartHz = MathEx.Clamp(ov.RateStartHz.Value, 2f, 800f);
            if (ov.RateEndHz.HasValue) layer.RateEndHz = MathEx.Clamp(ov.RateEndHz.Value, 0f, 800f);
            if (ov.Regularity.HasValue) layer.Regularity = MathEx.Clamp01(ov.Regularity.Value);
            if (ov.ModRateHz.HasValue) layer.ModRateHz = MathEx.Clamp(ov.ModRateHz.Value, 0f, 600f);
            if (ov.ModDepth.HasValue) layer.ModDepth = MathEx.Clamp01(ov.ModDepth.Value);
            if (ov.MaterialA.HasValue) layer.MaterialA = ov.MaterialA.Value;
            if (ov.MaterialB.HasValue) layer.MaterialB = ov.MaterialB.Value;
            if (ov.ShapeA.HasValue) layer.ShapeA = ov.ShapeA.Value;
            if (ov.ShapeB.HasValue) layer.ShapeB = ov.ShapeB.Value;
            if (ov.SizeAMm.HasValue) layer.SizeAMm = MathEx.Clamp(ov.SizeAMm.Value, 1f, 3000f);
            if (ov.SizeBMm.HasValue) layer.SizeBMm = MathEx.Clamp(ov.SizeBMm.Value, 1f, 3000f);
            if (ov.WallThicknessMm.HasValue) layer.WallThicknessMm = MathEx.Clamp(ov.WallThicknessMm.Value, 0.2f, 500f);
            if (ov.WallThicknessAMm.HasValue) layer.WallThicknessAMm = MathEx.Clamp(ov.WallThicknessAMm.Value, 0.2f, 500f);
            if (ov.WallThicknessBMm.HasValue) layer.WallThicknessBMm = MathEx.Clamp(ov.WallThicknessBMm.Value, 0.2f, 500f);
            if (ov.SpeedMs.HasValue) layer.SpeedMs = MathEx.Clamp(ov.SpeedMs.Value, 0.05f, 80f);
            if (ov.SpeedEndMs.HasValue) layer.SpeedEndMs = MathEx.Clamp(ov.SpeedEndMs.Value, 0f, 80f);
            if (ov.NormalLoad.HasValue) layer.NormalLoad = MathEx.Clamp01(ov.NormalLoad.Value);
            if (ov.Hardness.HasValue) layer.Hardness = MathEx.Clamp01(ov.Hardness.Value);
            if (ov.Resonance.HasValue) layer.Resonance = MathEx.Clamp01(ov.Resonance.Value);
            if (ov.SupportDecayMs.HasValue)
                layer.SupportDecayMs = ov.SupportDecayMs.Value < 0f ? -1f : MathEx.Clamp(ov.SupportDecayMs.Value, 0f, 10000f);
        }

        private static Dictionary<string, ActionPartDefinition> BuildIdLookup(ActionPartDefinition[] defs)
        {
            var map = new Dictionary<string, ActionPartDefinition>(defs.Length, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < defs.Length; i++)
                map[defs[i].Id] = defs[i];
            return map;
        }

        private static ActionPartDefinition[] BuildCatalog()
        {
            return new[]
            {
                // --- 1. スライド・摺動系 ---
                new ActionPartDefinition(
                    "slide_rail",
                    ActionPartCategory.SlideFriction,
                    "レールを滑らせる",
                    "Guided Rail Slide",
                    "Continuous guided sliding along a track with surface friction.",
                    ActionPartVisualKind.SlideRail,
                    allowDirectManipulation: true,
                    (matA, shapeA, matB, shapeB, tempo, force, tight) =>
                    {
                        float dur = MathEx.Clamp(0.18f / tempo, 0.06f, 0.70f);
                        float spd = MathEx.Clamp(1.8f * tempo, 0.5f, 10.0f);
                        return new List<AtomicLayer>
                        {
                            new AtomicLayer
                            {
                                Kind = AtomicPrimitiveKind.RailSlide,
                                TimeSec = 0.004f,
                                DurationSec = dur,
                                Gain = MathEx.Clamp(0.88f * force, 0.35f, 1.5f),
                                MaterialA = matA, MaterialB = matB,
                                ShapeA = shapeA, ShapeB = shapeB,
                                SizeAMm = 80f, SizeBMm = 240f,
                                SpeedMs = spd * 0.75f, SpeedEndMs = spd * 1.25f,
                                NormalLoad = MathEx.Clamp01(MathEx.Lerp(0.42f, 0.88f, tight) * force),
                                Roughness = MathEx.Lerp(0.24f, 0.48f, tight),
                                Resonance = 0.22f,
                                Pan = -0.04f
                            },
                            new AtomicLayer
                            {
                                Kind = AtomicPrimitiveKind.MaterialFriction,
                                TimeSec = 0.008f,
                                DurationSec = dur * 0.94f,
                                Gain = MathEx.Clamp(0.62f * force, 0.25f, 1.2f),
                                MaterialA = matA, MaterialB = matB,
                                ShapeA = shapeA, ShapeB = shapeB,
                                SizeAMm = 85f, SizeBMm = 240f,
                                SpeedMs = spd * 0.70f, SpeedEndMs = spd * 1.15f,
                                NormalLoad = MathEx.Clamp01(MathEx.Lerp(0.40f, 0.82f, tight) * force),
                                Roughness = MathEx.Lerp(0.28f, 0.54f, tight),
                                Resonance = 0.18f,
                                Pan = 0.04f
                            }
                        };
                    }),

                new ActionPartDefinition(
                    "pull_insert",
                    ActionPartCategory.SlideFriction,
                    "引き抜く・差し込む",
                    "Pull or Insert Slide",
                    "Guided surface friction motion terminating in an end-stop body contact.",
                    ActionPartVisualKind.SlideRail,
                    allowDirectManipulation: true,
                    (matA, shapeA, matB, shapeB, tempo, force, tight) =>
                    {
                        float dur = MathEx.Clamp(0.16f / tempo, 0.05f, 0.60f);
                        float spd = MathEx.Clamp(1.6f * tempo, 0.45f, 9.0f);
                        return new List<AtomicLayer>
                        {
                            new AtomicLayer
                            {
                                Kind = AtomicPrimitiveKind.MaterialFriction,
                                TimeSec = 0.004f,
                                DurationSec = dur,
                                Gain = MathEx.Clamp(0.68f * force, 0.28f, 1.3f),
                                MaterialA = matA, MaterialB = matB,
                                ShapeA = shapeA, ShapeB = shapeB,
                                SizeAMm = 95f, SizeBMm = 160f,
                                SpeedMs = spd * 0.65f, SpeedEndMs = spd * 1.25f,
                                NormalLoad = MathEx.Clamp01(MathEx.Lerp(0.45f, 0.85f, tight) * force),
                                Roughness = 0.34f,
                                Resonance = 0.24f,
                                Pan = -0.03f
                            },
                            new AtomicLayer
                            {
                                Kind = AtomicPrimitiveKind.RailSlide,
                                TimeSec = 0.006f,
                                DurationSec = dur * 0.95f,
                                Gain = MathEx.Clamp(0.82f * force, 0.30f, 1.4f),
                                MaterialA = matA, MaterialB = matB,
                                ShapeA = shapeA, ShapeB = shapeB,
                                SizeAMm = 95f, SizeBMm = 165f,
                                SpeedMs = spd * 0.72f, SpeedEndMs = spd * 1.30f,
                                NormalLoad = MathEx.Clamp01(MathEx.Lerp(0.48f, 0.86f, tight) * force),
                                Roughness = 0.28f,
                                Resonance = 0.22f,
                                Pan = 0.02f
                            },
                            new AtomicLayer
                            {
                                Kind = AtomicPrimitiveKind.MaterialImpact,
                                TimeSec = 0.004f + dur,
                                DurationSec = 0.08f,
                                Gain = MathEx.Clamp(0.95f * force, 0.35f, 1.6f),
                                MaterialA = matA, MaterialB = matB,
                                ShapeA = shapeA, ShapeB = shapeB,
                                SizeAMm = 95f, SizeBMm = 180f,
                                SpeedMs = MathEx.Clamp(3.4f * force, 1.0f, 11.0f),
                                NormalLoad = MathEx.Lerp(0.60f, 0.95f, tight),
                                Resonance = 0.24f,
                                Pan = 0.0f
                            }
                        };
                    }),

                new ActionPartDefinition(
                    "push_rebound",
                    ActionPartCategory.SlideFriction,
                    "押し込む・引き戻す",
                    "Push and Rebound",
                    "Guided stroke coupled with coil spring tension and mechanical stop engagement.",
                    ActionPartVisualKind.SlideRail,
                    allowDirectManipulation: true,
                    (matA, shapeA, matB, shapeB, tempo, force, tight) =>
                    {
                        float strokeDur = MathEx.Clamp(0.11f / tempo, 0.045f, 0.45f);
                        float spd = MathEx.Clamp(2.8f * tempo, 0.8f, 11.0f);
                        return new List<AtomicLayer>
                        {
                            new AtomicLayer
                            {
                                Kind = AtomicPrimitiveKind.RailSlide,
                                TimeSec = 0.004f,
                                DurationSec = strokeDur,
                                Gain = MathEx.Clamp(0.86f * force, 0.35f, 1.5f),
                                MaterialA = matA, MaterialB = matB,
                                ShapeA = shapeA, ShapeB = shapeB,
                                SizeAMm = 75f, SizeBMm = 220f,
                                SpeedMs = spd * 0.8f, SpeedEndMs = spd * 1.35f,
                                NormalLoad = MathEx.Clamp01(MathEx.Lerp(0.55f, 0.90f, tight) * force),
                                Roughness = 0.32f,
                                Resonance = 0.20f,
                                Pan = -0.02f
                            },
                            new AtomicLayer
                            {
                                Kind = AtomicPrimitiveKind.CoilSpring,
                                TimeSec = 0.008f,
                                DurationSec = strokeDur * 1.25f,
                                Gain = MathEx.Clamp(0.45f * force, 0.20f, 1.1f),
                                MaterialA = matA, MaterialB = matB,
                                ShapeA = ShapeKind.Cylinder, ShapeB = shapeB,
                                SizeAMm = 18f, SizeBMm = 160f,
                                SpeedMs = spd * 0.7f, SpeedEndMs = spd * 1.1f,
                                Q = MathEx.Lerp(3.2f, 5.2f, tight),
                                Resonance = 0.22f,
                                Pan = 0.03f
                            },
                            new AtomicLayer
                            {
                                Kind = AtomicPrimitiveKind.MechLatch,
                                TimeSec = 0.004f + strokeDur,
                                DurationSec = 0.045f,
                                Gain = MathEx.Clamp(0.92f * force, 0.35f, 1.5f),
                                MaterialA = matA, MaterialB = matB,
                                ShapeA = shapeA, ShapeB = shapeB,
                                SizeAMm = 28f, SizeBMm = 210f,
                                SpeedMs = MathEx.Clamp(4.6f * force, 1.2f, 11.0f),
                                NormalLoad = MathEx.Lerp(0.65f, 0.95f, tight),
                                Resonance = 0.18f,
                                Pan = 0.01f
                            }
                        };
                    }),

                // --- 2. ロック・スイッチ系 ---
                new ActionPartDefinition(
                    "latch_engage",
                    ActionPartCategory.LockSwitch,
                    "カチッと噛み合う",
                    "Catch Engage",
                    "Short mechanical catch engagement followed by a crisp secondary click.",
                    ActionPartVisualKind.LockSwitch,
                    allowDirectManipulation: true,
                    (matA, shapeA, matB, shapeB, tempo, force, tight) => new List<AtomicLayer>
                    {
                        new AtomicLayer
                        {
                            Kind = AtomicPrimitiveKind.MechLatch,
                            TimeSec = 0.002f,
                            DurationSec = 0.045f,
                            Gain = MathEx.Clamp(0.95f * force, 0.35f, 1.6f),
                            MaterialA = matA, MaterialB = matB,
                            ShapeA = shapeA, ShapeB = shapeB,
                            SizeAMm = 22f, SizeBMm = 165f,
                            SpeedMs = MathEx.Clamp(4.8f * force, 1.2f, 11.0f),
                            NormalLoad = MathEx.Lerp(0.60f, 0.95f, tight),
                            AttackMs = MathEx.Lerp(0.28f, 0.14f, tight),
                            DecayMs = MathEx.Lerp(22f, 12f, tight),
                            Resonance = 0.20f,
                            Pan = 0.0f
                        },
                        new AtomicLayer
                        {
                            Kind = AtomicPrimitiveKind.HardClick,
                            TimeSec = 0.002f + MathEx.Clamp(0.014f / tempo, 0.006f, 0.030f),
                            DurationSec = 0.016f,
                            Gain = MathEx.Clamp(0.55f * force, 0.20f, 1.1f),
                            MaterialA = matA, MaterialB = matB,
                            FreqStartHz = MathEx.Lerp(2400f, 4400f, tight),
                            AttackMs = 0.22f,
                            DecayMs = 8f,
                            Pan = 0.03f
                        }
                    }),

                new ActionPartDefinition(
                    "lock_toggle",
                    ActionPartCategory.LockSwitch,
                    "ロックを外す・掛ける",
                    "Lock Engage or Release",
                    "Two-stage mechanical lock actuation with catch engagement and body stop impact.",
                    ActionPartVisualKind.LockSwitch,
                    allowDirectManipulation: true,
                    (matA, shapeA, matB, shapeB, tempo, force, tight) =>
                    {
                        float gap = MathEx.Clamp(0.042f / tempo, 0.018f, 0.12f);
                        return new List<AtomicLayer>
                        {
                            new AtomicLayer
                            {
                                Kind = AtomicPrimitiveKind.MechLatch,
                                TimeSec = 0.002f,
                                DurationSec = 0.055f,
                                Gain = MathEx.Clamp(0.92f * force, 0.35f, 1.6f),
                                MaterialA = matA, MaterialB = matB,
                                ShapeA = shapeA, ShapeB = shapeB,
                                SizeAMm = 28f, SizeBMm = 190f,
                                SpeedMs = MathEx.Clamp(5.2f * force, 1.4f, 11.0f),
                                NormalLoad = MathEx.Lerp(0.65f, 0.96f, tight),
                                Resonance = 0.24f,
                                Pan = -0.02f
                            },
                            new AtomicLayer
                            {
                                Kind = AtomicPrimitiveKind.MaterialImpact,
                                TimeSec = 0.002f + gap,
                                DurationSec = 0.11f,
                                Gain = MathEx.Clamp(0.78f * force, 0.30f, 1.4f),
                                MaterialA = matA, MaterialB = matB,
                                ShapeA = shapeA, ShapeB = shapeB,
                                SizeAMm = 45f, SizeBMm = 210f,
                                SpeedMs = MathEx.Clamp(3.8f * force, 1.0f, 10.0f),
                                NormalLoad = MathEx.Lerp(0.55f, 0.90f, tight),
                                Resonance = MathEx.Lerp(0.38f, 0.20f, tight),
                                Pan = 0.03f
                            }
                        };
                    }),

                new ActionPartDefinition(
                    "switch_toggle",
                    ActionPartCategory.LockSwitch,
                    "スイッチを押す・戻す",
                    "Switch Actuation",
                    "Crisp actuation click coupled with small spring tension and return catch.",
                    ActionPartVisualKind.LockSwitch,
                    allowDirectManipulation: true,
                    (matA, shapeA, matB, shapeB, tempo, force, tight) =>
                    {
                        float releaseDelay = MathEx.Clamp(0.068f / tempo, 0.025f, 0.18f);
                        return new List<AtomicLayer>
                        {
                            new AtomicLayer
                            {
                                Kind = AtomicPrimitiveKind.HardClick,
                                TimeSec = 0.002f,
                                DurationSec = 0.018f,
                                Gain = MathEx.Clamp(0.84f * force, 0.30f, 1.4f),
                                MaterialA = matA, MaterialB = matB,
                                FreqStartHz = MathEx.Lerp(2200f, 4200f, tight),
                                AttackMs = 0.18f,
                                DecayMs = 7f,
                                Pan = -0.02f
                            },
                            new AtomicLayer
                            {
                                Kind = AtomicPrimitiveKind.CoilSpring,
                                TimeSec = 0.005f,
                                DurationSec = releaseDelay * 0.95f,
                                Gain = MathEx.Clamp(0.36f * force, 0.16f, 0.95f),
                                MaterialA = matA, MaterialB = matB,
                                ShapeA = ShapeKind.Cylinder, ShapeB = shapeB,
                                SizeAMm = 12f, SizeBMm = 65f,
                                SpeedMs = 2.2f,
                                Q = 3.8f,
                                Resonance = 0.18f,
                                Pan = 0.0f
                            },
                            new AtomicLayer
                            {
                                Kind = AtomicPrimitiveKind.MechLatch,
                                TimeSec = 0.002f + releaseDelay,
                                DurationSec = 0.032f,
                                Gain = MathEx.Clamp(0.76f * force, 0.28f, 1.35f),
                                MaterialA = matA, MaterialB = matB,
                                ShapeA = shapeA, ShapeB = shapeB,
                                SizeAMm = 16f, SizeBMm = 80f,
                                SpeedMs = MathEx.Clamp(3.6f * force, 1.0f, 9.0f),
                                NormalLoad = MathEx.Lerp(0.50f, 0.88f, tight),
                                Resonance = 0.16f,
                                Pan = 0.02f
                            }
                        };
                    }),

                new ActionPartDefinition(
                    "button_press",
                    ActionPartCategory.LockSwitch,
                    "ボタンを押し込む",
                    "Button Press",
                    "Initial contact click followed by bottom-out body impact.",
                    ActionPartVisualKind.LockSwitch,
                    allowDirectManipulation: true,
                    (matA, shapeA, matB, shapeB, tempo, force, tight) =>
                    {
                        float bottomDelay = MathEx.Clamp(0.026f / tempo, 0.010f, 0.075f);
                        return new List<AtomicLayer>
                        {
                            new AtomicLayer
                            {
                                Kind = AtomicPrimitiveKind.HardClick,
                                TimeSec = 0.002f,
                                DurationSec = 0.016f,
                                Gain = MathEx.Clamp(0.72f * force, 0.26f, 1.3f),
                                MaterialA = matA, MaterialB = matB,
                                FreqStartHz = MathEx.Lerp(1800f, 3600f, tight),
                                AttackMs = 0.25f,
                                DecayMs = 8f,
                                Pan = -0.01f
                            },
                            new AtomicLayer
                            {
                                Kind = AtomicPrimitiveKind.MaterialImpact,
                                TimeSec = 0.002f + bottomDelay,
                                DurationSec = 0.075f,
                                Gain = MathEx.Clamp(0.92f * force, 0.34f, 1.5f),
                                MaterialA = matA, MaterialB = matB,
                                ShapeA = shapeA, ShapeB = shapeB,
                                SizeAMm = 26f, SizeBMm = 110f,
                                SpeedMs = MathEx.Clamp(3.2f * force, 0.9f, 9.5f),
                                NormalLoad = MathEx.Lerp(0.55f, 0.90f, tight),
                                Resonance = 0.22f,
                                Pan = 0.01f
                            }
                        };
                    }),

                // --- 3. 回転・歯車・ダイヤル系 ---
                new ActionPartDefinition(
                    "dial_detent",
                    ActionPartCategory.RotateGear,
                    "カチカチ回す（ダイヤル）",
                    "Stepped Detent Turn",
                    "Stepped rotational detent click train terminating in a settling catch.",
                    ActionPartVisualKind.RatchetGear,
                    allowDirectManipulation: true,
                    (matA, shapeA, matB, shapeB, tempo, force, tight) =>
                    {
                        float dur = MathEx.Clamp(0.32f / tempo, 0.12f, 0.95f);
                        float rate = MathEx.Clamp(11f * tempo, 4f, 36f);
                        return new List<AtomicLayer>
                        {
                            new AtomicLayer
                            {
                                Kind = AtomicPrimitiveKind.RatchetTrain,
                                TimeSec = 0.004f,
                                DurationSec = dur,
                                Gain = MathEx.Clamp(0.88f * force, 0.34f, 1.5f),
                                MaterialA = matA, MaterialB = matB,
                                ShapeA = ShapeKind.Cylinder, ShapeB = shapeB,
                                SizeAMm = 34f, SizeBMm = 120f,
                                RateStartHz = rate,
                                RateEndHz = rate * 0.85f,
                                Regularity = MathEx.Lerp(0.72f, 0.96f, tight),
                                SpeedMs = MathEx.Clamp(2.8f * force, 0.9f, 8.5f),
                                Resonance = 0.22f,
                                Pan = 0.0f
                            },
                            new AtomicLayer
                            {
                                Kind = AtomicPrimitiveKind.MechLatch,
                                TimeSec = 0.004f + dur,
                                DurationSec = 0.036f,
                                Gain = MathEx.Clamp(0.68f * force, 0.25f, 1.2f),
                                MaterialA = matA, MaterialB = matB,
                                ShapeA = shapeA, ShapeB = shapeB,
                                SizeAMm = 20f, SizeBMm = 110f,
                                SpeedMs = MathEx.Clamp(3.4f * force, 1.0f, 8.5f),
                                NormalLoad = 0.72f,
                                Resonance = 0.18f,
                                Pan = 0.02f
                            }
                        };
                    }),

                new ActionPartDefinition(
                    "gear_turn",
                    ActionPartCategory.RotateGear,
                    "歯車を回す",
                    "Gear Train Rotation",
                    "Periodic toothed mechanical train paired with continuous bearing friction.",
                    ActionPartVisualKind.RatchetGear,
                    allowDirectManipulation: true,
                    (matA, shapeA, matB, shapeB, tempo, force, tight) =>
                    {
                        float dur = MathEx.Clamp(0.42f / tempo, 0.16f, 1.2f);
                        float rate = MathEx.Clamp(20f * tempo, 7f, 52f);
                        return new List<AtomicLayer>
                        {
                            new AtomicLayer
                            {
                                Kind = AtomicPrimitiveKind.RatchetTrain,
                                TimeSec = 0.004f,
                                DurationSec = dur,
                                Gain = MathEx.Clamp(0.90f * force, 0.35f, 1.5f),
                                MaterialA = matA, MaterialB = matB,
                                ShapeA = ShapeKind.Cylinder, ShapeB = shapeB,
                                SizeAMm = 55f, SizeBMm = 160f,
                                RateStartHz = rate,
                                RateEndHz = rate * 1.08f,
                                Regularity = MathEx.Lerp(0.78f, 0.95f, tight),
                                SpeedMs = MathEx.Clamp(3.4f * force, 1.0f, 9.5f),
                                Resonance = 0.26f,
                                Pan = -0.02f
                            },
                            new AtomicLayer
                            {
                                Kind = AtomicPrimitiveKind.MaterialFriction,
                                TimeSec = 0.008f,
                                DurationSec = dur * 0.95f,
                                Gain = MathEx.Clamp(0.46f * force, 0.18f, 1.0f),
                                MaterialA = matA, MaterialB = matB,
                                ShapeA = ShapeKind.Cylinder, ShapeB = shapeB,
                                SizeAMm = 55f, SizeBMm = 160f,
                                SpeedMs = 1.8f,
                                NormalLoad = MathEx.Clamp01(MathEx.Lerp(0.38f, 0.78f, tight) * force),
                                Roughness = 0.32f,
                                Resonance = 0.20f,
                                Pan = 0.03f
                            }
                        };
                    }),

                new ActionPartDefinition(
                    "wind_spring",
                    ActionPartCategory.RotateGear,
                    "巻き上げる（ゼンマイ）",
                    "Spring Winding",
                    "Decelerating stepped winding train coupled with rising coil spring tension.",
                    ActionPartVisualKind.RatchetGear,
                    allowDirectManipulation: true,
                    (matA, shapeA, matB, shapeB, tempo, force, tight) =>
                    {
                        float dur = MathEx.Clamp(0.48f / tempo, 0.18f, 1.3f);
                        float rateStart = MathEx.Clamp(22f * tempo, 8f, 52f);
                        float rateEnd = MathEx.Clamp(11f * tempo, 4f, 30f);
                        return new List<AtomicLayer>
                        {
                            new AtomicLayer
                            {
                                Kind = AtomicPrimitiveKind.RatchetTrain,
                                TimeSec = 0.004f,
                                DurationSec = dur,
                                Gain = MathEx.Clamp(0.88f * force, 0.34f, 1.5f),
                                MaterialA = matA, MaterialB = matB,
                                ShapeA = ShapeKind.Cylinder, ShapeB = shapeB,
                                SizeAMm = 40f, SizeBMm = 150f,
                                RateStartHz = rateStart,
                                RateEndHz = rateEnd,
                                Regularity = MathEx.Lerp(0.75f, 0.94f, tight),
                                SpeedMs = MathEx.Clamp(3.6f * force, 1.0f, 9.5f),
                                Resonance = 0.24f,
                                Pan = -0.02f
                            },
                            new AtomicLayer
                            {
                                Kind = AtomicPrimitiveKind.CoilSpring,
                                TimeSec = 0.015f,
                                DurationSec = dur * 0.95f,
                                Gain = MathEx.Clamp(0.48f * force, 0.20f, 1.1f),
                                MaterialA = matA, MaterialB = matB,
                                ShapeA = ShapeKind.Cylinder, ShapeB = shapeB,
                                SizeAMm = 22f, SizeBMm = 140f,
                                SpeedMs = 1.8f,
                                SpeedEndMs = 3.8f,
                                Q = MathEx.Lerp(3.5f, 6.0f, tight),
                                Resonance = 0.28f,
                                Pan = 0.03f
                            }
                        };
                    }),

                new ActionPartDefinition(
                    "hinge_swing",
                    ActionPartCategory.RotateGear,
                    "蝶番を開閉する",
                    "Pivot Hinge Swing",
                    "Pivot bearing stick-slip friction across an angular sweep.",
                    ActionPartVisualKind.SheetBlade,
                    allowDirectManipulation: true,
                    (matA, shapeA, matB, shapeB, tempo, force, tight) =>
                    {
                        float dur = MathEx.Clamp(0.42f / tempo, 0.16f, 1.3f);
                        float spd = MathEx.Clamp(1.1f * tempo, 0.35f, 5.0f);
                        return new List<AtomicLayer>
                        {
                            new AtomicLayer
                            {
                                Kind = AtomicPrimitiveKind.MaterialFriction,
                                TimeSec = 0.006f,
                                DurationSec = dur,
                                Gain = MathEx.Clamp(0.72f * force, 0.28f, 1.3f),
                                MaterialA = matA, MaterialB = matB,
                                ShapeA = ShapeKind.Cylinder, ShapeB = shapeB,
                                SizeAMm = 36f, SizeBMm = 180f,
                                SpeedMs = spd * 0.7f, SpeedEndMs = spd * 1.1f,
                                NormalLoad = MathEx.Clamp01(MathEx.Lerp(0.50f, 0.90f, tight) * force),
                                Roughness = MathEx.Lerp(0.42f, 0.72f, tight),
                                Unevenness = 0.35f,
                                Resonance = 0.32f,
                                Pan = -0.03f
                            },
                            new AtomicLayer
                            {
                                Kind = AtomicPrimitiveKind.FrictionSlide,
                                TimeSec = 0.015f,
                                DurationSec = dur * 0.88f,
                                Gain = MathEx.Clamp(0.56f * force, 0.22f, 1.1f),
                                FreqStartHz = MathEx.Lerp(620f, 1180f, tight),
                                FreqEndHz = MathEx.Lerp(880f, 1620f, tight),
                                Q = MathEx.Lerp(6.0f, 12.0f, tight),
                                Roughness = 0.45f,
                                ModRateHz = 14f,
                                ModDepth = 0.35f,
                                Pan = 0.03f
                            }
                        };
                    }),

                // --- 4. バネ・弾性・衝撃系 ---
                new ActionPartDefinition(
                    "spring_release",
                    ActionPartCategory.SpringImpact,
                    "バネが弾ける",
                    "Coil Spring Release",
                    "Mechanical release trigger followed by damped helical coil spring oscillation.",
                    ActionPartVisualKind.CoilSpring,
                    allowDirectManipulation: true,
                    (matA, shapeA, matB, shapeB, tempo, force, tight) => new List<AtomicLayer>
                    {
                        new AtomicLayer
                        {
                            Kind = AtomicPrimitiveKind.MechLatch,
                            TimeSec = 0.002f,
                            DurationSec = 0.030f,
                            Gain = MathEx.Clamp(0.62f * force, 0.22f, 1.2f),
                            MaterialA = matA, MaterialB = matB,
                            ShapeA = shapeA, ShapeB = shapeB,
                            SizeAMm = 18f, SizeBMm = 120f,
                            SpeedMs = MathEx.Clamp(3.6f * force, 1.0f, 9.5f),
                            NormalLoad = 0.70f,
                            Resonance = 0.18f,
                            Pan = -0.02f
                        },
                        new AtomicLayer
                        {
                            Kind = AtomicPrimitiveKind.CoilSpring,
                            TimeSec = 0.005f,
                            DurationSec = MathEx.Clamp(0.46f / tempo, 0.18f, 1.4f),
                            Gain = MathEx.Clamp(0.95f * force, 0.38f, 1.6f),
                            MaterialA = matA, MaterialB = matB,
                            ShapeA = ShapeKind.Cylinder, ShapeB = shapeB,
                            SizeAMm = 26f, SizeBMm = 180f,
                            SpeedMs = 4.5f,
                            SpeedEndMs = 0.8f,
                            Q = MathEx.Lerp(4.2f, 7.8f, tight),
                            ModRateHz = 18f,
                            ModDepth = 0.22f,
                            Resonance = MathEx.Lerp(0.55f, 0.32f, tight),
                            Pan = 0.02f
                        }
                    }),

                new ActionPartDefinition(
                    "heavy_stop",
                    ActionPartCategory.SpringImpact,
                    "ガツンと突き当たる",
                    "Heavy End Stop",
                    "High-energy rigid body impact coupled with low-frequency structural body resonance.",
                    ActionPartVisualKind.ResonatorPulse,
                    allowDirectManipulation: true,
                    (matA, shapeA, matB, shapeB, tempo, force, tight) => new List<AtomicLayer>
                    {
                        new AtomicLayer
                        {
                            Kind = AtomicPrimitiveKind.MaterialImpact,
                            TimeSec = 0.002f,
                            DurationSec = 0.18f,
                            Gain = MathEx.Clamp(1.05f * force, 0.40f, 1.7f),
                            MaterialA = matA, MaterialB = matB,
                            ShapeA = shapeA, ShapeB = shapeB,
                            SizeAMm = 135f, SizeBMm = 280f,
                            SpeedMs = MathEx.Clamp(7.2f * force, 1.8f, 15.0f),
                            NormalLoad = MathEx.Lerp(0.75f, 1.0f, tight),
                            Resonance = MathEx.Lerp(0.36f, 0.20f, tight),
                            Pan = 0.0f
                        },
                        new AtomicLayer
                        {
                            Kind = AtomicPrimitiveKind.ModalBody,
                            TimeSec = 0.004f,
                            DurationSec = MathEx.Clamp(0.24f / tempo, 0.10f, 0.70f),
                            Gain = MathEx.Clamp(0.52f * force, 0.20f, 1.1f),
                            FreqStartHz = MathEx.Lerp(180f, 340f, tight),
                            AttackMs = 0.45f,
                            DecayMs = MathEx.Lerp(95f, 45f, tight),
                            Q = 1.6f,
                            Inharmonicity = 0.45f,
                            Pan = 0.0f
                        }
                    }),

                new ActionPartDefinition(
                    "light_tap",
                    ActionPartCategory.SpringImpact,
                    "軽くコツンと当たる",
                    "Light Contact Tap",
                    "Low-energy body contact paired with a brief high-frequency click.",
                    ActionPartVisualKind.LockSwitch,
                    allowDirectManipulation: true,
                    (matA, shapeA, matB, shapeB, tempo, force, tight) => new List<AtomicLayer>
                    {
                        new AtomicLayer
                        {
                            Kind = AtomicPrimitiveKind.MaterialImpact,
                            TimeSec = 0.002f,
                            DurationSec = 0.085f,
                            Gain = MathEx.Clamp(0.84f * force, 0.30f, 1.4f),
                            MaterialA = matA, MaterialB = matB,
                            ShapeA = shapeA, ShapeB = shapeB,
                            SizeAMm = 32f, SizeBMm = 140f,
                            SpeedMs = MathEx.Clamp(2.4f * force, 0.7f, 7.5f),
                            NormalLoad = 0.45f,
                            Resonance = MathEx.Lerp(0.34f, 0.18f, tight),
                            Pan = -0.01f
                        },
                        new AtomicLayer
                        {
                            Kind = AtomicPrimitiveKind.HardClick,
                            TimeSec = 0.002f,
                            DurationSec = 0.014f,
                            Gain = MathEx.Clamp(0.46f * force, 0.18f, 0.95f),
                            MaterialA = matA, MaterialB = matB,
                            FreqStartHz = MathEx.Lerp(2600f, 4800f, tight),
                            AttackMs = 0.20f,
                            DecayMs = 6f,
                            Pan = 0.01f
                        }
                    }),

                new ActionPartDefinition(
                    "rattle_settle",
                    ActionPartCategory.SpringImpact,
                    "ガタッと揺れる・収まる",
                    "Multi-Bounce Settle",
                    "Decaying sequence of three rigid-body impacts settling to rest.",
                    ActionPartVisualKind.ResonatorPulse,
                    allowDirectManipulation: true,
                    (matA, shapeA, matB, shapeB, tempo, force, tight) =>
                    {
                        float t1 = MathEx.Clamp(0.055f / tempo, 0.022f, 0.14f);
                        float t2 = t1 + MathEx.Clamp(0.038f / tempo, 0.016f, 0.10f);
                        return new List<AtomicLayer>
                        {
                            new AtomicLayer
                            {
                                Kind = AtomicPrimitiveKind.MaterialImpact,
                                TimeSec = 0.002f,
                                DurationSec = 0.09f,
                                Gain = MathEx.Clamp(0.92f * force, 0.35f, 1.5f),
                                MaterialA = matA, MaterialB = matB,
                                ShapeA = shapeA, ShapeB = shapeB,
                                SizeAMm = 72f, SizeBMm = 210f,
                                SpeedMs = MathEx.Clamp(4.2f * force, 1.1f, 11.0f),
                                NormalLoad = 0.65f,
                                Resonance = 0.26f,
                                Pan = -0.04f
                            },
                            new AtomicLayer
                            {
                                Kind = AtomicPrimitiveKind.MaterialImpact,
                                TimeSec = 0.002f + t1,
                                DurationSec = 0.075f,
                                Gain = MathEx.Clamp(0.58f * force, 0.22f, 1.1f),
                                MaterialA = matA, MaterialB = matB,
                                ShapeA = shapeA, ShapeB = shapeB,
                                SizeAMm = 66f, SizeBMm = 210f,
                                SpeedMs = MathEx.Clamp(2.5f * force, 0.7f, 7.5f),
                                NormalLoad = 0.50f,
                                Resonance = 0.22f,
                                Pan = 0.04f
                            },
                            new AtomicLayer
                            {
                                Kind = AtomicPrimitiveKind.MaterialImpact,
                                TimeSec = 0.002f + t2,
                                DurationSec = 0.060f,
                                Gain = MathEx.Clamp(0.36f * force, 0.14f, 0.85f),
                                MaterialA = matA, MaterialB = matB,
                                ShapeA = shapeA, ShapeB = shapeB,
                                SizeAMm = 58f, SizeBMm = 210f,
                                SpeedMs = MathEx.Clamp(1.5f * force, 0.5f, 5.0f),
                                NormalLoad = 0.40f,
                                Resonance = 0.18f,
                                Pan = -0.02f
                            }
                        };
                    }),

                // --- 5. 空気・流体・連続駆動系 ---
                new ActionPartDefinition(
                    "air_bleed",
                    ActionPartCategory.AirDrive,
                    "シュッと空気が抜ける",
                    "Pressurized Air Bleed",
                    "Brief valve click followed by decaying turbulent vortex airflow.",
                    ActionPartVisualKind.ResonatorPulse,
                    allowDirectManipulation: true,
                    (matA, shapeA, matB, shapeB, tempo, force, tight) =>
                    {
                        float dur = MathEx.Clamp(0.28f / tempo, 0.10f, 0.90f);
                        return new List<AtomicLayer>
                        {
                            new AtomicLayer
                            {
                                Kind = AtomicPrimitiveKind.HardClick,
                                TimeSec = 0.002f,
                                DurationSec = 0.015f,
                                Gain = MathEx.Clamp(0.45f * force, 0.16f, 0.95f),
                                MaterialA = matA, MaterialB = matB,
                                FreqStartHz = 2800f,
                                AttackMs = 0.30f,
                                DecayMs = 7f,
                                Pan = 0.0f
                            },
                            new AtomicLayer
                            {
                                Kind = AtomicPrimitiveKind.VortexTone,
                                TimeSec = 0.004f,
                                DurationSec = dur,
                                Gain = MathEx.Clamp(0.88f * force, 0.35f, 1.5f),
                                FreqStartHz = MathEx.Lerp(1650f, 3200f, tight),
                                FreqEndHz = MathEx.Lerp(780f, 1450f, tight),
                                AttackMs = 6f,
                                DecayMs = dur * 820f,
                                Q = MathEx.Lerp(1.2f, 2.8f, tight),
                                Roughness = 0.78f,
                                Pan = 0.0f
                            }
                        };
                    }),

                new ActionPartDefinition(
                    "motor_run_stop",
                    ActionPartCategory.AirDrive,
                    "モーターが唸る・止まる",
                    "Rotary Drive Spindown",
                    "Decelerating rotating housing excitation paired with continuous contact friction.",
                    ActionPartVisualKind.RatchetGear,
                    allowDirectManipulation: true,
                    (matA, shapeA, matB, shapeB, tempo, force, tight) =>
                    {
                        float dur = MathEx.Clamp(0.68f / tempo, 0.25f, 1.80f);
                        float startHz = MathEx.Clamp(110f * tempo, 45f, 260f);
                        float endHz = MathEx.Clamp(32f * tempo, 16f, 90f);
                        return new List<AtomicLayer>
                        {
                            new AtomicLayer
                            {
                                Kind = AtomicPrimitiveKind.RotorHousing,
                                TimeSec = 0.004f,
                                DurationSec = dur,
                                Gain = MathEx.Clamp(0.88f * force, 0.34f, 1.5f),
                                MaterialA = matA, MaterialB = matB,
                                ShapeA = ShapeKind.Cylinder, ShapeB = shapeB,
                                SizeAMm = 48f, SizeBMm = 180f,
                                FreqStartHz = startHz,
                                FreqEndHz = endHz,
                                RateStartHz = startHz * 0.5f,
                                RateEndHz = endHz * 0.5f,
                                NormalLoad = MathEx.Lerp(0.45f, 0.85f, tight),
                                Resonance = 0.30f,
                                Pan = 0.0f
                            },
                            new AtomicLayer
                            {
                                Kind = AtomicPrimitiveKind.FrictionSlide,
                                TimeSec = 0.010f,
                                DurationSec = dur * 0.92f,
                                Gain = MathEx.Clamp(0.36f * force, 0.14f, 0.85f),
                                FreqStartHz = startHz * 9f,
                                FreqEndHz = endHz * 6f,
                                Q = 2.4f,
                                Roughness = 0.55f,
                                Pan = 0.02f
                            }
                        };
                    })
            };
        }
    }
}
