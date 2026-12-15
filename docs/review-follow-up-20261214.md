# 2026-12-14 レビュー対応：物理音響と比較テスト

既存の素材ライブラリ・発音器・手作業のレシピは維持した。以下の物理経路は既定で有効にせず、必要なシーンで指定する。

| 入口 | 変更点 | 対象外・注意点 |
|:--|:--|:--|
| `generate_material` → `scene.simulation.strictContacts` | `StrictContactEvaluator.cs` が対応形状の最初の接触だけを計算。距離がある静止物体や、すれ違いから衝突音を作らない。 | 等速・軸に平行な箱／薄板／真球の接触検証用。床反発、重力、破片、継続摩擦は対象外。 |
| `scene.bodyA.plateResonance` / `scene.bodyB.plateResonance` | `RectangularPlateResonator.cs` が材料の弾性・密度と板の寸法・支持、打点を別々に扱う。 | 薄い矩形板用。固定端は基本モードの近似。実機の音圧や複雑な固定構造は未校正。 |
| `scene.simulation.spatializeEmissions` | `PhysSEEngine.cs`、`RoomAcousticsProcessor.cs` が接触などの音を発生位置ごとに処理し、後期残響は共有する。 | 連続移動の個別波面ではなく、イベント・区間単位。旧経路は未指定時に維持。 |
| `synthesize_recipe` → `recipe.sliderMotion` | `MechanismMotionRecipe.cs` が位置キーフレームから摩擦と端への接触を決める。途中停止では端の衝突音を出さない。既存 `layers` と組み合わせ可能。 | 1次元の指定軌跡。力学計算で複数の部品を同期させるソルバーではない。 |
| `generate_material` → `phenomenon: flowing_water`、`scene.flowingWater` | `FlowingWaterSynthesizer.cs` が流速・水深・勾配・川床の粗さ・気泡量から連続音を生成。 | CFDや現場で校正した音圧ではない。降雨による地面の含水量の連続変化や、水流に沿う複数発音点は未実装。 |
| `scene.airWind.leafRustleMix` | `AirWindSynthesizer.cs` で風に連動した非周期の葉擦れを選べる。カルマン渦の周波数遷移はフラグ廃止で常時連続化。 | 葉擦れは既定値0で無効。実録により近く聞こえるかの聴感評価は別に行う。 |

## コードと評価の修正

- `AudioPostProcessor.cs`、`PhysSEEngine.cs`：通常とレシピでピーク正規化の範囲をそろえ、シーンから呼ぶレシピにも手動出力ゲインを渡す。
- `RoomAcousticsProcessor.cs`、`DynamicMicrophoneProcessor.cs`：左右の到達時間差を秒で指定し、サンプルレートに依存させない。移動マイクの床反射は、その時点の直接音と反射経路の距離から計算する。
- `AtomicRecipeSynthesizer.cs`：`ModalBody.Q` の指定を有効にした。`HardClick.DecayMs` は `AttackMs` 未指定時の代替値であることを入力仕様に明示し、指定の意味を変えて旧クリック音を変えない。壁厚は A/B の個別指定を追加し、従来の `wallThicknessMm` は互換用として保持。
- `tools/bench_loop.py`：`analyze_audio` の現行形式を読む。必須値を −120 dB や 0 に置き換えず、存在しない基準とは比較しない。元の基準は上書きしない。古い解析形式の基準を使っている場合、新しい名前で基準を保存し直す。意図的に削除された全区間平均 RMS は使わない。
- 本変更は既存の `PhenomenaCatalog` とMCPの公開仕様を更新した。現象の処理・入力宣言をすべて単一レジストリに移すことや、録音条件をそろえた精度の校正は別の作業。

## ローカル／CIでの確認方法

```bash
dotnet build PhysSE.sln -c Release
python3 -B -m unittest discover -s tools/tests -v
dotnet run --project tools/physics_smoke/PhysicsSmoke.csproj -c Release
python3 -B tools/physics_smoke/mcp_smoke.py src/PhysSE.McpServer/bin/Release/net10.0/PhysSE.McpServer.dll
```

CIは上記のビルド、Pythonの回帰テスト、C#の数値テスト、MCP経由の生成・解析を実行する。これらは試聴・Unityアプリの実機テストとは別。

### ガラス破断の再現テスト

ガラスが割れて破片が落ちる音は、まず `generate_material` の `contact_fluid` で、素材 `Glass` と `enableDebrisOrSplash: true` を指定する。`strictContacts: true` は最初の接触だけの検証用で、破片の生成には使わない。汎用の `synthesize_recipe` で短い音を重ねた結果を、素材固有の破断モデルの回帰判定に使わない。

小さな再現入力は [glass_native.json](../tools/physics_smoke/fixtures/glass_native.json)。同じ入力で破片のオン／オフだけを切り替え、MCPがガラスの接触を報告すること、両方とも無音・クリップでないこと、波形が変わることを確認できる。

```sh
python -B tools/physics_smoke/glass_native.py src/PhysSE.McpServer/bin/Release/net10.0/PhysSE.McpServer.dll
```

同じ実行環境で旧版とバイト一致を確かめたい場合は `--baseline-dll` に旧版の DLL を渡す。固定のハッシュは合格条件ではない。このテストは実録にどれだけ似ているかを判定しない。以前に配布した WAV と、その後に保存した生成 JSON が別の版だったため、今後の比較では **出力した WAV と、その時の完全な入力 JSON を同じ版として保存する**。

配布した再テスト音源の入力を回収できたため、[glass_fracture_regression.json](../tools/physics_smoke/fixtures/glass_fracture_regression.json) に別途固定した。この音源も汎用レシピではなく素材固有の破断経路だった。破断が成立した後まで無傷のガラス全体を鳴らし、再接触でも励振していたため、破片より特定の共振が目立っていた。現在は破断側の共振をクラック発生時間に応じて減衰させ、強く破断した物体の旧輪郭による再接触を発音させない。初撃の相手側の共振や破片の着地音は残る。空間処理の分数遅延では、到着位置による過剰な高域の変化も減らした。

```sh
python -B tools/physics_smoke/glass_fracture.py src/PhysSE.McpServer/bin/Release/net10.0/PhysSE.McpServer.dll
```

固定入力で短い衝撃と破断後の音が残り、長い無傷物体の余韻がないことを検査する。実録全編と同じ長さや音色であることを判定するテストではない。

## 試聴フィードバック：森の強風と流水

- 森の強風の再現入力は `tools/physics_smoke/fixtures/forest_wind_revised.json`。元のシーンに枝や金属はなく、葉の周期的なばたつきと近接風圧が別々に合成されていた。葉音を外し、近接風圧だけを約58 dB下げた。ゼロにすると乱数経路が変わるため、突風・渦音を維持するよう微小な値を残している。風速・部屋・乱数シードは従来通り。
- 流水の再現入力は `tools/physics_smoke/fixtures/mountain_stream_revised.json`。水深・流速などは変更せず、`FlowingWaterSynthesizer.cs` の気泡だけを変更。音程が固定された長い共鳴を、短い減衰・小さな周波数変化・巻き込み時の広帯域成分で置き換えた。気泡の発生時刻、サイズ分布、背景の表面乱流には新しい乱数を混ぜない。気泡なしの条件は変更前と同じ波形。
- 両ファイルは MCP の `tools/call` の `params` として再生できる。これは既存シーンの狙いを保つ修正で、録音のブラインド再生成や聴感評価ではない。
