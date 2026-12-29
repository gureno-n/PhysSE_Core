using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace PhysSE.Core
{
    public sealed class AmbientScatterLayer
    {
        public PhysSESceneState State { get; set; }
        public float Weight { get; set; } = 1.0f;
        public float? MinDistanceM { get; set; }
        public float? MaxDistanceM { get; set; }
        public float? MinElevationDeg { get; set; }
        public float? MaxElevationDeg { get; set; }
    }

    public sealed class RenderResult
    {
        public float[] Samples { get; }
        public int Channels { get; }
        public int SampleRate { get; }
        public int FrameCount => Channels > 0 ? Samples.Length / Channels : 0;
        public float DurationSec => SampleRate > 0 ? (float)FrameCount / SampleRate : 0f;
        public float PeakLinear { get; }
        public float PeakDb { get; }
        public float RmsDb { get; }
        public bool WasSoftLimited { get; }
        public SimulationTimeline Timeline { get; }
        public double RenderTimeMs { get; }
        public float TrimLeadOffsetSec { get; }
        public InverseRenderDiagnostics InverseDiagnostics { get; }

        public RenderResult(
            float[] samples,
            int channels,
            int sampleRate,
            float peakLinear,
            float rmsLinear,
            bool wasSoftLimited,
            SimulationTimeline timeline,
            double renderTimeMs,
            float trimLeadOffsetSec = 0f,
            InverseRenderDiagnostics inverseDiagnostics = null)
        {
            Samples = samples;
            Channels = channels;
            SampleRate = sampleRate;
            PeakLinear = peakLinear;
            PeakDb = MathEx.LinearToDb(peakLinear);
            RmsDb = MathEx.LinearToDb(rmsLinear);
            WasSoftLimited = wasSoftLimited;
            Timeline = timeline;
            RenderTimeMs = renderTimeMs;
            TrimLeadOffsetSec = trimLeadOffsetSec;
            InverseDiagnostics = inverseDiagnostics;
        }
    }

    public sealed class PhenomenonDescriptor
    {
        public PhenomenonId Id { get; }
        public string SnakeCaseId { get; }
        public string Status { get; }
        public bool SupportsGenerateMaterial { get; }
        public string Description { get; }

        public PhenomenonDescriptor(
            PhenomenonId id,
            string snakeCaseId,
            string status,
            bool supportsGenerateMaterial,
            string description)
        {
            Id = id;
            SnakeCaseId = snakeCaseId;
            Status = status;
            SupportsGenerateMaterial = supportsGenerateMaterial;
            Description = description;
        }
    }

    /// <summary>
    /// シーン状態 DTO から決定論的に物理音響波形を生成するメインファサード。
    /// </summary>
    public static class PhysSEEngine
    {
        /// <summary>
        /// Core・MCP tools/list・inspect_capabilities で単一共有する物理現象の公式カタログ。
        /// </summary>
        public static readonly System.Collections.Generic.IReadOnlyList<PhenomenonDescriptor> PhenomenaCatalog =
            new System.Collections.ObjectModel.ReadOnlyCollection<PhenomenonDescriptor>(new[]
            {
                new PhenomenonDescriptor(PhenomenonId.ContactFluid, "contact_fluid", "supported", true, "2物体衝突・摩擦・転がり・脆性破壊・統一水流体音響"),
                new PhenomenonDescriptor(PhenomenonId.FlowingWater, "flowing_water", "supported", true, "流量・落差・乱流・巻き込まれた気泡による連続流水音モデル"),
                new PhenomenonDescriptor(PhenomenonId.AirWind, "air_wind", "supported", true, "風切り音・気流乱流・カルマン渦放出モデル"),
                new PhenomenonDescriptor(PhenomenonId.BalloonBurst, "balloon_burst", "supported", true, "膜破裂・急激膨張圧力波モデル"),
                new PhenomenonDescriptor(PhenomenonId.FlameCombustion, "flame_combustion", "supported", true, "燃焼音・爆燃・連続パルス燃焼モデル"),
                new PhenomenonDescriptor(PhenomenonId.PaperSheet, "paper_sheet", "supported", true, "紙・シートのめくり／折れ／裂けモデル"),
                new PhenomenonDescriptor(PhenomenonId.SpringRatchet, "spring_ratchet", "supported", true, "ばね・ラチェット機構モデル"),
                new PhenomenonDescriptor(PhenomenonId.SizzleCut, "sizzle_cut", "supported", true, "揚げ物・焼き音・切断モデル"),
                new PhenomenonDescriptor(PhenomenonId.CompoundAction, "compound_action", "supported", true, "複合ステップ物理アクションモデル"),
                new PhenomenonDescriptor(PhenomenonId.AtomicRecipe, "atomic_recipe", "dedicated_tool", false, "15プリミティブ原子レシピ（MCP では synthesize_recipe ツールを使用）"),
                new PhenomenonDescriptor(PhenomenonId.InverseScene, "inverse_scene", "dedicated_tool", false, "3D物理構造・運動仕様からの逆算連成合成（MCP では synthesize_inverse ツールを使用）")
            });

        public static string GetPhenomenonSnakeCase(PhenomenonId id)
        {
            for (int i = 0; i < PhenomenaCatalog.Count; i++)
            {
                if (PhenomenaCatalog[i].Id == id)
                    return PhenomenaCatalog[i].SnakeCaseId;
            }
            return "contact_fluid";
        }

        public static void ValidateRenderablePhenomenon(PhenomenonId phenomenon)
        {
            if (!Enum.IsDefined(typeof(PhenomenonId), phenomenon))
            {
                throw new ArgumentOutOfRangeException(nameof(phenomenon), $"未定義の物理現象です: '{phenomenon}'");
            }
        }
        /// <summary>
        /// UI の 3 モード（Single / Compound / Ambient）と現象指定・散乱フラグを整合させ、
        /// 実行すべき正規化モードを解決する。後方互換のため、明示フラグや連続現象が指定された場合は適切に昇格する。
        /// </summary>
        public static SynthesisMode ResolveEffectiveMode(PhysSESceneState state)
        {
            if (state == null) return SynthesisMode.Single;

            if (state.Simulation != null && state.Simulation.EnableAmbientScatter)
                return SynthesisMode.Ambient;

            if (state.SynthesisMode == SynthesisMode.Ambient)
                return SynthesisMode.Ambient;

            if (state.Phenomenon == PhenomenonId.AirWind || state.Phenomenon == PhenomenonId.FlowingWater)
                return SynthesisMode.Ambient;

            if (state.Phenomenon == PhenomenonId.FlameCombustion
                && !CombustionSynthesizer.IsSingleShot(state.Phenomenon, state.Combustion))
                return SynthesisMode.Ambient;

            if (state.Phenomenon == PhenomenonId.CompoundAction
                && state.CompoundAction != null
                && state.CompoundAction.ActionType == CompoundActionKind.FishSizzle)
                return SynthesisMode.Ambient;

            if (state.SynthesisMode == SynthesisMode.Compound)
                return SynthesisMode.Compound;

            if (state.Phenomenon == PhenomenonId.CompoundAction
                || state.Phenomenon == PhenomenonId.AtomicRecipe
                || state.Phenomenon == PhenomenonId.PaperSheet
                || state.Phenomenon == PhenomenonId.SizzleCut)
                return SynthesisMode.Compound;

            if (state.Phenomenon == PhenomenonId.SpringRatchet)
            {
                bool hasRatchet = state.SpringRatchet != null
                    && state.SpringRatchet.RatchetMix > 1e-3f
                    && (state.SpringRatchet.TeethRateStartHz > 0.1f || state.SpringRatchet.TeethRateEndHz > 0.1f);
                return hasRatchet ? SynthesisMode.Compound : SynthesisMode.Single;
            }

            return SynthesisMode.Single;
        }


        private static void ApplyCompoundActionModulationToRecipe(AtomicRecipe recipe, CompoundActionParams compound)
        {
            if (recipe == null || compound == null) return;

            float tempo = MathEx.Clamp(MathEx.Sanitize(compound.TempoScale, 1.0f), 0.35f, 3.0f);
            float force = MathEx.Clamp(MathEx.Sanitize(compound.ForceScale, 1.0f), 0.2f, 2.2f);
            float tightness = MathEx.Clamp01(MathEx.Sanitize(compound.Tightness, 0.5f));

            bool hasTempo = Math.Abs(tempo - 1.0f) > 1e-4f;
            bool hasForce = Math.Abs(force - 1.0f) > 1e-4f;
            bool hasTight = Math.Abs(tightness - 0.5f) > 1e-4f;
            if (!hasTempo && !hasForce && !hasTight) return;

            float invTempo = 1.0f / tempo;
            float tempoSpeedScale = hasTempo ? (float)Math.Pow(tempo, 0.45) : 1.0f;
            float forceGainScale = hasForce ? (float)Math.Pow(force, 0.7) : 1.0f;
            float tightDelta = (tightness - 0.5f) * 2.0f; // -1 (loose) .. +1 (tight)
            float decayScale = hasTight ? (float)Math.Pow(0.55, tightDelta) : 1.0f;
            float attackScale = hasTight ? (float)Math.Pow(0.70, tightDelta) : 1.0f;
            float qScale = hasTight ? (float)Math.Pow(0.80, tightDelta) : 1.0f;

            if (hasTempo)
            {
                recipe.DurationSec = MathEx.Clamp(recipe.DurationSec * invTempo, 0.05f, 60.0f);
            }

            if (hasTight && recipe.Cavity != null && recipe.Cavity.LengthM > CavityResonator.BypassLengthThresholdM)
            {
                recipe.Cavity.Damping = MathEx.Clamp(recipe.Cavity.Damping + tightDelta * 0.18f, 0.05f, 0.98f);
                recipe.Cavity.ApertureBrightness = MathEx.Clamp(recipe.Cavity.ApertureBrightness + tightDelta * 0.15f, 0.05f, 0.98f);
            }

            if (recipe.Layers == null) return;
            for (int i = 0; i < recipe.Layers.Count; i++)
            {
                AtomicLayer layer = recipe.Layers[i];
                if (layer == null) continue;

                if (hasTempo)
                {
                    layer.TimeSec = Math.Max(0f, layer.TimeSec * invTempo);
                    if (layer.DurationSec > 0f)
                        layer.DurationSec = MathEx.Clamp(layer.DurationSec * invTempo, 0.005f, 30.0f);
                    if (layer.RateStartHz > 0f)
                        layer.RateStartHz = MathEx.Clamp(layer.RateStartHz * tempo, 0.5f, 500f);
                    if (layer.RateEndHz > 0f)
                        layer.RateEndHz = MathEx.Clamp(layer.RateEndHz * tempo, 0.5f, 500f);
                    if (layer.ModRateHz > 0f)
                        layer.ModRateHz = MathEx.Clamp(layer.ModRateHz * tempo, 0.1f, 500f);
                }

                float combinedSpeedScale = tempoSpeedScale * (hasForce ? force : 1.0f);
                if (Math.Abs(combinedSpeedScale - 1.0f) > 1e-4f)
                {
                    if (layer.SpeedMs > 0f)
                        layer.SpeedMs = MathEx.Clamp(layer.SpeedMs * combinedSpeedScale, 0.05f, 100f);
                    if (layer.SpeedEndMs > 0f)
                        layer.SpeedEndMs = MathEx.Clamp(layer.SpeedEndMs * combinedSpeedScale, 0.05f, 100f);
                }

                if (hasForce)
                {
                    if (layer.NormalLoad >= 0f)
                        layer.NormalLoad = MathEx.Clamp01(layer.NormalLoad * force);
                    layer.Gain = MathEx.Clamp(layer.Gain * forceGainScale, 0.01f, 3.0f);
                }

                if (hasTight)
                {
                    if (layer.Hardness >= 0f)
                        layer.Hardness = MathEx.Clamp(layer.Hardness + tightDelta * 0.16f, 0.05f, 0.99f);
                    if (layer.Resonance >= 0f)
                        layer.Resonance = MathEx.Clamp(layer.Resonance - tightDelta * 0.14f, 0.02f, 0.98f);
                    if (layer.DecayMs > 0f)
                        layer.DecayMs = MathEx.Clamp(layer.DecayMs * decayScale, 1.5f, 8000f);
                    if (layer.AttackMs > 0f)
                        layer.AttackMs = MathEx.Clamp(layer.AttackMs * attackScale, 0.05f, 200f);
                    if (layer.Roughness >= 0f)
                        layer.Roughness = MathEx.Clamp(layer.Roughness - tightDelta * 0.10f, 0.02f, 1.0f);
                    if (layer.Q > 0f)
                        layer.Q = MathEx.Clamp(layer.Q * qScale, 0.4f, 32.0f);
                }
            }
        }

        /// <summary>
        /// LLM 汎用レシピ（原子プリミティブ列）を最小オーバーヘッドで直接レンダリングする高速エントリポイント。
        /// リアルタイムゲーム内生成・NativeAOT/DLL 組み込み・MCP ツールから直接呼び出し可能。
        /// </summary>
        public static RenderResult RenderRecipe(AtomicRecipe recipe)
        {
            return RenderRecipe(recipe, 0f);
        }

        /// <summary>
        /// 3D 部品構造・材質・運動仕様（InverseSceneSpec）から連成物理イベントと音響パラメータを導出し波形合成する。
        /// </summary>
        public static RenderResult RenderInverse(InverseSceneSpec spec)
        {
            if (spec == null) throw new ArgumentNullException(nameof(spec));
            return InverseCoupledSynthesizer.Render(spec);
        }

        /// <summary>
        /// 3D 部品構造・材質・運動仕様から導出される物理特性および連成イベント計画（CompiledInversePlan）を返す。
        /// </summary>
        public static CompiledInversePlan CompileInverse(InverseSceneSpec spec)
        {
            if (spec == null) throw new ArgumentNullException(nameof(spec));
            return InverseAcousticsCompiler.Compile(spec);
        }

        private static RenderResult RenderRecipe(AtomicRecipe recipe, float outputGainDb)
        {
            if (recipe == null) throw new ArgumentNullException(nameof(recipe));

            var sw = Stopwatch.StartNew();
            int sampleRate = MathEx.Clamp(recipe.SampleRate, 22050, 96000);
            int requestedChannels = recipe.Channels <= 1 ? 1 : 2;
            int channels = requestedChannels;
            float durationSec = AtomicRecipeSynthesizer.EstimateDurationSec(recipe);
            long totalFrames64 = Math.Max(16L, (long)Math.Ceiling((double)durationSec * sampleRate));
            AudioProcessor.ValidatePcmBufferBudget(totalFrames64, channels, AudioProcessor.MaxPcmBudgetBytes, "RenderRecipe 出力バッファ");
            int totalFrames = (int)totalFrames64;

            float[] buffer = new float[checked(totalFrames * channels)];
            AtomicRecipeSynthesizer.Synthesize(buffer, channels, sampleRate, recipe);

            float revMix = MathEx.Clamp01(MathEx.Sanitize(recipe.ReverbMix, 0f));
            if (revMix > 0.005f)
            {
                float rt60 = MathEx.Clamp(MathEx.Sanitize(recipe.ReverbRt60Sec, 0.8f), 0.15f, 4.0f);
                float distM = MathEx.Clamp(MathEx.Sanitize(recipe.ListenerDistanceM, 0.6f), 0f, 50f);
                // 室容積 (RT60) と観測距離に応じた物理プリディレイ（2〜18ms）で初期反射〜残響の断絶を防止
                float physPreDelayMs = MathEx.Clamp(1.8f + rt60 * 5.0f + Math.Min(distM, 6.0f) * 0.55f, 2.0f, 18.0f);
                buffer = AudioProcessor.ApplySpatialReverb(
                    buffer,
                    ref channels,
                    sampleRate,
                    rt60Sec: rt60,
                    preDelayMs: physPreDelayMs,
                    damping: 0.42f,
                    diffusion: 0.80f,
                    stereoWidth: requestedChannels == 2 ? 0.85f : 0f,
                    wetMix: revMix,
                    dryMix: 1.0f,
                    extendTail: true);

                // 直接 API で channels=1 かつ残響指定された場合もモノ出力契約を維持する
                if (requestedChannels == 1 && channels != 1)
                {
                    buffer = AudioProcessor.ConvertChannels(buffer, ref channels, 1);
                }
            }

            var export = new ExportSettings
            {
                SampleRate = sampleRate,
                BitDepth = WavBitDepth.Pcm16,
                UsagePreset = requestedChannels == 1 ? ExportUsagePreset.VRChatSpatialMonoDry : ExportUsagePreset.StandaloneStereoWet,
                AutoNormalize = recipe.AutoNormalize,
                TargetPeakDb = recipe.TargetPeakDb,
                OutputGainDb = outputGainDb,
                TrimSilence = recipe.TrimSilence
            };

            float[] finalSamples = AudioPostProcessor.Process(
                buffer,
                channels,
                sampleRate,
                export,
                out float peakLinear,
                out float rmsLinear,
                out bool wasLimited,
                out float trimLeadOffsetSec,
                bypassTrimSilence: !recipe.TrimSilence,
                bypassLeadingFade: true);

            var timeline = new SimulationTimeline
            {
                PredictedImpactPoint = Vec3.Zero,
                PredictedImpactTimeSec = 0f,
                AudioActivityEndSec = (float)(finalSamples.Length / Math.Max(1, channels)) / sampleRate
            };

            sw.Stop();
            return new RenderResult(finalSamples, channels, sampleRate, peakLinear, rmsLinear, wasLimited, timeline, sw.Elapsed.TotalMilliseconds, trimLeadOffsetSec);
        }

        public static RenderResult Render(PhysSESceneState state)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            ValidateRenderablePhenomenon(state.Phenomenon);

            if (state.Phenomenon == PhenomenonId.InverseScene || (state.InverseScene != null && state.InverseScene.Spec != null))
            {
                if (state.InverseScene == null || state.InverseScene.Spec == null) throw new InvalidOperationException("InverseScene document is missing.");
                return InverseCoupledSynthesizer.RenderDocument(state.InverseScene);
            }

            var sw = Stopwatch.StartNew();
            SynthesisMode effectiveMode = ResolveEffectiveMode(state);

            // Ambient モード: 粒子散布 (Scatter) または連続環境合成 (AirWind / 連続燃焼 / Sizzle) を統一出口で処理
            if (effectiveMode == SynthesisMode.Ambient && state.Simulation.EnableAmbientScatter)
                return RenderAmbientScatter(state, sw);

            if (state.Phenomenon == PhenomenonId.AtomicRecipe)
            {
                var recipe = (state.AtomicRecipe ?? new AtomicRecipe()).Clone();
                ApplyCompoundActionModulationToRecipe(recipe, state.CompoundAction);
                bool recipeForceMonoDry = state.Export.UsagePreset == ExportUsagePreset.VRChatSpatialMonoDry;
                recipe.SampleRate = MathEx.Clamp(state.Export.SampleRate, 22050, 96000);
                recipe.Channels = recipeForceMonoDry ? 1 : 2;
                if (recipeForceMonoDry)
                    recipe.ReverbMix = 0f;
                recipe.Seed = state.Simulation.Seed;
                recipe.AutoNormalize = state.Export.AutoNormalize;
                recipe.TargetPeakDb = state.Export.TargetPeakDb;
                recipe.TrimSilence = state.Export.TrimSilence;
                if (state.Cavity != null && state.Cavity.LengthM > CavityResonator.BypassLengthThresholdM
                    && (recipe.Cavity == null || recipe.Cavity.LengthM <= CavityResonator.BypassLengthThresholdM))
                {
                    recipe.Cavity = state.Cavity.Clone();
                }
                return RenderRecipe(recipe, state.Export.OutputGainDb);
            }

            if (state.Phenomenon != PhenomenonId.ContactFluid)
            {
                return RenderNonContactPhenomenon(state, sw, effectiveMode);
            }

            int sampleRate = MathEx.Clamp(state.Export.SampleRate, 22050, 96000);
            float baseDurationSec = MathEx.Clamp(state.Simulation.DurationSec, 0.3f, 20.0f);

            var timeline = PhysicsTrajectoryEvaluator.Evaluate(state, state.Simulation.StrictContacts);
            var defA = MaterialLibrary.Get(state.BodyA.Material);
            var defB = MaterialLibrary.Get(state.BodyB.Material);
            bool hasWater = defA.IsLiquid || defB.IsLiquid;

            // 全物理イベント（破壊・飛沫・流体波揺れ・床バウンド・転がり・金属余韻・空洞共鳴）が完全に鎮まるまで録音長を自動拡張
            float requiredTailSec = ComputeRequiredDryTailSec(state, timeline, defA, defB, hasWater, sampleRate);
            float durationSec = state.Export.TrimSilence
                ? MathEx.Clamp(Math.Max(baseDurationSec, requiredTailSec), 0.3f, 20.0f)
                : baseDurationSec;
            int totalSamples = (int)(durationSec * sampleRate);

            float[] dryMono = new float[totalSamples];

            bool hasPhysicalFracture = state.Simulation.EnableDebrisOrSplash
                                       && timeline.PhysicalFractureSeverity > 0.001f
                                       && timeline.FracturedBodyIndex >= 0;
            float resSup = MathEx.Clamp01(state.Simulation.ResonanceSuppression);
            float bubbleSup = MathEx.Clamp01(state.Simulation.BubbleToneSuppression);
            bool forceMonoDry = state.Export.UsagePreset == ExportUsagePreset.VRChatSpatialMonoDry;

            // Legacy renders retain a single point source. The optional emission mixer
            // adds each contact at its own position, using one reusable dry work buffer.
            RoomAcousticsProcessor.ContactEmissionMixer emissionMixer = null;
            if (state.Simulation.SpatializeEmissions)
            {
                long eventCount = (long)timeline.Impacts.Count + timeline.FloorImpacts.Count + timeline.Frictions.Count
                    + timeline.BodyRolls.Count + timeline.DebrisDrops.Count + 1;
                if (totalSamples * eventCount > 120_000_000L)
                    throw new InvalidOperationException("Per-emission spatialization exceeds its render budget. Reduce duration, sample rate, or debris amount.");
                emissionMixer = new RoomAcousticsProcessor.ContactEmissionMixer(sampleRate, totalSamples, state.Microphone,
                    state.Room, forceMonoDry, state.Cavity, resSup);
            }

            // The trajectory can contain contacts of the original outline after a brittle body
            // has fragmented. Its first contact still excites both bodies, but the fractured body
            // ceases to ring as one intact solid during the fracture burst. The other body and the
            // separately rendered fragments keep their normal decay.
            bool brittleFracture = hasPhysicalFracture &&
                (timeline.FracturedBodyIndex == 0 ? defA.CanBrittleFracture : defB.CanBrittleFracture);
            float fractureDamping = 0f;
            float fracturedIntactScale = 1f;
            if (brittleFracture)
            {
                MaterialId fracturedMaterial = timeline.FracturedBodyIndex == 0 ? defA.Id : defB.Id;
                // Full break: 40 dB loss of intact structural vibration within the crack window.
                fractureDamping = 4.60517f * timeline.PhysicalFractureSeverity /
                    DebrisSynthesizer.FractureWindowSec(fracturedMaterial);
                // Use the existing intact-body floor-bounce policy for repeated A/B contacts too.
                fracturedIntactScale = MathEx.Clamp01(1f - 2.8f * timeline.PhysicalFractureSeverity);
            }

            // 1. 衝突イベント合成（剛体モーダル＋物理破壊クラック＋流体シミュレーション）
            for (int i = 0; i < timeline.Impacts.Count; i++)
            {
                var ev = timeline.Impacts[i];
                if (brittleFracture && i > 0)
                {
                    if (fracturedIntactScale <= 0.08f) continue;
                    ev = new ImpactEvent(ev.TimeSec, ev.Position, ev.Normal, ev.NormalSpeed,
                        ev.TangentialSpeed, ev.ImpulseScale * fracturedIntactScale);
                }
                int evSeed = state.Simulation.Seed + i * 131;
                ModalSynthesizer.SynthesizeImpactPair(dryMono, sampleRate, ev, state.BodyA, state.BodyB,
                    evSeed, resSup, 0f, timeline.FracturedBodyIndex == 0 ? fractureDamping : 0f,
                    timeline.FracturedBodyIndex == 1 ? fractureDamping : 0f);
                if (hasWater && i == 0)
                {
                    WaterSynthesizer.SynthesizeWaterImpact(dryMono, sampleRate, ev, state.BodyA, state.BodyB, state.Simulation.DebrisAmount, evSeed + 503, resSup, bubbleSup);
                }
                else if (i == 0 && hasPhysicalFracture)
                {
                    DebrisSynthesizer.SynthesizeFractureCrack(dryMono, sampleRate, ev, state.BodyA, state.BodyB, state.Simulation.DebrisAmount, timeline.PhysicalFractureSeverity, timeline.FracturedBodyIndex, evSeed + 701);
                    DebrisSynthesizer.SynthesizeMicroDebrisCloud(dryMono, sampleRate, ev, state.BodyA, state.BodyB, state.Simulation.DebrisAmount, timeline.PhysicalFractureSeverity, timeline.FracturedBodyIndex, evSeed + 907);
                }
                emissionMixer?.MixAndClear(dryMono, ev.TimeSec, ev.Position);
            }

            // 衝突音OFFでも物理破壊が発生している場合はクラック＆微細破片雲を発生させる
            if (timeline.Impacts.Count == 0 && !hasWater && hasPhysicalFracture)
            {
                float fracSpeed = Math.Max(0.5f, (timeline.EffectiveVelocityA - timeline.EffectiveVelocityB).Length);
                var fracEv = new ImpactEvent(timeline.PredictedImpactTimeSec, timeline.PredictedImpactPoint, Vec3.UnitY, fracSpeed, 0f, 1.0f);
                DebrisSynthesizer.SynthesizeFractureCrack(dryMono, sampleRate, fracEv, state.BodyA, state.BodyB, state.Simulation.DebrisAmount, timeline.PhysicalFractureSeverity, timeline.FracturedBodyIndex, state.Simulation.Seed + 701);
                DebrisSynthesizer.SynthesizeMicroDebrisCloud(dryMono, sampleRate, fracEv, state.BodyA, state.BodyB, state.Simulation.DebrisAmount, timeline.PhysicalFractureSeverity, timeline.FracturedBodyIndex, state.Simulation.Seed + 907);
                emissionMixer?.MixAndClear(dryMono, fracEv.TimeSec, fracEv.Position);
            }

            // 1b. 床面衝突イベント合成（物体Bと同期した物理床での落下・再バウンド）
            // 物体Aが強く脆性破壊した場合は「割れずに残った本体」の床バウンドを抑制し、破片散乱との二重鳴りを防ぐ
            if (state.Room.EnableFloor && timeline.FloorImpacts.Count > 0)
            {
                float intactScale = (hasPhysicalFracture && timeline.FracturedBodyIndex == 0)
                    ? MathEx.Clamp01(1.0f - timeline.PhysicalFractureSeverity * 2.8f)
                    : 1.0f;
                if (intactScale > 0.08f)
                {
                    var floorBody = state.CreateSyncedFloorBodyParams();
                    for (int i = 0; i < timeline.FloorImpacts.Count; i++)
                    {
                        var fev = timeline.FloorImpacts[i];
                        var scaledFev = intactScale < 0.999f
                            ? new ImpactEvent(fev.TimeSec, fev.Position, fev.Normal, fev.NormalSpeed, fev.TangentialSpeed, fev.ImpulseScale * intactScale)
                            : fev;
                        ModalSynthesizer.SynthesizeImpactPair(dryMono, sampleRate, scaledFev, state.BodyA, floorBody, state.Simulation.Seed + 4100 + i * 173, resSup);
                        emissionMixer?.MixAndClear(dryMono, scaledFev.TimeSec, scaledFev.Position);
                    }
                }
            }

            // 2. 摩擦イベント合成
            for (int i = 0; i < timeline.Frictions.Count; i++)
            {
                var ev = timeline.Frictions[i];
                FrictionSynthesizer.SynthesizeFriction(dryMono, sampleRate, ev, state.BodyA, state.BodyB, state.Simulation.Seed + i * 257 + 19, resSup);
                emissionMixer?.MixAndClear(dryMono, ev.StartTimeSec, Vec3.Lerp(ev.StartPosition, ev.EndPosition, 0.5f));
            }

            // 2b. 床転がり・破片転がり収束合成
            if (timeline.BodyRolls.Count > 0)
            {
                var floorBody = state.CreateSyncedFloorBodyParams();
                bool debrisIsSideA = timeline.FracturedBodyIndex == 0;
                MaterialId debMat = debrisIsSideA ? state.BodyA.Material : state.BodyB.Material;
                float debHard = debrisIsSideA ? state.BodyA.Hardness : state.BodyB.Hardness;
                float debRes = debrisIsSideA ? state.BodyA.Resonance : state.BodyB.Resonance;

                for (int i = 0; i < timeline.BodyRolls.Count; i++)
                {
                    var roll = timeline.BodyRolls[i];
                    if (roll.IsDebris)
                    {
                        if (hasPhysicalFracture)
                            DebrisSynthesizer.SynthesizeDebrisRoll(dryMono, sampleRate, roll, debMat, floorBody.Material, debHard, debRes, timeline.PhysicalFractureSeverity, resSup);
                    }
                    else if (state.Room.EnableFloor)
                    {
                        FrictionSynthesizer.SynthesizeRolling(dryMono, sampleRate, roll, state.BodyA, floorBody, roll.Seed, resSup);
                    }
                    emissionMixer?.MixAndClear(dryMono, roll.StartTimeSec, Vec3.Lerp(roll.StartPosition, roll.EndPosition, 0.5f));
                }
            }

            // 3. 破壊された破片バウンス・水滴の床/水面落下音合成
            bool debrisIsA = timeline.FracturedBodyIndex == 0;
            MaterialId debrisMat = debrisIsA ? state.BodyA.Material : state.BodyB.Material;
            MaterialId floorMat = state.Room.EnableFloor
                ? state.Room.FloorMaterial
                : (debrisIsA ? state.BodyB.Material : state.BodyA.Material);
            float debrisHardness = debrisIsA ? state.BodyA.Hardness : state.BodyB.Hardness;
            float floorHardness = state.Room.EnableFloor
                ? state.Room.FloorHardness
                : (debrisIsA ? state.BodyB.Hardness : state.BodyA.Hardness);
            float debrisRes = debrisIsA ? state.BodyA.Resonance : state.BodyB.Resonance;

            bool landingOnWater = WaterSynthesizer.IsPoolRole(state.BodyA, state.BodyB)
                               || WaterSynthesizer.IsPoolRole(state.BodyB, state.BodyA)
                               || (state.Room.EnableFloor && state.Room.FloorMaterial == MaterialId.Water);

            for (int i = 0; i < timeline.DebrisDrops.Count; i++)
            {
                var drop = timeline.DebrisDrops[i];
                if (drop.IsWaterDrop)
                {
                    WaterSynthesizer.SynthesizeWaterDropHit(dryMono, sampleRate, drop, landingOnWater, resSup, bubbleSup);
                }
                else if (hasPhysicalFracture)
                {
                    DebrisSynthesizer.SynthesizeDebrisBounce(dryMono, sampleRate, drop, debrisMat, floorMat, debrisHardness, floorHardness, debrisRes, timeline.PhysicalFractureSeverity, resSup);
                }
                emissionMixer?.MixAndClear(dryMono, drop.FloorHitTimeSec, drop.HitPos);
            }

            // 3b. 汎用 1D 空洞共鳴（LengthM > 0.002m の場合のみ適用、それ以外は完全バイパス）
            if (emissionMixer == null && state.Cavity != null && state.Cavity.LengthM > CavityResonator.BypassLengthThresholdM)
            {
                CavityResonator.ApplyInPlace(dryMono, sampleRate, state.Cavity, resSup);
            }

            // 4. 部屋反響・マイク定位処理（反響が十分小さくなるまで自動延長）
            int outChannels;
            float[] spatial = emissionMixer != null
                ? emissionMixer.Finish(out outChannels)
                : RoomAcousticsProcessor.ProcessToOutputChannels(
                    dryMono, sampleRate, timeline.PredictedImpactPoint, state.Microphone, state.Room, forceMonoDry, out outChannels);

            // 5. ポストプロセス（リミッタ・ノーマライズ・無音トリム＋余韻フェード）
            float[] finalSamples = AudioPostProcessor.Process(
                spatial,
                outChannels,
                sampleRate,
                state.Export,
                out float peakLinear,
                out float rmsLinear,
                out bool wasLimited,
                out float trimLeadOffsetSec);

            sw.Stop();
            return new RenderResult(finalSamples, outChannels, sampleRate, peakLinear, rmsLinear, wasLimited, timeline, sw.Elapsed.TotalMilliseconds, trimLeadOffsetSec);
        }

        /// <summary>
        /// 汎用燃焼 (FlameCombustion)・破裂 (BalloonBurst)・気流 (AirWind) の専用合成パイプライン。
        /// 合成器 -> CavityResonator -> RoomAcousticsProcessor -> AudioPostProcessor の順に処理する。
        /// </summary>
        private static RenderResult RenderNonContactPhenomenon(PhysSESceneState state, Stopwatch sw, SynthesisMode effectiveMode)
        {
            int sampleRate = MathEx.Clamp(state.Export.SampleRate, 22050, 96000);
            float resSup = MathEx.Clamp01(state.Simulation.ResonanceSuppression);

            bool isSingleShot = effectiveMode == SynthesisMode.Single
                && (state.Phenomenon == PhenomenonId.BalloonBurst
                    || state.Phenomenon == PhenomenonId.SpringRatchet
                    || (state.Phenomenon == PhenomenonId.FlameCombustion
                        && CombustionSynthesizer.IsSingleShot(state.Phenomenon, state.Combustion)));

            float cavityTailSec = (state.Cavity != null && state.Cavity.LengthM > CavityResonator.BypassLengthThresholdM)
                ? CavityResonator.EstimateTailSec(state.Cavity, resSup)
                : 0f;

            float requestedContinuousSec = MathEx.Clamp(MathEx.Sanitize(state.ContinuousDurationSec, 3.0f), 0.05f, 120.0f);
            float durationSec;
            if (isSingleShot)
            {
                float baseEst = state.Phenomenon == PhenomenonId.SpringRatchet
                    ? 1.25f
                    : CombustionSynthesizer.EstimateSingleShotDurationSec(state.Phenomenon, state.Combustion);
                float estimatedSingleSec = baseEst + cavityTailSec + 0.15f;
                durationSec = state.Export.TrimSilence
                    ? MathEx.Clamp(Math.Max(estimatedSingleSec, 0.35f), 0.35f, 20.0f)
                    : MathEx.Clamp(Math.Max(requestedContinuousSec, estimatedSingleSec), 0.05f, 120.0f);
            }
            else
            {
                durationSec = requestedContinuousSec;
            }

            int totalSamples = Math.Max(1, (int)Math.Round(durationSec * sampleRate));
            bool forceMonoDry = state.Export.UsagePreset == ExportUsagePreset.VRChatSpatialMonoDry;
            float[] dryRight = null;
            float[] dryMono = new float[totalSamples];

            // 1. 現象別シンセサイザー
            if (state.Phenomenon == PhenomenonId.AirWind)
            {
                AirWindSynthesizer.Synthesize(dryMono, sampleRate, state.AirWind, state.Simulation.Seed, resSup);
            }
            else if (state.Phenomenon == PhenomenonId.FlowingWater)
            {
                if (forceMonoDry)
                {
                    FlowingWaterSynthesizer.Synthesize(dryMono, sampleRate, state.FlowingWater, state.Simulation.Seed, resSup);
                }
                else
                {
                    dryRight = new float[totalSamples];
                    FlowingWaterSynthesizer.SynthesizeStereo(dryMono, dryRight, sampleRate,
                        state.FlowingWater, state.Simulation.Seed, resSup);
                }
            }
            else if (state.Phenomenon == PhenomenonId.PaperSheet)
            {
                PaperSheetSynthesizer.Synthesize(dryMono, sampleRate, state.PaperSheet, state.Simulation.Seed, resSup);
            }
            else if (state.Phenomenon == PhenomenonId.SpringRatchet)
            {
                SpringRatchetSynthesizer.Synthesize(dryMono, sampleRate, state.SpringRatchet, state.Simulation.Seed, resSup);
            }
            else if (state.Phenomenon == PhenomenonId.SizzleCut)
            {
                SizzleCutSynthesizer.Synthesize(dryMono, sampleRate, state.SizzleCut, state.Simulation.Seed, resSup);
            }
            else if (state.Phenomenon == PhenomenonId.CompoundAction)
            {
                CompoundActionSynthesizer.Synthesize(dryMono, sampleRate, state.CompoundAction, state.Simulation.Seed, resSup);
            }
            else if (state.Phenomenon == PhenomenonId.BalloonBurst || state.Phenomenon == PhenomenonId.FlameCombustion)
            {
                CombustionSynthesizer.Synthesize(dryMono, sampleRate, state.Phenomenon, state.Combustion, state.Simulation.Seed, resSup);
            }
            else
            {
                throw new NotSupportedException($"物理現象 '{GetPhenomenonSnakeCase(state.Phenomenon)}' は未対応です。");
            }

            // 2. 空洞共鳴（LengthM > 0.002m の場合のみ）
            if (state.Cavity != null && state.Cavity.LengthM > CavityResonator.BypassLengthThresholdM)
            {
                CavityResonator.ApplyInPlace(dryMono, sampleRate, state.Cavity, resSup);
                if (dryRight != null)
                    CavityResonator.ApplyInPlace(dryRight, sampleRate, state.Cavity, resSup);
            }

            // 3. 部屋反響・マイク定位処理
            Vec3 sourcePos = state.BodyA != null ? state.BodyA.Position : Vec3.Zero;
            float[] spatial = RoomAcousticsProcessor.ProcessToOutputChannels(
                dryMono,
                sampleRate,
                sourcePos,
                state.Microphone,
                state.Room,
                forceMonoDry,
                out int outChannels);
            if (dryRight != null)
            {
                // Keep each side's direct path and room tail. A zero-width mic folds both down.
                float[] rightSpatial = RoomAcousticsProcessor.ProcessToOutputChannels(
                    dryRight, sampleRate, sourcePos, state.Microphone, state.Room, false, out _);
                int sharedLength = Math.Min(spatial.Length, rightSpatial.Length);
                if (outChannels == 2)
                {
                    for (int i = 1; i < sharedLength; i += 2)
                        spatial[i] = rightSpatial[i];
                }
                else
                {
                    for (int i = 0; i < sharedLength; i++)
                        spatial[i] = 0.5f * (spatial[i] + rightSpatial[i]);
                }
            }

            // 連続音時はリバーブ自動延長分を含めず指定長を維持
            if (!isSingleShot)
            {
                int targetInterleavedLen = totalSamples * outChannels;
                if (spatial.Length > targetInterleavedLen)
                {
                    Array.Resize(ref spatial, targetInterleavedLen);
                }
            }

            // 4. ポストプロセス（連続音時は TrimSilence をバイパスして指定長を維持、単発時は通常処理）
            float[] finalSamples = AudioPostProcessor.Process(
                spatial,
                outChannels,
                sampleRate,
                state.Export,
                out float peakLinear,
                out float rmsLinear,
                out bool wasLimited,
                out float trimLeadOffsetSec,
                bypassTrimSilence: !isSingleShot);

            var timeline = new SimulationTimeline
            {
                PredictedImpactPoint = sourcePos,
                PredictedImpactTimeSec = 0f,
                AudioActivityEndSec = durationSec
            };

            sw.Stop();
            return new RenderResult(finalSamples, outChannels, sampleRate, peakLinear, rmsLinear, wasLimited, timeline, sw.Elapsed.TotalMilliseconds, trimLeadOffsetSec);
        }

        /// <summary>
        /// 現在の物理シーンから 3 種の微小揺らぎ単発粒子波形を生成し、
        /// 汎用連続粒子床 (DenseBed) ＋ 3D 空間ランダム散布 ＋ 距離連動 D/R 拡散リバーブで合成する。
        /// </summary>
        private static RenderResult RenderAmbientScatter(PhysSESceneState state, Stopwatch sw)
        {
            int sampleRate = MathEx.Clamp(state.Export.SampleRate, 22050, 96000);
            float outDurationSec = MathEx.Clamp(state.Simulation.DurationSec, 1.0f, 120.0f);
            bool forceMonoDry = state.Export.UsagePreset == ExportUsagePreset.VRChatSpatialMonoDry;
            int outChannels = forceMonoDry ? 1 : 2;

            var mixSpec = new TimelineMixSpec
            {
                SampleRate = sampleRate,
                Channels = outChannels,
                BitDepth = state.Export.BitDepth,
                DurationSec = outDurationSec,
                Seed = state.Simulation.Seed
            };

            var sourceIds = new System.Collections.Generic.List<string>(3);
            SimulationTimeline refTimeline = null;

            for (int v = 0; v < 3; v++)
            {
                PhysSESceneState particleState = state.Clone();
                particleState.Simulation.EnableAmbientScatter = false;
                particleState.Simulation.Seed = state.Simulation.Seed + v * 97;
                particleState.Simulation.DurationSec = Math.Min(state.Simulation.DurationSec, 1.6f);
                particleState.Room.EnableReverb = false;
                particleState.Export.UsagePreset = ExportUsagePreset.VRChatSpatialMonoDry;
                particleState.Export.AutoNormalize = false;
                particleState.Export.OutputGainDb = 0f;
                particleState.Export.TrimSilence = true;

                RenderResult pRes = Render(particleState);
                if (v == 0) refTimeline = pRes.Timeline;

                string srcId = $"particle_{v}";
                mixSpec.Sources[srcId] = new TimelineSourceData(srcId, $"inline:{srcId}", pRes.Samples, pRes.Channels, pRes.SampleRate);
                sourceIds.Add(srcId);
            }

            float maxDist = MathEx.Clamp(state.Simulation.ScatterDistanceMaxM, 1.5f, 25.0f);
            float effectiveStereoWidth = forceMonoDry
                ? 0f
                : MathEx.Clamp01(MathEx.Sanitize(state.Microphone.StereoWidth, 0.85f));
            float bedMix = MathEx.Clamp01(state.Simulation.DenseBedMix);
            if (bedMix > 0.01f)
            {
                float bedGainDb = MathEx.LinearToDb(bedMix) + 3.0f;
                mixSpec.ScatterTracks.Add(new TimelineScatterTrackSpec
                {
                    Id = "dense_bed",
                    Mode = TimelineScatterMode.DenseBed,
                    Sources = new System.Collections.Generic.List<string>(sourceIds),
                    StartSec = 0f,
                    EndSec = outDurationSec,
                    GainDbRange = new[] { bedGainDb, bedGainDb },
                    PitchRange = new[] { 0.84f, 1.18f },
                    DistanceRangeM = new[] { Math.Max(1.4f, maxDist * 0.20f), maxDist },
                    AzimuthRangeDeg = new[] { -180f, 180f },
                    AreaWeightedDistance = true,
                    StereoWidth = effectiveStereoWidth,
                    ModulationHz = 0.18f,
                    ModulationDepth = 0.26f,
                    FadeInSec = Math.Min(0.25f, outDurationSec * 0.15f),
                    FadeOutSec = Math.Min(0.35f, outDurationSec * 0.18f)
                });
            }

            float scatterRate = MathEx.Clamp(state.Simulation.ScatterRatePerSec, 0f, 160f);
            if (scatterRate >= 0.5f)
            {
                mixSpec.ScatterTracks.Add(new TimelineScatterTrackSpec
                {
                    Id = "near_3d_scatter",
                    Mode = TimelineScatterMode.Poisson,
                    Sources = new System.Collections.Generic.List<string>(sourceIds),
                    StartSec = 0f,
                    EndSec = outDurationSec,
                    RatePerSec = scatterRate,
                    ModulationHz = 0.22f,
                    ModulationDepth = 0.22f,
                    GainDbRange = new[] { -6.0f, 1.5f },
                    PitchRange = new[] { 0.82f, 1.22f },
                    DistanceRangeM = new[] { 0.7f, Math.Max(1.8f, maxDist * 0.65f) },
                    AzimuthRangeDeg = new[] { -180f, 180f },
                    ElevationRangeDeg = new[] { -10f, 45f },
                    AreaWeightedDistance = true,
                    StereoWidth = effectiveStereoWidth,
                    FadeInSec = 0.002f,
                    FadeOutSec = 0.015f,
                    MaxEvents = MathEx.Clamp((int)Math.Ceiling(scatterRate * outDurationSec * 1.5f), 64, 4000)
                });
            }

            float rvMix = MathEx.Clamp01(state.Simulation.SpatialReverbMix);
            if (!forceMonoDry && rvMix > 0.01f)
            {
                mixSpec.SpatialReverb = new TimelineSpatialReverbSpec
                {
                    Enabled = true,
                    Rt60Sec = MathEx.Clamp(state.Simulation.SpatialReverbRt60Sec, 0.2f, 4.0f),
                    PreDelayMs = 14f,
                    Damping = MathEx.Clamp(state.Room.Absorption, 0.12f, 0.88f),
                    Diffusion = 0.82f,
                    StereoWidth = effectiveStereoWidth,
                    WetMix = rvMix,
                    CriticalDistanceM = MathEx.Clamp(maxDist * 0.25f, 1.2f, 5.0f)
                };
            }

            TimelineMixResult mixRes = TimelineMixer.Mix(mixSpec);

            ExportSettings postExport = state.Export.Clone();
            postExport.TrimSilence = false; // 環境音・連続粒子床は設定尺とフェードを保持
            float[] finalSamples = AudioPostProcessor.Process(
                mixRes.Samples,
                mixRes.Channels,
                mixRes.SampleRate,
                postExport,
                out float peakLinear,
                out float rmsLinear,
                out bool wasLimited,
                out float trimLeadOffsetSec);

            sw.Stop();
            return new RenderResult(
                finalSamples,
                mixRes.Channels,
                mixRes.SampleRate,
                peakLinear,
                rmsLinear,
                wasLimited,
                refTimeline ?? PhysicsTrajectoryEvaluator.Evaluate(state),
                sw.Elapsed.TotalMilliseconds,
                trimLeadOffsetSec);
        }

        /// <summary>
        /// 複数プリセット／複数素材のレイヤーを、アプリ内蔵の環境散布バランス（DenseBed＋3D Poisson＋共有 SpatialReverb）で一括合成する。
        /// </summary>
        public static RenderResult RenderAmbientScatterMultiLayer(
            PhysSESceneState masterState,
            System.Collections.Generic.IReadOnlyList<AmbientScatterLayer> layers)
        {
            if (masterState == null) throw new ArgumentNullException(nameof(masterState));
            if (layers == null || layers.Count == 0)
            {
                var single = masterState.Clone();
                single.Simulation.EnableAmbientScatter = true;
                return Render(single);
            }

            var sw = Stopwatch.StartNew();
            int sampleRate = MathEx.Clamp(masterState.Export.SampleRate, 22050, 96000);
            float outDurationSec = MathEx.Clamp(masterState.Simulation.DurationSec, 1.0f, 120.0f);
            bool forceMonoDry = masterState.Export.UsagePreset == ExportUsagePreset.VRChatSpatialMonoDry;
            int outChannels = forceMonoDry ? 1 : 2;

            var mixSpec = new TimelineMixSpec
            {
                SampleRate = sampleRate,
                Channels = outChannels,
                BitDepth = masterState.Export.BitDepth,
                DurationSec = outDurationSec,
                Seed = masterState.Simulation.Seed
            };

            float totalWeight = 0f;
            for (int i = 0; i < layers.Count; i++)
            {
                if (layers[i]?.State != null)
                    totalWeight += Math.Max(0.01f, layers[i].Weight);
            }
            if (totalWeight <= 0f) totalWeight = 1f;

            float maxDist = MathEx.Clamp(masterState.Simulation.ScatterDistanceMaxM, 1.5f, 25.0f);
            float effectiveStereoWidth = forceMonoDry
                ? 0f
                : MathEx.Clamp01(MathEx.Sanitize(masterState.Microphone.StereoWidth, 0.85f));
            float bedMix = MathEx.Clamp01(masterState.Simulation.DenseBedMix);
            float totalScatterRate = MathEx.Clamp(masterState.Simulation.ScatterRatePerSec, 0f, 160f);

            SimulationTimeline refTimeline = null;

            for (int lIdx = 0; lIdx < layers.Count; lIdx++)
            {
                AmbientScatterLayer layer = layers[lIdx];
                if (layer?.State == null) continue;

                float normW = Math.Max(0.01f, layer.Weight) / totalWeight;
                var layerSourceIds = new System.Collections.Generic.List<string>(3);

                for (int v = 0; v < 3; v++)
                {
                    PhysSESceneState particleState = layer.State.Clone();
                    particleState.Simulation.EnableAmbientScatter = false;
                    particleState.Simulation.Seed = masterState.Simulation.Seed + lIdx * 313 + v * 97;
                    particleState.Simulation.DurationSec = Math.Min(Math.Max(particleState.Simulation.DurationSec, 0.3f), 1.6f);
                    particleState.Room.EnableReverb = false;
                    particleState.Export.SampleRate = sampleRate;
                    particleState.Export.UsagePreset = ExportUsagePreset.VRChatSpatialMonoDry;
                    particleState.Export.AutoNormalize = false;
                    particleState.Export.OutputGainDb = 0f;
                    particleState.Export.TrimSilence = true;

                    RenderResult pRes = Render(particleState);
                    if (refTimeline == null) refTimeline = pRes.Timeline;

                    string srcId = $"layer{lIdx}_p{v}";
                    mixSpec.Sources[srcId] = new TimelineSourceData(srcId, $"inline:{srcId}", pRes.Samples, pRes.Channels, pRes.SampleRate);
                    layerSourceIds.Add(srcId);
                }

                float layerMinDist = layer.MinDistanceM.HasValue ? MathEx.Clamp(layer.MinDistanceM.Value, 0.3f, 25.0f) : 0.7f;
                float layerMaxDist = layer.MaxDistanceM.HasValue ? MathEx.Clamp(layer.MaxDistanceM.Value, layerMinDist + 0.2f, 25.0f) : Math.Max(1.8f, maxDist * 0.65f);
                float layerMinEl = layer.MinElevationDeg.HasValue ? MathEx.Clamp(layer.MinElevationDeg.Value, -90f, 90f) : -10f;
                float layerMaxEl = layer.MaxElevationDeg.HasValue ? MathEx.Clamp(layer.MaxElevationDeg.Value, layerMinEl, 90f) : 45f;

                if (bedMix > 0.01f)
                {
                    // 全レイヤー合成時の総エネルギーが単一レイヤー時の bedMix と等価になるよう sqrt(normW) で按分
                    float layerBedGainDb = MathEx.LinearToDb(bedMix * (float)Math.Sqrt(normW)) + 3.0f;
                    mixSpec.ScatterTracks.Add(new TimelineScatterTrackSpec
                    {
                        Id = $"dense_bed_{lIdx}",
                        Mode = TimelineScatterMode.DenseBed,
                        Sources = new System.Collections.Generic.List<string>(layerSourceIds),
                        StartSec = 0f,
                        EndSec = outDurationSec,
                        GainDbRange = new[] { layerBedGainDb, layerBedGainDb },
                        PitchRange = new[] { 0.84f, 1.18f },
                        DistanceRangeM = new[] { Math.Max(1.4f, maxDist * 0.20f), maxDist },
                        AzimuthRangeDeg = new[] { -180f, 180f },
                        AreaWeightedDistance = true,
                        StereoWidth = effectiveStereoWidth,
                        ModulationHz = 0.16f + (lIdx % 3) * 0.03f,
                        ModulationDepth = 0.24f,
                        FadeInSec = Math.Min(0.25f, outDurationSec * 0.15f),
                        FadeOutSec = Math.Min(0.35f, outDurationSec * 0.18f)
                    });
                }

                float layerRate = totalScatterRate * normW;
                if (layerRate >= 0.2f)
                {
                    mixSpec.ScatterTracks.Add(new TimelineScatterTrackSpec
                    {
                        Id = $"near_3d_scatter_{lIdx}",
                        Mode = TimelineScatterMode.Poisson,
                        Sources = new System.Collections.Generic.List<string>(layerSourceIds),
                        StartSec = 0f,
                        EndSec = outDurationSec,
                        RatePerSec = layerRate,
                        ModulationHz = 0.19f + (lIdx % 3) * 0.04f,
                        ModulationDepth = 0.22f,
                        GainDbRange = new[] { -6.0f, 1.5f },
                        PitchRange = new[] { 0.82f, 1.22f },
                        DistanceRangeM = new[] { layerMinDist, layerMaxDist },
                        AzimuthRangeDeg = new[] { -180f, 180f },
                        ElevationRangeDeg = new[] { layerMinEl, layerMaxEl },
                        AreaWeightedDistance = true,
                        StereoWidth = effectiveStereoWidth,
                        FadeInSec = 0.002f,
                        FadeOutSec = 0.015f,
                        MaxEvents = MathEx.Clamp((int)Math.Ceiling(layerRate * outDurationSec * 1.5f), 64, 6000)
                    });
                }
            }

            float rvMix = MathEx.Clamp01(masterState.Simulation.SpatialReverbMix);
            if (!forceMonoDry && rvMix > 0.01f)
            {
                mixSpec.SpatialReverb = new TimelineSpatialReverbSpec
                {
                    Enabled = true,
                    Rt60Sec = MathEx.Clamp(masterState.Simulation.SpatialReverbRt60Sec, 0.2f, 4.0f),
                    PreDelayMs = 14f,
                    Damping = MathEx.Clamp(masterState.Room.Absorption, 0.12f, 0.88f),
                    Diffusion = 0.82f,
                    StereoWidth = effectiveStereoWidth,
                    WetMix = rvMix,
                    CriticalDistanceM = MathEx.Clamp(maxDist * 0.25f, 1.2f, 5.0f)
                };
            }

            TimelineMixResult mixRes = TimelineMixer.Mix(mixSpec);

            ExportSettings postExport = masterState.Export.Clone();
            postExport.TrimSilence = false;
            float[] finalSamples = AudioPostProcessor.Process(
                mixRes.Samples,
                mixRes.Channels,
                mixRes.SampleRate,
                postExport,
                out float peakLinear,
                out float rmsLinear,
                out bool wasLimited,
                out float trimLeadOffsetSec);

            sw.Stop();
            return new RenderResult(
                finalSamples,
                mixRes.Channels,
                mixRes.SampleRate,
                peakLinear,
                rmsLinear,
                wasLimited,
                refTimeline ?? PhysicsTrajectoryEvaluator.Evaluate(masterState),
                sw.Elapsed.TotalMilliseconds,
                trimLeadOffsetSec);
        }

        private static float ComputeRequiredDryTailSec(
            PhysSESceneState state,
            SimulationTimeline timeline,
            MaterialDefinition defA,
            MaterialDefinition defB,
            bool hasWater,
            int sampleRate)
        {
            float lastEnd = Math.Max(timeline.AudioActivityEndSec, timeline.PredictedImpactTimeSec + 0.15f);

            // モーダル共振の減衰余韻を見積もる（真鍮やガラスなど長余韻素材も途中で切らない）
            float modalRingTail = 0.18f;
            if (!defA.IsLiquid || !defB.IsLiquid)
            {
                float supMult = MathEx.Lerp(1.0f, 2.8f, MathEx.Clamp01(state.Simulation.ResonanceSuppression));
                float minDamp = float.MaxValue;
                if (!defA.IsLiquid) minDamp = Math.Min(minDamp, defA.BaseDamping * MathEx.Lerp(2.2f, 0.35f, state.BodyA.Resonance) * supMult);
                if (!defB.IsLiquid) minDamp = Math.Min(minDamp, defB.BaseDamping * MathEx.Lerp(2.2f, 0.35f, state.BodyB.Resonance) * supMult);
                if (minDamp < float.MaxValue)
                    modalRingTail = MathEx.Clamp(8.2f / Math.Max(1.6f, minDamp), 0.18f, 3.2f);
            }

            float maxImpactTime = timeline.PredictedImpactTimeSec;
            for (int i = 0; i < timeline.Impacts.Count; i++)
                maxImpactTime = Math.Max(maxImpactTime, timeline.Impacts[i].TimeSec);
            if (timeline.Impacts.Count > 0)
            {
                float plateTail = Math.Max(RectangularPlateResonator.EstimateTailSec(state.BodyA, sampleRate),
                    RectangularPlateResonator.EstimateTailSec(state.BodyB, sampleRate));
                lastEnd = Math.Max(lastEnd, maxImpactTime + plateTail);
            }

            if (timeline.FloorImpacts.Count > 0)
            {
                float lastFloorTime = timeline.FloorImpacts[0].TimeSec;
                for (int i = 1; i < timeline.FloorImpacts.Count; i++)
                    lastFloorTime = Math.Max(lastFloorTime, timeline.FloorImpacts[i].TimeSec);
                maxImpactTime = Math.Max(maxImpactTime, lastFloorTime);
                float floorPlateTail = RectangularPlateResonator.EstimateTailSec(state.BodyA, sampleRate);
                lastEnd = Math.Max(lastEnd, lastFloorTime + floorPlateTail);
            }

            lastEnd = Math.Max(lastEnd, maxImpactTime + modalRingTail);

            if (hasWater && timeline.Impacts.Count > 0)
            {
                float waterDepth = WaterSynthesizer.IsPoolRole(state.BodyB, state.BodyA)
                    ? WaterSynthesizer.ComputeEffectiveWaterDepthM(state.BodyB)
                    : WaterSynthesizer.ComputeEffectiveWaterDepthM(state.BodyA);
                float sloshSec = FluidAcousticsSimulator.EstimateUnifiedSloshTailSec(
                    state.BodyA, state.BodyB, timeline.Impacts[0].NormalSpeed, state.Simulation.DebrisAmount, waterDepth);
                lastEnd = Math.Max(lastEnd, timeline.Impacts[0].TimeSec + sloshSec + 0.18f);
            }

            if (state.Cavity != null && state.Cavity.LengthM > CavityResonator.BypassLengthThresholdM)
            {
                lastEnd += CavityResonator.EstimateTailSec(state.Cavity, state.Simulation.ResonanceSuppression);
            }

            return lastEnd + 0.10f;
        }

        /// <summary>
        /// 原子レシピ（<see cref="AtomicRecipe"/>）を各レイヤーおよび <see cref="MechanismMotionRecipe"/> 要素ごとの
        /// 独立ステム（タイムライン開始時刻・定位付き）に分解して合成する。
        /// 全ステムに共通の基準ゲインを適用するため、タイムライン上で加算合成すると元の相対バランスを維持する。
        /// </summary>
        public static IReadOnlyList<RenderedStem> RenderRecipeStems(AtomicRecipe recipe, float outputGainDb = 0f)
        {
            if (recipe == null) throw new ArgumentNullException(nameof(recipe));

            int sampleRate = MathEx.Clamp(recipe.SampleRate, 22050, 96000);
            bool forceMono = recipe.Channels <= 1;
            List<RawStemBuffer> raw = AtomicRecipeSynthesizer.SynthesizeRawStems(recipe, sampleRate, forceMono);
            return StemPackaging.PackageWithSharedGain(
                raw,
                recipe.AutoNormalize,
                recipe.TargetPeakDb,
                outputGainDb);
        }

        /// <summary>
        /// 現在の物理シーン（原子レシピ・複合アクション・物理現象・衝突/摩擦/破片）を構成パーツごとの
        /// 独立ステム（タイムライン開始時刻・定位付き）に分解して合成する。
        /// </summary>
        public static IReadOnlyList<RenderedStem> RenderStems(PhysSESceneState state)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            ValidateRenderablePhenomenon(state.Phenomenon);

            // 1. AtomicRecipe: 全レイヤー＋SliderMotion をパーツ展開
            if (state.Phenomenon == PhenomenonId.AtomicRecipe)
            {
                var recipe = (state.AtomicRecipe ?? new AtomicRecipe()).Clone();
                ApplyCompoundActionModulationToRecipe(recipe, state.CompoundAction);
                bool forceMonoDry = state.Export.UsagePreset == ExportUsagePreset.VRChatSpatialMonoDry;
                recipe.SampleRate = MathEx.Clamp(state.Export.SampleRate, 22050, 96000);
                recipe.Channels = forceMonoDry ? 1 : 2;
                if (forceMonoDry) recipe.ReverbMix = 0f;
                recipe.Seed = state.Simulation.Seed;
                recipe.AutoNormalize = state.Export.AutoNormalize;
                recipe.TargetPeakDb = state.Export.TargetPeakDb;
                recipe.TrimSilence = state.Export.TrimSilence;
                if (state.Cavity != null && state.Cavity.LengthM > CavityResonator.BypassLengthThresholdM
                    && (recipe.Cavity == null || recipe.Cavity.LengthM <= CavityResonator.BypassLengthThresholdM))
                {
                    recipe.Cavity = state.Cavity.Clone();
                }
                return RenderRecipeStems(recipe, state.Export.OutputGainDb);
            }

            // 2. CompoundAction: 機構フェーズ／物理成分／カスタムステップごとに展開
            if (state.Phenomenon == PhenomenonId.CompoundAction)
            {
                return RenderCompoundActionStems(state);
            }

            // 3. PaperSheet / SizzleCut / SpringRatchet: 物理成分ミキサー係数ごとに展開
            if (state.Phenomenon == PhenomenonId.PaperSheet
                || state.Phenomenon == PhenomenonId.SizzleCut
                || state.Phenomenon == PhenomenonId.SpringRatchet)
            {
                return RenderComponentPhenomenonStems(state);
            }

            // 4. ContactFluid: 衝突・床バウンド・摩擦・転がり・破片/水しぶきの物理現象ごとに展開
            if (state.Phenomenon == PhenomenonId.ContactFluid && !state.Simulation.EnableAmbientScatter)
            {
                return RenderContactFluidStems(state);
            }

            // 5. その他（単一連続現象・散乱など）はそのまま 1 ステムとして返す
            RenderResult single = Render(state);
            string fallbackName = !string.IsNullOrWhiteSpace(state.PresetName)
                ? state.PresetName
                : GetPhenomenonSnakeCase(state.Phenomenon);
            return new List<RenderedStem>
            {
                new RenderedStem(fallbackName, 0f, 0f, single, 0)
            };
        }

        private static IReadOnlyList<RenderedStem> RenderCompoundActionStems(PhysSESceneState state)
        {
            int sr = MathEx.Clamp(state.Export.SampleRate, 22050, 96000);
            float resSup = MathEx.Clamp01(state.Simulation.ResonanceSuppression);
            float estSec = CompoundActionSynthesizer.EstimateDurationSec(state.CompoundAction);
            float reqSec = MathEx.Clamp(MathEx.Sanitize(state.ContinuousDurationSec, 3.0f), 0.35f, 30.0f);
            float durSec = MathEx.Clamp(Math.Max(estSec, reqSec), 0.35f, 30.0f);
            int totalSamples = Math.Max(64, (int)Math.Ceiling(durSec * sr));

            List<RawStemBuffer> raw = CompoundActionSynthesizer.SynthesizeRawStems(
                sr, totalSamples, state.CompoundAction, state.Simulation.Seed, resSup,
                trimTrailingSilence: false);

            return SpatializeAndPackageMonoStems(state, raw, sr, resSup,
                trimTrailingSilenceOverride: false, maxTotalFrames: totalSamples);
        }

        private static IReadOnlyList<RenderedStem> RenderComponentPhenomenonStems(PhysSESceneState state)
        {
            int sr = MathEx.Clamp(state.Export.SampleRate, 22050, 96000);
            float resSup = MathEx.Clamp01(state.Simulation.ResonanceSuppression);
            float durSec = MathEx.Clamp(MathEx.Sanitize(state.ContinuousDurationSec, 2.0f), 0.35f, 30.0f);
            int n = Math.Max(64, (int)Math.Ceiling(durSec * sr));
            int seed = state.Simulation.Seed;
            var raw = new List<RawStemBuffer>();

            bool isSingleShot = state.Phenomenon == PhenomenonId.SpringRatchet
                && ResolveEffectiveMode(state) == SynthesisMode.Single;
            bool shouldTrim = isSingleShot && state.Export.TrimSilence;

            void AddMono(string name, float[] buf)
            {
                var st = StemPackaging.ExtractTrimmedMonoStem(name, buf, sr, trimTrailingSilence: shouldTrim);
                if (st != null) raw.Add(st);
            }

            if (state.Phenomenon == PhenomenonId.PaperSheet && state.PaperSheet != null)
            {
                var p = state.PaperSheet;
                if (p.FrictionMix > 1e-3f)
                {
                    var b = new float[n];
                    var sub = p.Clone(); sub.SnapMix = 0f; sub.FlutterMix = 0f;
                    PaperSheetSynthesizer.Synthesize(b, sr, sub, seed, resSup);
                    AddMono("1. Sheet Friction", b);
                }
                if (p.SnapMix > 1e-3f)
                {
                    var b = new float[n];
                    var sub = p.Clone(); sub.FrictionMix = 0f; sub.FlutterMix = 0f;
                    PaperSheetSynthesizer.Synthesize(b, sr, sub, seed, resSup);
                    AddMono("2. Sheet Snap", b);
                }
                if (p.FlutterMix > 1e-3f)
                {
                    var b = new float[n];
                    var sub = p.Clone(); sub.FrictionMix = 0f; sub.SnapMix = 0f;
                    PaperSheetSynthesizer.Synthesize(b, sr, sub, seed, resSup);
                    AddMono("3. Sheet Flutter", b);
                }
            }
            else if (state.Phenomenon == PhenomenonId.SizzleCut && state.SizzleCut != null)
            {
                var p = state.SizzleCut;
                if (p.CutMix > 1e-3f)
                {
                    var b = new float[n];
                    var sub = p.Clone(); sub.BoardImpactMix = 0f; sub.SizzleMix = 0f; sub.SteamMix = 0f;
                    SizzleCutSynthesizer.Synthesize(b, sr, sub, seed, resSup);
                    AddMono("1. Fiber Cut", b);
                }
                if (p.BoardImpactMix > 1e-3f)
                {
                    var b = new float[n];
                    var sub = p.Clone(); sub.CutMix = 0f; sub.SizzleMix = 0f; sub.SteamMix = 0f;
                    SizzleCutSynthesizer.Synthesize(b, sr, sub, seed, resSup);
                    AddMono("2. Board Impact", b);
                }
                if (p.SizzleMix > 1e-3f)
                {
                    var b = new float[n];
                    var sub = p.Clone(); sub.CutMix = 0f; sub.BoardImpactMix = 0f; sub.SteamMix = 0f;
                    SizzleCutSynthesizer.Synthesize(b, sr, sub, seed, resSup);
                    AddMono("3. Surface Sizzle", b);
                }
                if (p.SteamMix > 1e-3f)
                {
                    var b = new float[n];
                    var sub = p.Clone(); sub.CutMix = 0f; sub.BoardImpactMix = 0f; sub.SizzleMix = 0f;
                    SizzleCutSynthesizer.Synthesize(b, sr, sub, seed, resSup);
                    AddMono("4. Steam Vapor", b);
                }
            }
            else if (state.Phenomenon == PhenomenonId.SpringRatchet && state.SpringRatchet != null)
            {
                var p = state.SpringRatchet;
                if (p.RatchetMix > 1e-3f)
                {
                    var b = new float[n];
                    var sub = p.Clone(); sub.SpringMix = 0f; sub.FrictionMix = 0f;
                    SpringRatchetSynthesizer.Synthesize(b, sr, sub, seed, resSup);
                    AddMono("1. Ratchet Teeth", b);
                }
                if (p.SpringMix > 1e-3f)
                {
                    var b = new float[n];
                    var sub = p.Clone(); sub.RatchetMix = 0f; sub.FrictionMix = 0f;
                    SpringRatchetSynthesizer.Synthesize(b, sr, sub, seed, resSup);
                    AddMono("2. Coil Spring", b);
                }
                if (p.FrictionMix > 1e-3f)
                {
                    var b = new float[n];
                    var sub = p.Clone(); sub.RatchetMix = 0f; sub.SpringMix = 0f;
                    SpringRatchetSynthesizer.Synthesize(b, sr, sub, seed, resSup);
                    AddMono("3. Mech Friction", b);
                }
            }

            if (raw.Count == 0)
            {
                RenderResult single = Render(state);
                return new List<RenderedStem> { new RenderedStem(GetPhenomenonSnakeCase(state.Phenomenon), 0f, 0f, single, 0) };
            }

            return SpatializeAndPackageMonoStems(state, raw, sr, resSup,
                trimTrailingSilenceOverride: shouldTrim, maxTotalFrames: isSingleShot ? 0 : n);
        }

        private static IReadOnlyList<RenderedStem> RenderContactFluidStems(PhysSESceneState state)
        {
            int sr = MathEx.Clamp(state.Export.SampleRate, 22050, 96000);
            float baseDurationSec = MathEx.Clamp(state.Simulation.DurationSec, 0.3f, 20.0f);
            var timeline = PhysicsTrajectoryEvaluator.Evaluate(state, state.Simulation.StrictContacts);
            var defA = MaterialLibrary.Get(state.BodyA.Material);
            var defB = MaterialLibrary.Get(state.BodyB.Material);
            bool hasWater = defA.IsLiquid || defB.IsLiquid;

            float requiredTailSec = ComputeRequiredDryTailSec(state, timeline, defA, defB, hasWater, sr);
            float durationSec = state.Export.TrimSilence
                ? MathEx.Clamp(Math.Max(baseDurationSec, requiredTailSec), 0.3f, 20.0f)
                : baseDurationSec;
            int totalSamples = Math.Max(64, (int)(durationSec * sr));

            bool hasPhysicalFracture = state.Simulation.EnableDebrisOrSplash
                                       && timeline.PhysicalFractureSeverity > 0.001f
                                       && timeline.FracturedBodyIndex >= 0;
            float resSup = MathEx.Clamp01(state.Simulation.ResonanceSuppression);
            float bubbleSup = MathEx.Clamp01(state.Simulation.BubbleToneSuppression);
            bool brittleFracture = hasPhysicalFracture &&
                (timeline.FracturedBodyIndex == 0 ? defA.CanBrittleFracture : defB.CanBrittleFracture);
            float fractureDamping = 0f;
            float fracturedIntactScale = 1f;
            if (brittleFracture)
            {
                MaterialId fracturedMaterial = timeline.FracturedBodyIndex == 0 ? defA.Id : defB.Id;
                fractureDamping = 4.60517f * timeline.PhysicalFractureSeverity /
                    DebrisSynthesizer.FractureWindowSec(fracturedMaterial);
                fracturedIntactScale = MathEx.Clamp01(1f - 2.8f * timeline.PhysicalFractureSeverity);
            }

            var raw = new List<RawStemBuffer>();

            void TryAddMonoGroup(string name, float[] buf)
            {
                var st = StemPackaging.ExtractTrimmedMonoStem(name, buf, sr, trimTrailingSilence: state.Export.TrimSilence);
                if (st != null) raw.Add(st);
            }

            // 1. 主衝突
            if (timeline.Impacts.Count > 0)
            {
                float[] impactBuf = new float[totalSamples];
                for (int i = 0; i < timeline.Impacts.Count; i++)
                {
                    var ev = timeline.Impacts[i];
                    if (brittleFracture && i > 0)
                    {
                        if (fracturedIntactScale <= 0.08f) continue;
                        ev = new ImpactEvent(ev.TimeSec, ev.Position, ev.Normal, ev.NormalSpeed,
                            ev.TangentialSpeed, ev.ImpulseScale * fracturedIntactScale);
                    }
                    int evSeed = state.Simulation.Seed + i * 131;
                    ModalSynthesizer.SynthesizeImpactPair(impactBuf, sr, ev, state.BodyA, state.BodyB,
                        evSeed, resSup, 0f, timeline.FracturedBodyIndex == 0 ? fractureDamping : 0f,
                        timeline.FracturedBodyIndex == 1 ? fractureDamping : 0f);
                }
                TryAddMonoGroup($"Impact ({state.BodyA.Material}/{state.BodyB.Material})", impactBuf);

                if (hasWater)
                {
                    float[] waterBuf = new float[totalSamples];
                    WaterSynthesizer.SynthesizeWaterImpact(waterBuf, sr, timeline.Impacts[0], state.BodyA, state.BodyB, state.Simulation.DebrisAmount, state.Simulation.Seed + 503, resSup, bubbleSup);
                    TryAddMonoGroup("Water Splash", waterBuf);
                }
                else if (hasPhysicalFracture)
                {
                    float[] crackBuf = new float[totalSamples];
                    DebrisSynthesizer.SynthesizeFractureCrack(crackBuf, sr, timeline.Impacts[0], state.BodyA, state.BodyB, state.Simulation.DebrisAmount, timeline.PhysicalFractureSeverity, timeline.FracturedBodyIndex, state.Simulation.Seed + 701);
                    DebrisSynthesizer.SynthesizeMicroDebrisCloud(crackBuf, sr, timeline.Impacts[0], state.BodyA, state.BodyB, state.Simulation.DebrisAmount, timeline.PhysicalFractureSeverity, timeline.FracturedBodyIndex, state.Simulation.Seed + 907);
                    TryAddMonoGroup("Fracture Crack", crackBuf);
                }
            }
            else if (!hasWater && hasPhysicalFracture)
            {
                float[] crackBuf = new float[totalSamples];
                float fracSpeed = Math.Max(0.5f, (timeline.EffectiveVelocityA - timeline.EffectiveVelocityB).Length);
                var fracEv = new ImpactEvent(timeline.PredictedImpactTimeSec, timeline.PredictedImpactPoint, Vec3.UnitY, fracSpeed, 0f, 1.0f);
                DebrisSynthesizer.SynthesizeFractureCrack(crackBuf, sr, fracEv, state.BodyA, state.BodyB, state.Simulation.DebrisAmount, timeline.PhysicalFractureSeverity, timeline.FracturedBodyIndex, state.Simulation.Seed + 701);
                DebrisSynthesizer.SynthesizeMicroDebrisCloud(crackBuf, sr, fracEv, state.BodyA, state.BodyB, state.Simulation.DebrisAmount, timeline.PhysicalFractureSeverity, timeline.FracturedBodyIndex, state.Simulation.Seed + 907);
                TryAddMonoGroup("Fracture Crack", crackBuf);
            }

            // 2. 床バウンド
            if (state.Room.EnableFloor && timeline.FloorImpacts.Count > 0)
            {
                float intactScale = (hasPhysicalFracture && timeline.FracturedBodyIndex == 0)
                    ? MathEx.Clamp01(1.0f - timeline.PhysicalFractureSeverity * 2.8f)
                    : 1.0f;
                if (intactScale > 0.08f)
                {
                    float[] floorBuf = new float[totalSamples];
                    var floorBody = state.CreateSyncedFloorBodyParams();
                    for (int i = 0; i < timeline.FloorImpacts.Count; i++)
                    {
                        var fev = timeline.FloorImpacts[i];
                        var scaledFev = intactScale < 0.999f
                            ? new ImpactEvent(fev.TimeSec, fev.Position, fev.Normal, fev.NormalSpeed, fev.TangentialSpeed, fev.ImpulseScale * intactScale)
                            : fev;
                        ModalSynthesizer.SynthesizeImpactPair(floorBuf, sr, scaledFev, state.BodyA, floorBody, state.Simulation.Seed + 4100 + i * 173, resSup);
                    }
                    TryAddMonoGroup($"Floor Bounce ({floorBody.Material})", floorBuf);
                }
            }

            // 3. 摩擦
            if (timeline.Frictions.Count > 0)
            {
                float[] fricBuf = new float[totalSamples];
                for (int i = 0; i < timeline.Frictions.Count; i++)
                {
                    FrictionSynthesizer.SynthesizeFriction(fricBuf, sr, timeline.Frictions[i], state.BodyA, state.BodyB, state.Simulation.Seed + i * 257 + 19, resSup);
                }
                TryAddMonoGroup("Friction Slide", fricBuf);
            }

            // 4. 転がり
            if (timeline.BodyRolls.Count > 0)
            {
                float[] rollBuf = new float[totalSamples];
                var floorBody = state.CreateSyncedFloorBodyParams();
                bool debrisIsSideA = timeline.FracturedBodyIndex == 0;
                MaterialId debMat = debrisIsSideA ? state.BodyA.Material : state.BodyB.Material;
                float debHard = debrisIsSideA ? state.BodyA.Hardness : state.BodyB.Hardness;
                float debRes = debrisIsSideA ? state.BodyA.Resonance : state.BodyB.Resonance;
                for (int i = 0; i < timeline.BodyRolls.Count; i++)
                {
                    var roll = timeline.BodyRolls[i];
                    if (roll.IsDebris)
                    {
                        if (hasPhysicalFracture)
                            DebrisSynthesizer.SynthesizeDebrisRoll(rollBuf, sr, roll, debMat, floorBody.Material, debHard, debRes, timeline.PhysicalFractureSeverity, resSup);
                    }
                    else if (state.Room.EnableFloor)
                    {
                        FrictionSynthesizer.SynthesizeRolling(rollBuf, sr, roll, state.BodyA, floorBody, roll.Seed, resSup);
                    }
                }
                TryAddMonoGroup("Rolling", rollBuf);
            }

            // 5. 破片落下・水滴
            if (timeline.DebrisDrops.Count > 0)
            {
                float[] debrisBuf = new float[totalSamples];
                bool debrisIsA = timeline.FracturedBodyIndex == 0;
                MaterialId debrisMat = debrisIsA ? state.BodyA.Material : state.BodyB.Material;
                MaterialId floorMat = state.Room.EnableFloor
                    ? state.Room.FloorMaterial
                    : (debrisIsA ? state.BodyB.Material : state.BodyA.Material);
                float debrisHardness = debrisIsA ? state.BodyA.Hardness : state.BodyB.Hardness;
                float floorHardness = state.Room.EnableFloor
                    ? state.Room.FloorHardness
                    : (debrisIsA ? state.BodyB.Hardness : state.BodyA.Hardness);
                float debrisRes = debrisIsA ? state.BodyA.Resonance : state.BodyB.Resonance;
                bool landingOnWater = WaterSynthesizer.IsPoolRole(state.BodyA, state.BodyB)
                                   || WaterSynthesizer.IsPoolRole(state.BodyB, state.BodyA)
                                   || (state.Room.EnableFloor && state.Room.FloorMaterial == MaterialId.Water);

                for (int i = 0; i < timeline.DebrisDrops.Count; i++)
                {
                    var drop = timeline.DebrisDrops[i];
                    if (drop.IsWaterDrop)
                        WaterSynthesizer.SynthesizeWaterDropHit(debrisBuf, sr, drop, landingOnWater, resSup, bubbleSup);
                    else if (hasPhysicalFracture)
                        DebrisSynthesizer.SynthesizeDebrisBounce(debrisBuf, sr, drop, debrisMat, floorMat, debrisHardness, floorHardness, debrisRes, timeline.PhysicalFractureSeverity, resSup);
                }
                TryAddMonoGroup(hasWater ? "Water Drops" : "Debris Drops", debrisBuf);
            }

            if (raw.Count == 0)
            {
                RenderResult single = Render(state);
                return new List<RenderedStem> { new RenderedStem("Contact", 0f, 0f, single, 0) };
            }

            return SpatializeAndPackageMonoStems(state, raw, sr, resSup, timeline);
        }

        private static IReadOnlyList<RenderedStem> SpatializeAndPackageMonoStems(
            PhysSESceneState state,
            List<RawStemBuffer> monoStems,
            int sr,
            float resSup,
            SimulationTimeline timeline = null,
            bool? trimTrailingSilenceOverride = null,
            int maxTotalFrames = 0)
        {
            if (monoStems == null || monoStems.Count == 0)
                return new List<RenderedStem>();

            Vec3 sourcePos = timeline != null ? timeline.PredictedImpactPoint : (state.BodyA != null ? state.BodyA.Position : Vec3.Zero);
            bool forceMonoDry = state.Export.UsagePreset == ExportUsagePreset.VRChatSpatialMonoDry;
            bool hasCavity = state.Cavity != null && state.Cavity.LengthM > CavityResonator.BypassLengthThresholdM;
            int cavityPad = hasCavity ? (int)Math.Ceiling(CavityResonator.EstimateTailSec(state.Cavity, resSup) * sr) : 0;

            bool shouldTrim = trimTrailingSilenceOverride ?? state.Export.TrimSilence;
            var processed = new List<RawStemBuffer>(monoStems.Count);
            for (int i = 0; i < monoStems.Count; i++)
            {
                var st = monoStems[i];
                if (st?.Samples == null || st.Samples.Length == 0) continue;

                float[] dry = st.Samples;
                if (hasCavity)
                {
                    if (cavityPad > 0)
                    {
                        float[] padded = new float[dry.Length + cavityPad];
                        Array.Copy(dry, padded, dry.Length);
                        dry = padded;
                    }
                    CavityResonator.ApplyInPlace(dry, sr, state.Cavity, resSup);
                }

                float[] spatial = RoomAcousticsProcessor.ProcessToOutputChannels(
                    dry, sr, sourcePos, state.Microphone, state.Room, forceMonoDry, out int outChannels);
                float[] trimmed = shouldTrim
                    ? StemPackaging.TrimTrailingSilence(spatial, outChannels, sr)
                    : spatial;
                if (trimmed.Length == 0) continue;

                if (maxTotalFrames > 0)
                {
                    int startFrame = Math.Max(0, (int)Math.Round(st.StartOffsetSec * sr));
                    int allowedFrames = Math.Max(1, maxTotalFrames - startFrame);
                    if (trimmed.Length > allowedFrames * outChannels)
                        Array.Resize(ref trimmed, allowedFrames * outChannels);
                }

                processed.Add(new RawStemBuffer
                {
                    Name = st.Name,
                    StartOffsetSec = st.StartOffsetSec,
                    Pan = st.Pan,
                    Samples = trimmed,
                    Channels = outChannels,
                    SampleRate = sr,
                    SourceIndex = st.SourceIndex
                });
            }

            return StemPackaging.PackageWithSharedGain(
                processed,
                state.Export.AutoNormalize,
                state.Export.TargetPeakDb,
                state.Export.OutputGainDb,
                timeline);
        }
    }
}
