using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using PhysSE.Core;

namespace PhysSE.McpServer
{
    public static class McpToolDefinitions
    {
        private static string BuildGenerateMaterialPhenomenaEnumJson()
        {
            var names = new List<string>();
            for (int i = 0; i < PhysSEEngine.PhenomenaCatalog.Count; i++)
            {
                var d = PhysSEEngine.PhenomenaCatalog[i];
                if (d.SupportsGenerateMaterial)
                    names.Add($"\"{d.SnakeCaseId}\"");
            }
            return "[" + string.Join(", ", names) + "]";
        }
        private const string Vec3SchemaJson = @"
        {
          ""type"": [""array"", ""object""],
          ""description"": ""3D vector as [x, y, z] array or {x, y, z} object""
        }";

        private const string BodySceneSchemaJson = @"
        {
          ""type"": ""object"",
          ""additionalProperties"": false,
          ""description"": ""Physical body configuration."",
          ""properties"": {
            ""label"": { ""type"": ""string"" },
            ""material"": {
              ""type"": ""string"",
              ""enum"": [
                ""Concrete"", ""Granite"", ""Sandstone"", ""Pebble"",
                ""Steel"", ""Aluminum"", ""BrassBell"", ""Gold"", ""Silver"", ""Copper"",
                ""HardwoodOak"", ""SoftwoodCedar"", ""HollowWoodBox"",
                ""Water"", ""Glass"", ""TemperedGlass"", ""HardPlastic"",
                ""Rubber"", ""SoilSand"", ""FoliageLeaf"", ""ClothFabric""
              ]
            },
            ""shape"": { ""type"": ""string"", ""enum"": [""Sphere"", ""Box"", ""Cylinder"", ""Plate"", ""WaterPool""] },
            ""position"": " + Vec3SchemaJson + @",
            ""velocity"": " + Vec3SchemaJson + @",
            ""speedMs"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 450.0, ""description"": ""Override scalar speed [m/s] along current velocity direction (ignored if velocity is also set)"" },
            ""sizeMm"": { ""type"": ""number"", ""minimum"": 1.0, ""maximum"": 3000.0, ""description"": ""Uniform characteristic size [mm] (resets custom axis sizes)"" },
            ""sizeM"": { ""type"": ""number"", ""minimum"": 0.001, ""maximum"": 3.0, ""description"": ""Uniform characteristic size [m]"" },
            ""size"": { ""type"": ""number"", ""minimum"": 0.001, ""maximum"": 3.0 },
            ""sizeMm3"": " + Vec3SchemaJson + @",
            ""sizeM3"": " + Vec3SchemaJson + @",
            ""sizeXMm"": { ""type"": ""number"", ""minimum"": 1.0, ""maximum"": 3000.0 },
            ""sizeYMm"": { ""type"": ""number"", ""minimum"": 1.0, ""maximum"": 3000.0 },
            ""sizeZMm"": { ""type"": ""number"", ""minimum"": 1.0, ""maximum"": 3000.0 },
            ""sizeX"": { ""type"": ""number"", ""minimum"": 0.001, ""maximum"": 3.0 },
            ""sizeY"": { ""type"": ""number"", ""minimum"": 0.001, ""maximum"": 3.0 },
            ""sizeZ"": { ""type"": ""number"", ""minimum"": 0.001, ""maximum"": 3.0 },
            ""hardness"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0, ""description"": ""Attack sharpness and high-frequency excitation"" },
            ""resonance"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0, ""description"": ""Modal sustain/ring length"" },
            ""roughness"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0, ""description"": ""Micro surface friction texture"" },
            ""unevenness"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0, ""description"": ""Macroscopic surface bumps / shape irregularity (0.0-1.0); active on both bodyA and bodyB during sliding and rolling"" },
            ""supportDecayMs"": { ""type"": ""number"", ""minimum"": -1.0, ""maximum"": 10000.0, ""description"": ""Support decay time T60 [ms]. Negative or omitted values indicate free support. Zero suppresses the decay tail."" },
            ""waterDepth"": { ""type"": ""number"", ""minimum"": 0.001, ""maximum"": 5.0, ""description"": ""Water depth [m] for WaterPool/liquid. Overrides WaterPool sizeY/sizeYMm."" },
            ""isStatic"": { ""type"": ""boolean"" },
            ""plateResonance"": {
              ""type"": [""object"", ""null""],
              ""additionalProperties"": false,
              ""description"": ""Optional thin rectangular plate resonance. Requires shape Plate, nonliquid material, explicit X/Y/Z dimensions, and Y at most 10% of the smaller of X/Z. Null clears the setting."",
              ""properties"": {
                ""support"": { ""type"": ""string"", ""enum"": [""SimplySupported"", ""ClampedFundamental""], ""default"": ""SimplySupported"" },
                ""poissonRatio"": { ""type"": ""number"", ""exclusiveMinimum"": -1, ""exclusiveMaximum"": 0.5, ""default"": 0.3 },
                ""dampingRatio"": { ""type"": ""number"", ""minimum"": 0.0001, ""maximum"": 0.25, ""default"": 0.015 }
              }
            },
            ""aimAtBodyB"": { ""type"": ""boolean"", ""description"": ""Directs bodyA velocity toward bodyB"" }
          }
        }";

        private const string AtomicLayerSchemaJson = @"
      {
        ""type"": ""object"",
        ""required"": [""kind""],
        ""properties"": {
          ""kind"": {
            ""type"": ""string"",
            ""enum"": [""HardClick"", ""ModalBody"", ""FrictionSlide"", ""VortexTone"", ""ShockPulse"", ""BubbleChirp"", ""GrainBurst"", ""TonalOsc"", ""MaterialImpact"", ""MaterialFriction"", ""MechLatch"", ""RailSlide"", ""RatchetTrain"", ""CoilSpring"", ""RotorHousing""]
          },
          ""timeSec"": { ""type"": ""number"", ""minimum"": 0.0 },
          ""durationSec"": { ""type"": ""number"", ""minimum"": 0.005 },
          ""gain"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 3.0 },
          ""pan"": { ""type"": ""number"", ""minimum"": -1.0, ""maximum"": 1.0 },
          ""freqStartHz"": { ""type"": ""number"", ""minimum"": 20.0, ""maximum"": 20000.0 },
          ""freqEndHz"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 20000.0 },
          ""attackMs"": { ""type"": ""number"", ""minimum"": 0.05, ""maximum"": 2000.0 },
          ""decayMs"": { ""type"": ""number"", ""minimum"": 0.35, ""maximum"": 4000.0 },
          ""q"": { ""type"": ""number"", ""minimum"": 0.4, ""maximum"": 32.0 },
          ""inharmonicity"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0 },
          ""roughness"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0, ""description"": ""Micro surface roughness / friction texture (0.0-1.0); omit to use material default"" },
          ""unevenness"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0, ""description"": ""Macroscopic surface unevenness / bumps (0.0-1.0) for MaterialImpact, MaterialFriction, and RailSlide; omit to use material default"" },
          ""drive"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0 },
          ""rateStartHz"": { ""type"": ""number"", ""minimum"": 2.0, ""maximum"": 800.0, ""description"": ""Event rate [Hz] (RatchetTrain effective max: 125 Hz, max 360 events)"" },
          ""rateEndHz"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 800.0, ""description"": ""Ending event rate [Hz] (RatchetTrain effective max: 125 Hz)"" },
          ""regularity"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0 },
          ""modRateHz"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 600.0 },
          ""modDepth"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0 },
          ""materialA"": { ""type"": ""string"", ""description"": ""Primary physical MaterialLibrary ID for MaterialImpact, MaterialFriction, MechLatch, RailSlide, RatchetTrain, and RotorHousing"" },
          ""materialB"": { ""type"": ""string"", ""description"": ""Secondary / housing physical MaterialLibrary ID for MaterialImpact, MaterialFriction, MechLatch, RailSlide, RatchetTrain, and RotorHousing"" },
          ""shapeA"": { ""type"": ""string"", ""enum"": [""Sphere"", ""Box"", ""Cylinder"", ""Plate"", ""WaterPool""] },
          ""shapeB"": { ""type"": ""string"", ""enum"": [""Sphere"", ""Box"", ""Cylinder"", ""Plate"", ""WaterPool""] },
          ""sizeAMm"": { ""type"": ""number"", ""minimum"": 1.0, ""maximum"": 3000.0, ""description"": ""Primary part / striker representative size [mm]; scales physical resonance and transient weight"" },
          ""sizeBMm"": { ""type"": ""number"", ""minimum"": 1.0, ""maximum"": 3000.0, ""description"": ""Secondary body / housing / enclosure representative size [mm]; scales enclosure resonance and decay"" },
          ""wallThicknessMm"": { ""type"": ""number"", ""minimum"": 0.2, ""maximum"": 500.0, ""description"": ""Optional wall or plate thickness [mm] of secondary body/enclosure B for thin-shell flexural modes; omit for automatic estimate from shapeB and sizeBMm"" },
          ""wallThicknessAMm"": { ""type"": ""number"", ""minimum"": 0.2, ""maximum"": 500.0, ""description"": ""Explicit striker A wall thickness [mm]; MaterialImpact with Box or Cylinder shapeA."" },
          ""wallThicknessBMm"": { ""type"": ""number"", ""minimum"": 0.2, ""maximum"": 500.0, ""description"": ""Explicit body B wall thickness [mm], superseding legacy wallThicknessMm; MaterialImpact, MaterialFriction, MechLatch or RailSlide."" },
          ""speedMs"": { ""type"": ""number"", ""minimum"": 0.05, ""maximum"": 80.0, ""description"": ""Initial or contact relative speed [m/s]"" },
          ""speedEndMs"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 80.0, ""description"": ""Terminal relative speed [m/s] at end of motion; omit for constant speedMs"" },
          ""normalLoad"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0, ""description"": ""Applied normal contact load / preload (0.0-1.0); omit for neutral default"" },
          ""hardness"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0 },
          ""resonance"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0 },
          ""supportDecayMs"": { ""type"": ""number"", ""minimum"": -1.0, ""maximum"": 10000.0, ""description"": ""Support decay time T60 [ms]. Negative or omitted values indicate free support. Zero suppresses the decay tail."" }
        }
      }";

        private static string BuildActionPartIdsEnumJson()
        {
            var ids = new List<string>(ActionPartCatalog.All.Count);
            foreach (var part in ActionPartCatalog.All)
                ids.Add(part.Id);
            return JsonSerializer.Serialize(ids);
        }

        private static readonly string ActionPartLayerOverrideSchemaJson = BuildActionPartLayerOverrideSchemaJson();

        private static string BuildActionPartLayerOverrideSchemaJson()
        {
            // Keep numeric limits in sync with the atomic layer schema.
            var schema = JsonNode.Parse(AtomicLayerSchemaJson)!.AsObject();
            schema["required"] = new JsonArray("layerIndex");
            schema["additionalProperties"] = false;
            var properties = schema["properties"]!.AsObject();
            properties.Remove("kind");
            properties["layerIndex"] = new JsonObject { ["type"] = "integer", ["minimum"] = 0 };
            properties["mute"] = new JsonObject { ["type"] = "boolean" };
            properties["timeOffsetSec"] = new JsonObject { ["type"] = "number" };
            properties["gainScale"] = new JsonObject { ["type"] = "number", ["minimum"] = 0 };
            properties["timeSec"]!["maximum"] = 30;
            properties["durationSec"]!["maximum"] = 30;
            foreach (string key in new[] { "materialA", "materialB" })
                properties[key] = JsonSerializer.SerializeToNode(new { type = "string", @enum = Enum.GetNames<MaterialId>() });
            foreach (string key in new[] { "shapeA", "shapeB" })
                properties[key] = JsonSerializer.SerializeToNode(new { type = "string", @enum = Enum.GetNames<ShapeKind>() });
            return schema.ToJsonString();
        }

        private static string BuildActionPartPropertiesJson()
        {
            string materials = JsonSerializer.Serialize(Enum.GetNames<MaterialId>());
            string shapes = JsonSerializer.Serialize(Enum.GetNames<ShapeKind>());
            return @"
            ""partId"": { ""type"": ""string"", ""enum"": " + BuildActionPartIdsEnumJson() + @" },
            ""materialA"": { ""type"": ""string"", ""enum"": " + materials + @" },
            ""shapeA"": { ""type"": ""string"", ""enum"": " + shapes + @" },
            ""materialB"": { ""type"": ""string"", ""enum"": " + materials + @" },
            ""shapeB"": { ""type"": ""string"", ""enum"": " + shapes + @" },
            ""tempoScale"": { ""type"": ""number"", ""minimum"": 0.25, ""maximum"": 4.0 },
            ""forceScale"": { ""type"": ""number"", ""minimum"": 0.2, ""maximum"": 2.5 },
            ""tightness"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0 }";
        }

        private static string BuildActionPartPlacementSchemaJson()
        {
            return @"
          {
            ""type"": ""object"",
            ""additionalProperties"": false,
            ""required"": [""partId""],
            ""properties"": {
              " + BuildActionPartPropertiesJson() + @",
              ""timeSec"": { ""type"": ""number"", ""minimum"": 0, ""maximum"": 30 },
              ""durationSec"": { ""type"": ""number"", ""minimum"": 0.05, ""maximum"": 5.0, ""description"": ""Independent action duration [sec]. Omit or 0 to use part default duration."" },
              ""gain"": { ""type"": ""number"", ""minimum"": 0, ""maximum"": 3 },
              ""pan"": { ""type"": ""number"", ""minimum"": -1, ""maximum"": 1 },
              ""layerOverrides"": {
                ""type"": ""array"",
                ""maxItems"": 32,
                ""items"": " + ActionPartLayerOverrideSchemaJson + @"
              }
            }
          }";
        }

        private const string AtomicRecipeOptionPropertiesJson = @"
          ""name"": { ""type"": ""string"" },
          ""durationSec"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 30.0 },
          ""tempoScale"": { ""type"": ""number"", ""minimum"": 0.25, ""maximum"": 4.0, ""default"": 1.0 },
          ""pitchScale"": { ""type"": ""number"", ""minimum"": 0.25, ""maximum"": 4.0, ""default"": 1.0 },
          ""seed"": { ""type"": ""integer"", ""default"": 1024 },
          ""sampleRate"": { ""type"": ""integer"", ""default"": 48000 },
          ""channels"": { ""type"": ""integer"", ""enum"": [1, 2], ""default"": 2 },
          ""listenerDistanceM"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 50.0, ""default"": 0.6, ""description"": ""Observation distance from source to listener [m] (0.0-50.0; <=0 bypasses distance air-absorption and near-field filtering)"" },
          ""reverbMix"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0, ""default"": 0.0 },
          ""reverbRt60Sec"": { ""type"": ""number"", ""minimum"": 0.15, ""maximum"": 4.0, ""default"": 0.8 },
          ""autoNormalize"": { ""type"": ""boolean"", ""default"": true },
          ""targetPeakDb"": { ""type"": ""number"", ""minimum"": -24.0, ""maximum"": -0.05, ""default"": -1.0 },
          ""trimSilence"": { ""type"": ""boolean"", ""default"": true },
          ""cavity"": {
            ""type"": ""object"",
            ""properties"": {
              ""lengthM"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 5.0 },
              ""damping"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0 },
              ""apertureBrightness"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0 },
              ""wetMix"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0 }
            }
          }";

        private const string AudioOperationItemSchemaJson = @"
        {
          ""type"": ""object"",
          ""required"": [""type""],
          ""properties"": {
            ""type"": {
              ""type"": ""string"",
              ""enum"": [
                ""trim"", ""auto_trim_silence"", ""fade"", ""gain"",
                ""pitch_speed"", ""resample"", ""channels"", ""pan"",
                ""normalize_peak"", ""limiter"", ""spatial_reverb""
              ]
            },
            ""startSec"": { ""type"": ""number"" },
            ""endSec"": { ""type"": ""number"" },
            ""thresholdDb"": { ""type"": ""number"" },
            ""tailThresholdDb"": { ""type"": ""number"" },
            ""leadMarginMs"": { ""type"": ""number"" },
            ""tailMarginMs"": { ""type"": ""number"" },
            ""fadeInSec"": { ""type"": ""number"" },
            ""fadeOutSec"": { ""type"": ""number"" },
            ""curve"": { ""type"": ""string"", ""enum"": [""linear"", ""cosine"", ""exponential""] },
            ""gainDb"": { ""type"": ""number"" },
            ""rate"": { ""type"": ""number"" },
            ""semitones"": { ""type"": ""number"" },
            ""targetSampleRate"": { ""type"": ""integer"" },
            ""targetChannels"": { ""type"": ""integer"", ""enum"": [1, 2] },
            ""pan"": { ""type"": ""number"", ""minimum"": -1.0, ""maximum"": 1.0 },
            ""targetDb"": { ""type"": ""number"" },
            ""ceilingDb"": { ""type"": ""number"" },
            ""wetMix"": { ""type"": ""number"" },
            ""dryMix"": { ""type"": ""number"" },
            ""rt60Sec"": { ""type"": ""number"" },
            ""preDelayMs"": { ""type"": ""number"" },
            ""damping"": { ""type"": ""number"" },
            ""diffusion"": { ""type"": ""number"" },
            ""stereoWidth"": { ""type"": ""number"" },
            ""extendTail"": { ""type"": ""boolean"" }
          },
          ""additionalProperties"": false
        }";

        public static object[] GetToolDefinitions()
        {
            string phenomenaEnumJson = BuildGenerateMaterialPhenomenaEnumJson();
            string actionPartPlacementSchemaJson = BuildActionPartPlacementSchemaJson();
            return new object[]
            {
                new
                {
                    name = "inspect_capabilities",
                    description = "Get supported physical materials, shapes, interaction modes, presets, the action parts catalog, parameter ranges and units (1mm-3.0m 3-axis size, waterDepth, floor/usagePreset behavior), non-timbral DSP operations, mix_timeline schema keys, and planned phenomena.",
                    inputSchema = ParseSchema(@"
                    {
                      ""type"": ""object"",
                      ""properties"": {
                        ""includePresets"": { ""type"": ""boolean"", ""default"": true },
                        ""includeMaterials"": { ""type"": ""boolean"", ""default"": true },
                        ""includeSchemas"": { ""type"": ""boolean"", ""default"": true },
                        ""includeActionParts"": { ""type"": ""boolean"", ""default"": true },
                        ""includeActionPartLayers"": { ""type"": ""boolean"", ""default"": false },
                        ""actionPartFilter"": { ""type"": ""string"" },
                        ""presetFilter"": { ""type"": ""string"", ""description"": ""Optional substring filter for preset name or file name"" }
                      },
                      ""additionalProperties"": false
                    }")
                },
                new
                {
                    name = "generate_material",
                    description = "Synthesize deterministic physical audio WAV file(s) from PhysSE.Core using a base preset and/or explicit physical scene parameters. Supports continuous 3D particle scattering with a single material or multiple ambient layers. Suppression parameters are fixed automatically per preset/material pair. Normal responses return only output path, duration, impact count, and failure flags (isSilent, clipped). By default, each WAV comes with a .physse file in the same directory with the same base name that you can open and edit directly in PhysSE_3D.",
                    inputSchema = ParseSchema(@"
                    {
                      ""type"": ""object"",
                      ""properties"": {
                        ""outputPath"": { ""type"": ""string"", ""description"": ""Output .wav file path for single generation (or base name for variations)"" },
                        ""outputDir"": { ""type"": ""string"", ""description"": ""Output directory when generating multiple variations or auto-naming"" },
                        ""writePhysse"": { ""type"": ""boolean"", ""default"": true, ""description"": ""Write a companion .physse project file alongside each generated .wav file (default: true)"" },
                        ""overwrite"": { ""type"": ""boolean"", ""default"": false, ""description"": ""Explicitly allow overwriting existing output file(s)"" },
                        ""fileNamePrefix"": { ""type"": ""string"", ""default"": ""PhysSE"" },
                        ""basePreset"": { ""type"": ""string"", ""description"": ""Preset index (1-based), preset name, or file name"" },
                        ""saveSceneJsonPath"": { ""type"": ""string"", ""description"": ""Optional path to write the resolved .physse.json state"" },
                        ""phenomenon"": { ""type"": ""string"", ""enum"": " + phenomenaEnumJson + @", ""default"": ""contact_fluid"" },
                        ""scene"": {
                          ""type"": ""object"",
                          ""additionalProperties"": false,
                          ""description"": ""Explicit physical scene overrides applied over basePreset (or default state)."",
                          ""properties"": {
                            ""presetName"": { ""type"": ""string"" },
                            ""synthesisMode"": { ""type"": ""string"", ""enum"": [""Single"", ""Compound"", ""Ambient""] },
                            ""phenomenon"": { ""type"": ""string"", ""enum"": " + phenomenaEnumJson + @" },
                            ""continuousDurationSec"": { ""type"": ""number"", ""minimum"": 0.05, ""maximum"": 120.0, ""description"": ""Continuous phenomenon duration [sec] (0.05-120.0)"" },
                            ""aimAtBodyB"": { ""type"": ""boolean"", ""description"": ""Redirect bodyA velocity toward bodyB"" },
                            ""bodyA"": " + BodySceneSchemaJson + @",
                            ""bodyB"": " + BodySceneSchemaJson + @",
                            ""microphone"": {
                              ""type"": ""object"",
                              ""additionalProperties"": false,
                              ""properties"": {
                                ""position"": " + Vec3SchemaJson + @",
                                ""yawDeg"": { ""type"": ""number"" },
                                ""pitchDeg"": { ""type"": ""number"" },
                                ""stereoWidth"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0 }
                              }
                            },
                            ""room"": {
                              ""type"": ""object"",
                              ""additionalProperties"": false,
                              ""properties"": {
                                ""dimensions"": " + Vec3SchemaJson + @",
                                ""absorption"": { ""type"": ""number"", ""minimum"": 0.05, ""maximum"": 0.95 },
                                ""enableReverb"": { ""type"": ""boolean"", ""description"": ""Note: overwritten to false if export.usagePreset is VRChatSpatialMonoDry unless also set alongside room"" },
                                ""enableFloor"": { ""type"": ""boolean"", ""description"": ""When true, y=0 acts as a physical floor for gravity rebounds and rolling"" },
                                ""floorMaterial"": {
                                  ""type"": ""string"",
                                  ""enum"": [
                                    ""Concrete"", ""Granite"", ""Sandstone"", ""Pebble"",
                                    ""Steel"", ""Aluminum"", ""BrassBell"", ""Gold"", ""Silver"", ""Copper"",
                                    ""HardwoodOak"", ""SoftwoodCedar"", ""HollowWoodBox"",
                                    ""Water"", ""Glass"", ""TemperedGlass"", ""HardPlastic"",
                                    ""Rubber"", ""SoilSand"", ""FoliageLeaf"", ""ClothFabric""
                                  ],
                                  ""description"": ""Material of the physical floor at y=0 (default: Concrete)""
                                },
                                ""floorHardness"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0 },
                                ""floorResonance"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0 },
                                ""floorRoughness"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0 },
                                ""floorUnevenness"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0 }
                              }
                            },
                            ""simulation"": {
                              ""type"": ""object"",
                              ""additionalProperties"": false,
                              ""properties"": {
                                ""mode"": { ""type"": ""string"", ""enum"": [""Auto"", ""Impact"", ""Friction"", ""ImpactAndSlide""] },
                                ""enableImpact"": { ""type"": ""boolean"" },
                                ""enableFriction"": { ""type"": ""boolean"" },
                                ""enableDebrisOrSplash"": { ""type"": ""boolean"" },
                                ""strictContacts"": { ""type"": ""boolean"", ""default"": false, ""description"": ""Use only the first linear swept contact between supported shapes, without approximate or forced impacts. Incompatible with aimAtBodyB."" },
                                ""spatializeEmissions"": { ""type"": ""boolean"", ""default"": false, ""description"": ""Apply source-position-dependent spatial processing to contact emissions."" },
                                ""debrisAmount"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0 },
                                ""slideDurationSec"": { ""type"": ""number"", ""minimum"": 0.05, ""maximum"": 20.0 },
                                ""durationSec"": { ""type"": ""number"", ""minimum"": 0.3, ""maximum"": 120.0, ""description"": ""Output duration [sec] (up to 20s for single contact; up to 120s for enableAmbientScatter / ambientLayers)."" },
                                ""enableAmbientScatter"": { ""type"": ""boolean"", ""description"": ""When true, synthesizes a continuous 3D ambient particle stream (3D spatial scatter + internal DenseBed + shared spatial reverb) directly in a single generate_material call over durationSec."" },
                                ""denseBedMix"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0, ""description"": ""Continuous DenseBed background ratio [0..1] used when enableAmbientScatter is true."" },
                                ""scatterRatePerSec"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 160.0, ""description"": ""Discrete 3D particle arrival rate [events/sec] used when enableAmbientScatter is true."" },
                                ""scatterDistanceMaxM"": { ""type"": ""number"", ""minimum"": 1.5, ""maximum"": 25.0, ""description"": ""Maximum 3D scatter radius [m] used when enableAmbientScatter is true."" },
                                ""spatialReverbMix"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0, ""description"": ""Shared 3D spatial reverb wet mix [0..1] used when enableAmbientScatter is true."" },
                                ""spatialReverbRt60Sec"": { ""type"": ""number"", ""minimum"": 0.2, ""maximum"": 4.0, ""description"": ""Shared 3D spatial reverb RT60 [sec] used when enableAmbientScatter is true."" },
                                ""seed"": { ""type"": ""integer"" }
                              }
                            },
                            ""export"": {
                              ""type"": ""object"",
                              ""additionalProperties"": false,
                              ""properties"": {
                                ""usagePreset"": { ""type"": ""string"", ""enum"": [""VRChatSpatialMonoDry"", ""StandaloneStereoWet"", ""Custom""] },
                                ""sampleRate"": { ""type"": ""integer"", ""minimum"": 22050, ""maximum"": 96000 },
                                ""bitDepth"": { ""type"": [""integer"", ""string""], ""description"": ""16, 24, 32 (or Pcm16, Pcm24, Float32)"" },
                                ""autoNormalize"": { ""type"": ""boolean"" },
                                ""targetPeakDb"": { ""type"": ""number"", ""minimum"": -24.0, ""maximum"": -0.05 },
                                ""outputGainDb"": { ""type"": ""number"", ""minimum"": -24.0, ""maximum"": 24.0 },
                                ""trimSilence"": { ""type"": ""boolean"" },
                                ""batchVelocitySteps"": { ""type"": ""integer"", ""minimum"": 1, ""maximum"": 5 },
                                ""batchVariationsPerStep"": { ""type"": ""integer"", ""minimum"": 1, ""maximum"": 8 },
                                ""fileNamePrefix"": { ""type"": ""string"" }
                              }
                            },
                            ""cavity"": {
                              ""type"": ""object"",
                              ""additionalProperties"": false,
                              ""properties"": {
                                ""lengthM"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 5.0, ""description"": ""1D acoustic tube/cavity effective length [m] (<=0.002 bypasses)"" },
                                ""damping"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0, ""description"": ""Internal tube damping and high-frequency absorption [0..1]"" },
                                ""apertureBrightness"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0, ""description"": ""Open-end radiation brightness [0..1]"" },
                                ""wetMix"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0, ""description"": ""Cavity resonator wet mix [0..1]"" }
                              }
                            },
                            ""combustion"": {
                              ""type"": ""object"",
                              ""additionalProperties"": false,
                              ""properties"": {
                                ""releaseEnergyJ"": { ""type"": ""number"", ""minimum"": 0.1, ""maximum"": 1000000.0, ""description"": ""Released energy [J]"" },
                                ""pulseRateStartHz"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 300.0, ""description"": ""Initial combustion pulse rate [Hz] (<=0.01 with pulseRateEndHz<=0.01 for single-shot)"" },
                                ""pulseRateEndHz"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 300.0, ""description"": ""Final combustion pulse rate [Hz]"" },
                                ""regularity"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0, ""description"": ""Pulse regularity [0..1] (0=Poisson random, 1=quasi-periodic)"" },
                                ""expansionMs"": { ""type"": ""number"", ""minimum"": 0.5, ""maximum"": 500.0, ""description"": ""Positive-pressure expansion duration [ms]"" },
                                ""turbulenceMix"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0, ""description"": ""Turbulent combustion noise mix [0..1]"" },
                                ""pulseMix"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0 },
                                ""crackleMix"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0 }
                              }
                            },
                            ""airWind"": {
                              ""type"": ""object"",
                              ""additionalProperties"": false,
                              ""properties"": {
                                ""windSpeedStartMs"": { ""type"": ""number"", ""minimum"": 0.5, ""maximum"": 100.0, ""description"": ""Initial relative wind speed [m/s]"" },
                                ""windSpeedEndMs"": { ""type"": ""number"", ""minimum"": 0.5, ""maximum"": 100.0, ""description"": ""Final relative wind speed [m/s]"" },
                                ""obstacleSizeMm"": { ""type"": ""number"", ""minimum"": 1.0, ""maximum"": 5000.0, ""description"": ""Representative obstacle or gap size [mm]"" },
                                ""turbulence"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0, ""description"": ""Turbulence intensity [0..1]"" },
                                ""gustIntensity"": { ""type"": ""number"", ""minimum"": 0, ""maximum"": 1 },
                                ""gustBodyMix"": { ""type"": ""number"", ""minimum"": 0, ""maximum"": 1 },
                                ""vortexMix"": { ""type"": ""number"", ""minimum"": 0, ""maximum"": 1 },
                                ""buffetingMix"": { ""type"": ""number"", ""minimum"": 0, ""maximum"": 1 },
                                ""leafRustleMix"": { ""type"": ""number"", ""minimum"": 0, ""maximum"": 1, ""default"": 0, ""description"": ""Leaf rustle layer mix; 0 preserves legacy wind"" },
                                ""leafSizeMm"": { ""type"": ""number"", ""minimum"": 8, ""maximum"": 250, ""default"": 65, ""description"": ""Representative leaf size [mm]"" },
                                ""leafDensity"": { ""type"": ""number"", ""minimum"": 0, ""maximum"": 1, ""default"": 0.55, ""description"": ""Leaf density"" }
                              }
                            },
                            ""flowingWater"": {
                              ""type"": ""object"",
                              ""additionalProperties"": false,
                              ""description"": ""Parameters for the flowing_water phenomenon."",
                              ""properties"": {
                                ""flowSpeedMs"": { ""type"": ""number"", ""minimum"": 0, ""maximum"": 8, ""default"": 0.85, ""description"": ""Flow speed [m/s]"" },
                                ""waterDepthM"": { ""type"": ""number"", ""minimum"": 0.002, ""maximum"": 3, ""default"": 0.12, ""description"": ""Water depth [m]"" },
                                ""slopeDeg"": { ""type"": ""number"", ""minimum"": 0, ""maximum"": 45, ""default"": 4, ""description"": ""Channel slope [degrees]"" },
                                ""bedRoughnessM"": { ""type"": ""number"", ""minimum"": 0, ""maximum"": 0.5, ""default"": 0.025, ""description"": ""Characteristic bed roughness [m]"" },
                                ""aeration"": { ""type"": ""number"", ""minimum"": 0, ""maximum"": 1, ""default"": 0.35, ""description"": ""Aeration fraction"" }
                              }
                            },
                            ""paperSheet"": {
                              ""type"": ""object"",
                              ""additionalProperties"": false,
                              ""properties"": {
                                ""thicknessMm"": { ""type"": ""number"", ""minimum"": 0.03, ""maximum"": 2 },
                                ""stiffness"": { ""type"": ""number"", ""minimum"": 0, ""maximum"": 1 },
                                ""gestureSpeed"": { ""type"": ""number"", ""minimum"": 0.2, ""maximum"": 3 },
                                ""eventCount"": { ""type"": ""integer"", ""minimum"": 1, ""maximum"": 16 },
                                ""frictionMix"": { ""type"": ""number"", ""minimum"": 0, ""maximum"": 1 },
                                ""snapMix"": { ""type"": ""number"", ""minimum"": 0, ""maximum"": 1 },
                                ""flutterMix"": { ""type"": ""number"", ""minimum"": 0, ""maximum"": 1 }
                              }
                            },
                            ""springRatchet"": {
                              ""type"": ""object"",
                              ""additionalProperties"": false,
                              ""properties"": {
                                ""coilSizeMm"": { ""type"": ""number"", ""minimum"": 4, ""maximum"": 250 },
                                ""tension"": { ""type"": ""number"", ""minimum"": 0, ""maximum"": 1 },
                                ""teethRateStartHz"": { ""type"": ""number"", ""minimum"": 0, ""maximum"": 180 },
                                ""teethRateEndHz"": { ""type"": ""number"", ""minimum"": 0, ""maximum"": 180 },
                                ""ratchetMix"": { ""type"": ""number"", ""minimum"": 0, ""maximum"": 1 },
                                ""springMix"": { ""type"": ""number"", ""minimum"": 0, ""maximum"": 1 },
                                ""frictionMix"": { ""type"": ""number"", ""minimum"": 0, ""maximum"": 1 }
                              }
                            },
                            ""sizzleCut"": {
                              ""type"": ""object"",
                              ""additionalProperties"": false,
                              ""properties"": {
                                ""intensity"": { ""type"": ""number"", ""minimum"": 0, ""maximum"": 1 },
                                ""crispness"": { ""type"": ""number"", ""minimum"": 0, ""maximum"": 1 },
                                ""popRateHz"": { ""type"": ""number"", ""minimum"": 0, ""maximum"": 350 },
                                ""chopCount"": { ""type"": ""integer"", ""minimum"": 1, ""maximum"": 16 },
                                ""sizzleMix"": { ""type"": ""number"", ""minimum"": 0, ""maximum"": 1 },
                                ""steamMix"": { ""type"": ""number"", ""minimum"": 0, ""maximum"": 1 },
                                ""cutMix"": { ""type"": ""number"", ""minimum"": 0, ""maximum"": 1 },
                                ""boardImpactMix"": { ""type"": ""number"", ""minimum"": 0, ""maximum"": 1 }
                              }
                            },
                            ""compoundAction"": {
                              ""type"": ""object"",
                              ""additionalProperties"": false,
                              ""properties"": {
                                ""actionType"": { ""type"": ""string"", ""description"": ""Compound action identifier. Custom accepts explicit steps."" },
                                ""tempoScale"": { ""type"": ""number"", ""minimum"": 0.35, ""maximum"": 3 },
                                ""forceScale"": { ""type"": ""number"", ""minimum"": 0.2, ""maximum"": 2.2 },
                                ""tightness"": { ""type"": ""number"", ""minimum"": 0, ""maximum"": 1 },
                                ""steps"": {
                                  ""type"": ""array"",
                                  ""maxItems"": 64,
                                  ""items"": {
                                    ""type"": ""object"",
                                    ""properties"": {
                                      ""timeSec"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 120.0 },
                                      ""durationSec"": { ""type"": ""number"", ""minimum"": 0.005, ""maximum"": 10.0 },
                                      ""kind"": { ""type"": ""string"" },
                                      ""pitchHz"": { ""type"": ""number"", ""minimum"": 30.0, ""maximum"": 16000.0 },
                                      ""intensity"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 3.0 },
                                      ""damping"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0 },
                                      ""speedStart"": { ""type"": ""number"", ""minimum"": 0.1, ""maximum"": 5.0 },
                                      ""speedEnd"": { ""type"": ""number"", ""minimum"": 0.1, ""maximum"": 5.0 }
                                    }
                                  }
                                }
                              }
                            }
                          }
                        },
                        ""ambientLayers"": {
                          ""type"": ""array"",
                          ""minItems"": 1,
                          ""maxItems"": 8,
                          ""description"": ""Multi-preset / multi-material continuous 3D ambient scatter layers rendered with PhysSE.Core built-in balance (internal DenseBed + 3D Poisson + shared SpatialReverb). Global durationSec, denseBedMix, scatterRatePerSec, scatterDistanceMaxM, spatialReverbMix, spatialReverbRt60Sec, and export settings are taken from root scene."",
                          ""items"": {
                            ""type"": ""object"",
                            ""additionalProperties"": false,
                            ""properties"": {
                              ""basePreset"": { ""type"": ""string"", ""description"": ""Preset index (1-based), preset name, file name, or .physse.json path"" },
                              ""scene"": { ""type"": ""object"", ""description"": ""Optional physical scene overrides for this layer (same schema as root scene)"" },
                              ""weight"": { ""type"": ""number"", ""minimum"": 0.01, ""maximum"": 100.0, ""default"": 1.0, ""description"": ""Relative occurrence/density weight of this layer"" },
                              ""minDistanceM"": { ""type"": ""number"", ""minimum"": 0.3, ""maximum"": 25.0 },
                              ""maxDistanceM"": { ""type"": ""number"", ""minimum"": 0.5, ""maximum"": 25.0 },
                              ""minElevationDeg"": { ""type"": ""number"", ""minimum"": -90.0, ""maximum"": 90.0 },
                              ""maxElevationDeg"": { ""type"": ""number"", ""minimum"": -90.0, ""maximum"": 90.0 }
                            }
                          }
                        },
                        ""variations"": {
                          ""type"": ""object"",
                          ""description"": ""Generate up to 8 randomized parameter variations within specified [min, max] ranges"",
                          ""properties"": {
                            ""count"": { ""type"": ""integer"", ""minimum"": 1, ""maximum"": 8, ""default"": 1 },
                            ""seedStart"": { ""type"": ""integer"", ""default"": 1024 },
                            ""sizeARangeMm"": { ""type"": ""array"", ""items"": { ""type"": ""number"" }, ""minItems"": 2, ""maxItems"": 2, ""description"": ""BodyA size range in mm [min, max] (overrides sizeARangeM)"" },
                            ""sizeBRangeMm"": { ""type"": ""array"", ""items"": { ""type"": ""number"" }, ""minItems"": 2, ""maxItems"": 2, ""description"": ""BodyB size range in mm [min, max] (overrides sizeBRangeM)"" },
                            ""sizeARangeM"": { ""type"": ""array"", ""items"": { ""type"": ""number"" }, ""minItems"": 2, ""maxItems"": 2 },
                            ""sizeBRangeM"": { ""type"": ""array"", ""items"": { ""type"": ""number"" }, ""minItems"": 2, ""maxItems"": 2 },
                            ""speedRangeMs"": { ""type"": ""array"", ""items"": { ""type"": ""number"" }, ""minItems"": 2, ""maxItems"": 2 },
                            ""hardnessARange"": { ""type"": ""array"", ""items"": { ""type"": ""number"" }, ""minItems"": 2, ""maxItems"": 2 },
                            ""resonanceARange"": { ""type"": ""array"", ""items"": { ""type"": ""number"" }, ""minItems"": 2, ""maxItems"": 2 },
                            ""resonanceBRange"": { ""type"": ""array"", ""items"": { ""type"": ""number"" }, ""minItems"": 2, ""maxItems"": 2 },
                            ""waterDepthRangeM"": { ""type"": ""array"", ""items"": { ""type"": ""number"" }, ""minItems"": 2, ""maxItems"": 2 },
                            ""debrisAmountRange"": { ""type"": ""array"", ""items"": { ""type"": ""number"" }, ""minItems"": 2, ""maxItems"": 2 }
                          }
                        },
                        ""velocityBatch"": { ""type"": ""boolean"", ""default"": false, ""description"": ""Export velocity-step variations via BatchExporter (capped at 12 files total)"" },
                        ""includeDetails"": { ""type"": ""boolean"", ""default"": false, ""description"": ""Include resolved physical paramsSummary and extended timing/format fields (no spectral analysis)"" }
                      },
                      ""additionalProperties"": false
                    }")
                },
                new
                {
                    name = "process_audio",
                    description = "Apply offline non-timbral editing, spatial, peak-safety, and reverb operations (trim, auto_trim_silence, fade, gain, pitch_speed, resample, channels, pan, normalize_peak, limiter, spatial_reverb) to a WAV file.",
                    inputSchema = ParseSchema(@"
                    {
                      ""type"": ""object"",
                      ""required"": [""inputPath"", ""outputPath""],
                      ""properties"": {
                        ""inputPath"": { ""type"": ""string"" },
                        ""outputPath"": { ""type"": ""string"" },
                        ""overwrite"": { ""type"": ""boolean"", ""default"": false, ""description"": ""Explicitly allow overwriting existing output file"" },
                        ""bitDepth"": { ""type"": ""integer"", ""enum"": [16, 24, 32] },
                        ""operations"": {
                          ""type"": ""array"",
                          ""maxItems"": 32,
                          ""items"": " + AudioOperationItemSchemaJson + @"
                        }
                      },
                      ""additionalProperties"": false
                    }")
                },
                new
                {
                    name = "mix_timeline",
                    description = "Mix multiple WAV files or inline PhysSE physical scenes using explicit timed events, discrete Poisson/GranularLoop scatter tracks, 3D positioning (position3D / azimuthDeg / elevationDeg / distanceM with physical distance attenuation & air absorption), shared distance-linked D/R spatialReverb bus, and master editing/safety operations.",
                    inputSchema = ParseSchema(@"
                    {
                      ""type"": ""object"",
                      ""required"": [""outputPath""],
                      ""properties"": {
                        ""outputPath"": { ""type"": ""string"" },
                        ""eventsSidecarPath"": { ""type"": ""string"" },
                        ""writeEventsSidecar"": { ""type"": ""boolean"", ""default"": true },
                        ""overwrite"": { ""type"": ""boolean"", ""default"": false, ""description"": ""Explicitly allow overwriting existing output/sidecar files"" },
                        ""sampleRate"": { ""type"": ""integer"", ""default"": 48000 },
                        ""channels"": { ""type"": ""integer"", ""enum"": [1, 2], ""default"": 2 },
                        ""bitDepth"": { ""type"": ""integer"", ""enum"": [16, 24, 32], ""default"": 16 },
                        ""durationSec"": { ""type"": ""number"", ""minimum"": 0.05, ""maximum"": 120.0 },
                        ""seed"": { ""type"": ""integer"", ""default"": 1024 },
                        ""sources"": {
                          ""type"": ""object"",
                          ""description"": ""Map of sourceId -> WAV path string, { path }, or { basePreset, scene } inline synthesis"",
                          ""additionalProperties"": {
                            ""description"": ""String path to WAV, or object with 'path' or 'basePreset'+'scene'"",
                            ""type"": [""string"", ""object""]
                          }
                        },
                        ""events"": {
                          ""type"": ""array"",
                          ""maxItems"": 512,
                          ""description"": ""Explicit timed audio placements with 3D spatialization, distance attenuation, pitch variation, trim, and fades."",
                          ""items"": {
                            ""type"": ""object"",
                            ""required"": [""source""],
                            ""properties"": {
                              ""id"": { ""type"": ""string"" },
                              ""source"": { ""type"": ""string"", ""description"": ""Source ID from 'sources' or direct WAV path"" },
                              ""timeSec"": { ""type"": ""number"", ""default"": 0.0 },
                              ""trimStartSec"": { ""type"": ""number"", ""default"": 0.0 },
                              ""trimEndSec"": { ""type"": ""number"" },
                              ""gainDb"": { ""type"": ""number"", ""default"": 0.0, ""description"": ""Added directly to distanceM attenuation"" },
                              ""pitchScale"": { ""type"": ""number"", ""default"": 1.0 },
                              ""pan"": { ""type"": ""number"", ""minimum"": -1.0, ""maximum"": 1.0, ""default"": 0.0 },
                              ""itdMs"": { ""type"": ""number"", ""description"": ""Optional interaural time difference [-3..3 ms]; defaults to pan*0.35ms (or 0.65ms when 3D coords are used)"" },
                              ""distanceM"": { ""type"": ""number"", ""description"": ""Distance [m] for physical attenuation + air LPF (added on top of gainDb)"" },
                              ""position3D"": { ""type"": ""array"", ""items"": { ""type"": ""number"" }, ""minItems"": 3, ""maxItems"": 3, ""description"": ""Optional 3D listener-relative position [x(right+), y(up+), z(front+)] in meters"" },
                              ""azimuthDeg"": { ""type"": ""number"", ""description"": ""Optional horizontal azimuth [deg] (0=front, +90=right, -90=left, +-180=back)"" },
                              ""elevationDeg"": { ""type"": ""number"", ""description"": ""Optional elevation [deg] (-90..+90)"" },
                              ""reverbSend"": { ""type"": ""number"", ""description"": ""Optional explicit send level to spatialReverb bus (0..4); auto-computed from distance & criticalDistanceM if omitted"" },
                              ""fadeInSec"": { ""type"": ""number"", ""default"": 0.002 },
                              ""fadeOutSec"": { ""type"": ""number"", ""default"": 0.008 }
                            }
                          }
                        },
                        ""scatterTracks"": {
                          ""type"": ""array"",
                          ""maxItems"": 16,
                          ""description"": ""Stochastic Poisson or GranularLoop discrete particle scatter tracks. Use 'gainDbRange' [min, max]; distanceRangeM attenuation is added on top of gainDbRange."",
                          ""items"": {
                            ""type"": ""object"",
                            ""required"": [""sources""],
                            ""properties"": {
                              ""id"": { ""type"": ""string"" },
                              ""mode"": { ""type"": ""string"", ""enum"": [""Poisson"", ""GranularLoop""], ""default"": ""Poisson"" },
                              ""sources"": { ""type"": ""array"", ""items"": { ""type"": ""string"" } },
                              ""startSec"": { ""type"": ""number"", ""default"": 0.0 },
                              ""endSec"": { ""type"": ""number"", ""default"": 5.0 },
                              ""ratePerSec"": { ""type"": ""number"", ""default"": 20.0 },
                              ""modulationHz"": { ""type"": ""number"", ""default"": 0.0 },
                              ""modulationDepth"": { ""type"": ""number"", ""default"": 0.0 },
                              ""grainIntervalSec"": { ""type"": ""number"", ""default"": 0.14 },
                              ""jitterSec"": { ""type"": ""number"", ""default"": 0.03 },
                              ""trimStartRangeSec"": { ""type"": ""array"", ""items"": { ""type"": ""number"" } },
                              ""trimDurationRangeSec"": { ""type"": ""array"", ""items"": { ""type"": ""number"" } },
                              ""gainDbRange"": { ""type"": ""array"", ""items"": { ""type"": ""number"" }, ""description"": ""Random gain range [min, max] in dB (combined additively with distanceRangeM; alias 'gainRangeDb' accepted with warning)"" },
                              ""pitchRange"": { ""type"": ""array"", ""items"": { ""type"": ""number"" } },
                              ""panRange"": { ""type"": ""array"", ""items"": { ""type"": ""number"" } },
                              ""distanceRangeM"": { ""type"": ""array"", ""items"": { ""type"": ""number"" }, ""description"": ""Random distance [min, max] in meters for attenuation + air LPF (added to gainDbRange)"" },
                              ""azimuthRangeDeg"": { ""type"": ""array"", ""items"": { ""type"": ""number"" }, ""description"": ""3D horizontal azimuth range [minDeg, maxDeg]"" },
                              ""elevationRangeDeg"": { ""type"": ""array"", ""items"": { ""type"": ""number"" }, ""description"": ""3D elevation range [minDeg, maxDeg]"" },
                              ""areaWeightedDistance"": { ""type"": ""boolean"", ""default"": false, ""description"": ""Sample distance proportional to 2D ring area (r ~ sqrt(u), density ~ 2*pi*r dr)"" },
                              ""stereoWidth"": { ""type"": ""number"", ""minimum"": 0.0, ""maximum"": 1.0, ""default"": 0.92, ""description"": ""L/R spatial stereo width across scatter modes (0=mono, 1=wide)"" },
                              ""reverbSend"": { ""type"": ""number"", ""description"": ""Optional explicit send level to spatialReverb bus"" },
                              ""fadeInSec"": { ""type"": ""number"", ""default"": 0.002, ""description"": ""Per-grain fade-in [sec]."" },
                              ""fadeOutSec"": { ""type"": ""number"", ""default"": 0.015, ""description"": ""Per-grain fade-out [sec]."" },
                              ""maxEvents"": { ""type"": ""integer"", ""minimum"": 1, ""maximum"": 6000, ""default"": 4000 }
                            }
                          }
                        },
                        ""spatialReverb"": {
                          ""type"": ""object"",
                          ""description"": ""Shared 3D diffuse stereo FDN reverb bus with automatic distance-linked Direct/Reverb (D/R) ratio."",
                          ""properties"": {
                            ""enabled"": { ""type"": ""boolean"", ""default"": true },
                            ""rt60Sec"": { ""type"": ""number"", ""default"": 1.1 },
                            ""preDelayMs"": { ""type"": ""number"", ""default"": 12.0 },
                            ""damping"": { ""type"": ""number"", ""default"": 0.45 },
                            ""diffusion"": { ""type"": ""number"", ""default"": 0.80 },
                            ""stereoWidth"": { ""type"": ""number"", ""default"": 1.0 },
                            ""wetMix"": { ""type"": ""number"", ""default"": 0.30 },
                            ""criticalDistanceM"": { ""type"": ""number"", ""default"": 2.5 }
                          }
                        },
                        ""masterOperations"": {
                          ""type"": ""array"",
                          ""maxItems"": 32,
                          ""items"": " + AudioOperationItemSchemaJson + @"
                        }
                      },
                      ""additionalProperties"": false
                    }")
                },
                new
                {
                    name = "expand_action_parts",
                    description = "List the action parts catalog or expand one part or a combination of parts into an AtomicRecipe layers array without rendering WAV audio. The expanded recipe exposes individual layers for inspection, editing and reuse.",
                    inputSchema = ParseSchema(@"
                    {
                      ""type"": ""object"",
                      ""additionalProperties"": false,
                      ""properties"": {
                        " + BuildActionPartPropertiesJson() + @",
                        ""category"": { ""type"": ""string"", ""enum"": [""slide_friction"", ""lock_switch"", ""rotate_gear"", ""spring_impact"", ""air_drive""] },
                        ""includeLayers"": { ""type"": ""boolean"" },
                        ""actionParts"": {
                          ""type"": ""array"",
                          ""maxItems"": 32,
                          ""items"": " + actionPartPlacementSchemaJson + @"
                        },
                        ""layers"": {
                          ""type"": ""array"",
                          ""maxItems"": 64,
                          ""items"": " + AtomicLayerSchemaJson + @"
                        },
                        ""recipeOptions"": {
                          ""type"": ""object"",
                          ""additionalProperties"": false,
                          ""properties"": { " + AtomicRecipeOptionPropertiesJson + @" }
                        }
                      }
                    }")
                },
                new
                {
                    name = "synthesize_recipe",
                    description = "Synthesize audio from catalog action parts (actionParts), atomic layers (layers), bounded 1D slider motion (sliderMotion), or any combination of these inputs. Each action part expands into one or more atomic layers. By default, each WAV comes with a .physse file in the same directory with the same base name that you can open and edit directly in PhysSE_3D.",
                    inputSchema = ParseSchema(@"
                    {
                      ""type"": ""object"",
                      ""required"": [""recipe""],
                      ""properties"": {
                        ""recipe"": {
                          ""type"": ""object"",
                          ""anyOf"": [
                            { ""required"": [""actionParts""], ""properties"": { ""actionParts"": { ""minItems"": 1 } } },
                            { ""required"": [""layers""], ""properties"": { ""layers"": { ""minItems"": 1 } } },
                            { ""required"": [""sliderMotion""] }
                          ],
                          ""properties"": {
                            " + AtomicRecipeOptionPropertiesJson + @",
                            ""actionParts"": {
                              ""type"": ""array"",
                              ""minItems"": 1,
                              ""maxItems"": 32,
                              ""items"": " + actionPartPlacementSchemaJson + @"
                            },
                            ""sliderMotion"": {
                              ""type"": ""object"",
                              ""additionalProperties"": false,
                              ""required"": [""keyframes""],
                              ""description"": ""Bounded 1D motion for foley, not a force simulation. Linear keyframe motion drives friction and end-stop sounds. The position limits must differ by at least 0.001 m."",
                              ""properties"": {
                                ""minPositionM"": { ""type"": ""number"", ""minimum"": -10, ""maximum"": 10, ""default"": 0 },
                                ""maxPositionM"": { ""type"": ""number"", ""minimum"": -10, ""maximum"": 10, ""default"": 0.3 },
                                ""minImpactSpeedMs"": { ""type"": ""number"", ""minimum"": 0, ""maximum"": 80, ""default"": 0.05 },
                                ""keyframes"": {
                                  ""type"": ""array"",
                                  ""minItems"": 2,
                                  ""maxItems"": 64,
                                  ""description"": ""Times are strictly increasing, at least 0.001 s apart. Positions must be inside the specified limits."",
                                  ""items"": {
                                    ""type"": ""object"",
                                    ""additionalProperties"": false,
                                    ""required"": [""timeSec"", ""positionM""],
                                    ""properties"": {
                                      ""timeSec"": { ""type"": ""number"", ""minimum"": 0, ""maximum"": 30 },
                                      ""positionM"": { ""type"": ""number"", ""minimum"": -10, ""maximum"": 10 }
                                    }
                                  }
                                },
                                ""friction"": {
                                  ""type"": ""object"",
                                  ""description"": ""RailSlide template. Motion overrides timing, duration, speed and modulation depth. Set gain to 0 to mute."",
                                  ""allOf"": [" + AtomicLayerSchemaJson + @", { ""properties"": { ""kind"": { ""const"": ""RailSlide"" } } }],
                                  ""unevaluatedProperties"": false
                                },
                                ""endContact"": {
                                  ""type"": ""object"",
                                  ""description"": ""MaterialImpact or MechLatch template. Motion overrides timing and speeds. Set gain to 0 to mute."",
                                  ""allOf"": [" + AtomicLayerSchemaJson + @", { ""properties"": { ""kind"": { ""enum"": [""MaterialImpact"", ""MechLatch""] } } }],
                                  ""unevaluatedProperties"": false
                                }
                              }
                            },
                            ""layers"": {
                              ""type"": ""array"",
                              ""maxItems"": 64,
                              ""items"": " + AtomicLayerSchemaJson + @"
                            }
                          }
                        },
                        ""returnExpandedRecipe"": { ""type"": ""boolean"", ""default"": false },
                        ""outputPath"": { ""type"": ""string"", ""description"": ""Target .wav file path"" },
                        ""writePhysse"": { ""type"": ""boolean"", ""default"": true, ""description"": ""Write a companion .physse project file alongside each generated .wav file (default: true)"" },
                        ""overwrite"": { ""type"": ""boolean"", ""default"": false, ""description"": ""Explicitly allow overwriting existing output file"" },
                        ""bitDepth"": { ""type"": ""integer"", ""enum"": [16, 24, 32], ""default"": 16 }
                      },
                      ""additionalProperties"": false
                    }")
                },
                new
                {
                    name = "analyze_audio",
                    description = "Objective physical acoustic measurement tool for verifying generated WAV files during iterative sound design (use alongside listening via read_file when supported). Returns pure physical measurements grouped as safety (isSilent, clipped, DC offset flag), spectrum (7-band energy ratios, centroid, rolloff85, spectral flatness, spectral peaks), dynamics (peak, active-region crest factor, kurtosis, primary attack rise time, peak-to-tail decay, band-wise T20), timeStructure (discrete onsets, transient density, time segments), microTime (phase coherence, attack asymmetry), and spatial (stereo correlation & balance), plus optional 5-panel multi-resolution diagnostic PNG, without evaluations, judgments, or advice.",
                    inputSchema = ParseSchema(@"
                    {
                      ""type"": ""object"",
                      ""required"": [""inputPath""],
                      ""properties"": {
                        ""inputPath"": { ""type"": ""string"" },
                        ""topSpectralPeaks"": { ""type"": ""integer"", ""minimum"": 1, ""maximum"": 20, ""default"": 8 },
                        ""segmentSec"": { ""type"": ""number"", ""minimum"": 0.2, ""maximum"": 5.0, ""default"": 1.0, ""description"": ""Segment duration in seconds (auto-widened if total segments would exceed 40)"" },
                        ""spectrogramPath"": { ""type"": ""string"", ""description"": ""Optional .png output path for 5-panel diagnostic plot (full waveform + onsets, +-20ms attack zoom, dB decay envelope, short-window 256pt and long-window 2048pt log-frequency spectrograms)"" },
                        ""overwrite"": { ""type"": ""boolean"", ""default"": false, ""description"": ""Explicitly allow overwriting existing spectrogram PNG file"" },
                        ""imageWidth"": { ""type"": ""integer"", ""minimum"": 480, ""maximum"": 2400, ""default"": 1200 },
                        ""imageHeight"": { ""type"": ""integer"", ""minimum"": 480, ""maximum"": 2000, ""default"": 960 }
                      },
                      ""additionalProperties"": false
                    }")
                },
                new
                {
                    name = "synthesize_inverse",
                    description = "Synthesize deterministic physical audio WAV from 3D structural part geometries, physical materials, support impedances, and kinematic interactions (linearSlides, hingedClosures, camSnaps, freeImpacts, rolling, rotaryRatchets, threadedRotations, elasticReleases, sheetDeformations, fluidInteractions, airflows, combustion) without timbral presets.",
                    inputSchema = ParseSchema(@"
                    {
                      ""type"": ""object"",
                      ""required"": [
                        ""inverseScene""
                      ],
                      ""additionalProperties"": false,
                      ""properties"": {
                        ""inverseScene"": {
                          ""type"": ""object"",
                          ""additionalProperties"": false,
                          ""properties"": {
                            ""name"": { ""type"": ""string"" },
                            ""durationSec"": { ""type"": ""number"" },
                            ""seed"": { ""type"": ""integer"" },
                            ""parts"": {
                              ""type"": ""array"",
                              ""items"": {
                                ""type"": ""object"",
                                ""additionalProperties"": false,
                                ""properties"": {
                                  ""id"": { ""type"": ""string"" },
                                  ""material"": { ""type"": ""string"" },
                                  ""shape"": { ""type"": ""string"" },
                                  ""dimensionsM"": {
                                    ""type"": [
                                      ""array"",
                                      ""object""
                                    ]
                                  },
                                  ""wallThicknessM"": { ""type"": ""number"" },
                                  ""bottomWallThicknessM"": { ""type"": ""number"" },
                                  ""openFaces"": { ""type"": ""integer"" },
                                  ""positionM"": {
                                    ""type"": [
                                      ""array"",
                                      ""object""
                                    ]
                                  },
                                  ""surfaceRoughness"": { ""type"": ""number"" },
                                  ""macroUnevenness"": { ""type"": ""number"" },
                                  ""geometricToleranceM"": { ""type"": ""number"" },
                                  ""support"": {
                                    ""type"": ""object"",
                                    ""additionalProperties"": false,
                                    ""properties"": {
                                      ""kind"": { ""type"": ""string"" },
                                      ""supportMaterial"": { ""type"": ""string"" },
                                      ""supportThicknessM"": { ""type"": ""number"" },
                                      ""supportSpanM"": { ""type"": ""number"" },
                                      ""parentPartId"": { ""type"": ""string"" },
                                      ""jointPreloadN"": { ""type"": ""number"" },
                                      ""contactAreaRatio"": { ""type"": ""number"" }
                                    }
                                  }
                                }
                              },
                              ""minItems"": 1,
                              ""maxItems"": 32
                            },
                            ""linearSlides"": {
                              ""type"": ""array"",
                              ""items"": {
                                ""type"": ""object"",
                                ""additionalProperties"": false,
                                ""properties"": {
                                  ""movingPartId"": { ""type"": ""string"" },
                                  ""guidePartId"": { ""type"": ""string"" },
                                  ""stopTargetPartId"": { ""type"": ""string"" },
                                  ""startTimeSec"": { ""type"": ""number"" },
                                  ""strokeLengthM"": { ""type"": ""number"" },
                                  ""travelDistanceM"": { ""type"": ""number"" },
                                  ""slideDurationSec"": { ""type"": ""number"" },
                                  ""initialSpeedMs"": { ""type"": ""number"" },
                                  ""peakSpeedMs"": { ""type"": ""number"" },
                                  ""terminalSpeedMs"": { ""type"": ""number"" },
                                  ""externalNormalLoadN"": { ""type"": ""number"" },
                                  ""railClearanceM"": { ""type"": ""number"" },
                                  ""cavityOpenStartRatio"": { ""type"": ""number"" },
                                  ""cavityOpenEndRatio"": { ""type"": ""number"" }
                                }
                              }
                            },
                            ""hingedClosures"": {
                              ""type"": ""array"",
                              ""items"": {
                                ""type"": ""object"",
                                ""additionalProperties"": false,
                                ""properties"": {
                                  ""movingPartId"": { ""type"": ""string"" },
                                  ""basePartId"": { ""type"": ""string"" },
                                  ""startTimeSec"": { ""type"": ""number"" },
                                  ""hingeRadiusM"": { ""type"": ""number"" },
                                  ""initialAngleRad"": { ""type"": ""number"" },
                                  ""initialAngularSpeedRadSec"": { ""type"": ""number"" },
                                  ""appliedClosingTorqueNm"": { ""type"": ""number"" },
                                  ""gravityMps2"": { ""type"": ""number"" },
                                  ""hingePinRadiusM"": { ""type"": ""number"" },
                                  ""hingeFrictionPreloadN"": { ""type"": ""number"" },
                                  ""rimInterferenceDepthM"": { ""type"": ""number"" },
                                  ""rimInterferenceHeightM"": { ""type"": ""number"" },
                                  ""finalOpenApertureRatio"": { ""type"": ""number"" }
                                }
                              }
                            },
                            ""camSnaps"": {
                              ""type"": ""array"",
                              ""items"": {
                                ""type"": ""object"",
                                ""additionalProperties"": false,
                                ""properties"": {
                                  ""actuatorPartId"": { ""type"": ""string"" },
                                  ""catchPartId"": { ""type"": ""string"" },
                                  ""hostEnclosurePartId"": { ""type"": ""string"" },
                                  ""startTimeSec"": { ""type"": ""number"" },
                                  ""camTravelM"": { ""type"": ""number"" },
                                  ""interferenceHeightM"": { ""type"": ""number"" },
                                  ""springStiffnessNPerM"": { ""type"": ""number"" },
                                  ""actuationSpeedMs"": { ""type"": ""number"" },
                                  ""preloadForceN"": { ""type"": ""number"" }
                                }
                              }
                            },
                            ""freeImpacts"": {
                              ""type"": ""array"",
                              ""items"": {
                                ""type"": ""object"",
                                ""additionalProperties"": false,
                                ""properties"": {
                                  ""movingPartId"": { ""type"": ""string"" },
                                  ""targetPartId"": { ""type"": ""string"" },
                                  ""startTimeSec"": { ""type"": ""number"" },
                                  ""dropHeightM"": { ""type"": ""number"" },
                                  ""initialVelocityMs"": { ""type"": [ ""array"", ""object"" ] },
                                  ""gravityMps2"": { ""type"": ""number"" },
                                  ""angularSpeedRadSec"": { ""type"": ""number"" },
                                  ""allowBrittleFracture"": { ""type"": ""boolean"" },
                                  ""fractureFragmentScale"": { ""type"": ""number"" },
                                  ""transitionToRolling"": { ""type"": ""boolean"" },
                                  ""maxBounces"": { ""type"": ""integer"" }
                                }
                              }
                            },
                            ""rolling"": {
                              ""type"": ""array"",
                              ""items"": {
                                ""type"": ""object"",
                                ""additionalProperties"": false,
                                ""properties"": {
                                  ""movingPartId"": { ""type"": ""string"" },
                                  ""surfacePartId"": { ""type"": ""string"" },
                                  ""startTimeSec"": { ""type"": ""number"" },
                                  ""initialSpeedMs"": { ""type"": ""number"" },
                                  ""travelDirection"": { ""type"": [ ""array"", ""object"" ] },
                                  ""gravityMps2"": { ""type"": ""number"" },
                                  ""surfaceSlopeDeg"": { ""type"": ""number"" },
                                  ""maxDurationSec"": { ""type"": ""number"" },
                                  ""spinTiltRad"": { ""type"": ""number"" }
                                }
                              }
                            },
                            ""rotaryRatchets"": {
                              ""type"": ""array"",
                              ""items"": {
                                ""type"": ""object"",
                                ""additionalProperties"": false,
                                ""properties"": {
                                  ""rotorPartId"": { ""type"": ""string"" },
                                  ""pawlOrStatorPartId"": { ""type"": ""string"" },
                                  ""hostEnclosurePartId"": { ""type"": ""string"" },
                                  ""startTimeSec"": { ""type"": ""number"" },
                                  ""detentCountPerRev"": { ""type"": ""integer"" },
                                  ""totalRotationRad"": { ""type"": ""number"" },
                                  ""initialAngularSpeedRadSec"": { ""type"": ""number"" },
                                  ""endAngularSpeedRadSec"": { ""type"": ""number"" },
                                  ""driveTorqueNm"": { ""type"": ""number"" },
                                  ""pawlSpringStiffnessNPerM"": { ""type"": ""number"" },
                                  ""detentDepthM"": { ""type"": ""number"" },
                                  ""shaftFrictionPreloadN"": { ""type"": ""number"" },
                                  ""regularity"": { ""type"": ""number"" }
                                }
                              }
                            },
                            ""threadedRotations"": {
                              ""type"": ""array"",
                              ""items"": {
                                ""type"": ""object"",
                                ""additionalProperties"": false,
                                ""properties"": {
                                  ""rotatingPartId"": { ""type"": ""string"" },
                                  ""matingPartId"": { ""type"": ""string"" },
                                  ""hostEnclosurePartId"": { ""type"": ""string"" },
                                  ""startTimeSec"": { ""type"": ""number"" },
                                  ""threadPitchM"": { ""type"": ""number"" },
                                  ""totalRotationRad"": { ""type"": ""number"" },
                                  ""meanAngularSpeedRadSec"": { ""type"": ""number"" },
                                  ""turnStrokes"": { ""type"": ""integer"" },
                                  ""axialPreloadStartN"": { ""type"": ""number"" },
                                  ""axialPreloadEndN"": { ""type"": ""number"" },
                                  ""threadClearanceM"": { ""type"": ""number"" },
                                  ""seatAtEnd"": { ""type"": ""boolean"" }
                                }
                              }
                            },
                            ""elasticReleases"": {
                              ""type"": ""array"",
                              ""items"": {
                                ""type"": ""object"",
                                ""additionalProperties"": false,
                                ""properties"": {
                                  ""elasticPartId"": { ""type"": ""string"" },
                                  ""stopPartId"": { ""type"": ""string"" },
                                  ""hostEnclosurePartId"": { ""type"": ""string"" },
                                  ""startTimeSec"": { ""type"": ""number"" },
                                  ""deflectionM"": { ""type"": ""number"" },
                                  ""stiffnessNPerM"": { ""type"": ""number"" },
                                  ""preloadForceN"": { ""type"": ""number"" },
                                  ""loadDurationSec"": { ""type"": ""number"" },
                                  ""springRingRatio"": { ""type"": ""number"" },
                                  ""reboundCount"": { ""type"": ""integer"" }
                                }
                              }
                            },
                            ""sheetDeformations"": {
                              ""type"": ""array"",
                              ""items"": {
                                ""type"": ""object"",
                                ""additionalProperties"": false,
                                ""properties"": {
                                  ""sheetPartId"": { ""type"": ""string"" },
                                  ""contactPartId"": { ""type"": ""string"" },
                                  ""startTimeSec"": { ""type"": ""number"" },
                                  ""durationSec"": { ""type"": ""number"" },
                                  ""thicknessM"": { ""type"": ""number"" },
                                  ""bendingModulusGpa"": { ""type"": ""number"" },
                                  ""inPlaneTensionNPerM"": { ""type"": ""number"" },
                                  ""bendAngleRad"": { ""type"": ""number"" },
                                  ""bendingAngularSpeedRadSec"": { ""type"": ""number"" },
                                  ""curvatureChangePerM"": { ""type"": ""number"" },
                                  ""bucklingSnapCount"": { ""type"": ""integer"" },
                                  ""slidingSpeedMs"": { ""type"": ""number"" },
                                  ""normalContactForceN"": { ""type"": ""number"" },
                                  ""tearingSpeedMs"": { ""type"": ""number"" },
                                  ""tensileStressMpa"": { ""type"": ""number"" },
                                  ""tearStrengthMpa"": { ""type"": ""number"" },
                                  ""cycleCount"": { ""type"": ""integer"" },
                                  ""travelDirection"": { ""type"": [ ""array"", ""object"" ] }
                                }
                              }
                            },
                            ""fluidInteractions"": {
                              ""type"": ""array"",
                              ""items"": {
                                ""type"": ""object"",
                                ""additionalProperties"": false,
                                ""properties"": {
                                  ""fluidPartId"": { ""type"": ""string"" },
                                  ""containerPartId"": { ""type"": ""string"" },
                                  ""impactorPartId"": { ""type"": ""string"" },
                                  ""startTimeSec"": { ""type"": ""number"" },
                                  ""durationSec"": { ""type"": ""number"" },
                                  ""volumeFlowRateM3PerSec"": { ""type"": ""number"" },
                                  ""jetDiameterM"": { ""type"": ""number"" },
                                  ""jetDropHeightM"": { ""type"": ""number"" },
                                  ""initialFillRatio"": { ""type"": ""number"" },
                                  ""fluidDepthM"": { ""type"": ""number"" },
                                  ""dropHeightM"": { ""type"": ""number"" },
                                  ""impactSpeedMs"": { ""type"": ""number"" },
                                  ""gravityMps2"": { ""type"": ""number"" },
                                  ""channelSlopeDeg"": { ""type"": ""number"" },
                                  ""bedRoughnessM"": { ""type"": ""number"" },
                                  ""aerationRatio"": { ""type"": ""number"" },
                                  ""surfaceBreakupRatio"": { ""type"": ""number"" },
                                  ""entryPositionM"": { ""type"": [ ""array"", ""object"" ] }
                                }
                              }
                            },
                            ""airflows"": {
                              ""type"": ""array"",
                              ""items"": {
                                ""type"": ""object"",
                                ""additionalProperties"": false,
                                ""properties"": {
                                  ""obstaclePartId"": { ""type"": ""string"" },
                                  ""cavityPartId"": { ""type"": ""string"" },
                                  ""startTimeSec"": { ""type"": ""number"" },
                                  ""durationSec"": { ""type"": ""number"" },
                                  ""flowSpeedStartMs"": { ""type"": ""number"" },
                                  ""flowSpeedEndMs"": { ""type"": ""number"" },
                                  ""apertureDiameterM"": { ""type"": ""number"" },
                                  ""turbulenceIntensity"": { ""type"": ""number"" },
                                  ""gustIntensity"": { ""type"": ""number"" },
                                  ""porousElementDensity"": { ""type"": ""number"" },
                                  ""porousElementSizeM"": { ""type"": ""number"" },
                                  ""flowDirection"": { ""type"": [ ""array"", ""object"" ] },
                                  ""startPositionM"": { ""type"": [ ""array"", ""object"" ] },
                                  ""endPositionM"": { ""type"": [ ""array"", ""object"" ] }
                                }
                              }
                            },
                            ""combustion"": {
                              ""type"": ""array"",
                              ""items"": {
                                ""type"": ""object"",
                                ""additionalProperties"": false,
                                ""properties"": {
                                  ""sourcePartId"": { ""type"": ""string"" },
                                  ""enclosurePartId"": { ""type"": ""string"" },
                                  ""startTimeSec"": { ""type"": ""number"" },
                                  ""durationSec"": { ""type"": ""number"" },
                                  ""heatReleaseRateW"": { ""type"": ""number"" },
                                  ""releaseEnergyJ"": { ""type"": ""number"" },
                                  ""overpressurePa"": { ""type"": ""number"" },
                                  ""expansionSpeedMs"": { ""type"": ""number"" },
                                  ""pulseRateStartHz"": { ""type"": ""number"" },
                                  ""pulseRateEndHz"": { ""type"": ""number"" },
                                  ""regularity"": { ""type"": ""number"" },
                                  ""turbulenceIntensity"": { ""type"": ""number"" },
                                  ""positionM"": { ""type"": [ ""array"", ""object"" ] }
                                }
                              }
                            },
                            ""microphone"": {
                              ""type"": ""object"",
                              ""additionalProperties"": false,
                              ""properties"": {
                                ""position"": {
                                  ""type"": [
                                    ""array"",
                                    ""object""
                                  ]
                                },
                                ""yawDeg"": { ""type"": ""number"" },
                                ""pitchDeg"": { ""type"": ""number"" },
                                ""stereoWidth"": { ""type"": ""number"" }
                              }
                            },
                            ""room"": {
                              ""type"": ""object"",
                              ""additionalProperties"": false,
                              ""properties"": {
                                ""dimensions"": {
                                  ""type"": [
                                    ""array"",
                                    ""object""
                                  ]
                                },
                                ""absorption"": { ""type"": ""number"" },
                                ""enableReverb"": { ""type"": ""boolean"" },
                                ""enableFloor"": { ""type"": ""boolean"" },
                                ""floorMaterial"": { ""type"": ""string"" },
                                ""floorHardness"": { ""type"": ""number"" },
                                ""floorResonance"": { ""type"": ""number"" },
                                ""floorRoughness"": { ""type"": ""number"" },
                                ""floorUnevenness"": { ""type"": ""number"" }
                              }
                            },
                            ""export"": {
                              ""type"": ""object"",
                              ""additionalProperties"": false,
                              ""properties"": {
                                ""sampleRate"": { ""type"": ""integer"" },
                                ""bitDepth"": { ""type"": ""string"" },
                                ""usagePreset"": { ""type"": ""string"" },
                                ""autoNormalize"": { ""type"": ""boolean"" },
                                ""targetPeakDb"": { ""type"": ""number"" },
                                ""outputGainDb"": { ""type"": ""number"" },
                                ""trimSilence"": { ""type"": ""boolean"" },
                                ""batchVelocitySteps"": { ""type"": ""integer"" },
                                ""batchVariationsPerStep"": { ""type"": ""integer"" },
                                ""fileNamePrefix"": { ""type"": ""string"" }
                              }
                            }
                          }
                        },
                        ""outputPath"": { ""type"": ""string"" },
                        ""writePhysse"": {
                          ""type"": ""boolean"",
                          ""default"": true
                        },
                        ""overwrite"": {
                          ""type"": ""boolean"",
                          ""default"": false
                        },
                        ""bitDepth"": {
                          ""type"": ""integer"",
                          ""enum"": [
                            16,
                            24,
                            32
                          ],
                          ""default"": 16
                        },
                        ""includeDerivedSummary"": {
                          ""type"": ""boolean"",
                          ""default"": false
                        }
                      }
                    }")
                }
            };
        }

        private static JsonElement ParseSchema(string json)
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.Clone();
        }
    }
}
