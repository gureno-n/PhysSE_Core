# PhysSE_Core & PhysSE_MCP (PhysSoundEngine)

**PhysSE（正式名：PhysSoundEngine）** — Pure C# 物理音響シンセシスエンジン（UnityEngine / 外部 NuGet 非依存）＋ .NET 10 MCP サーバー

`PhysSE_Core`（名前空間・アセンブリ：`PhysSE.Core`）は、剛体衝突・表面摩擦・流体気泡・気流渦・燃焼衝撃波・精密機構などの効果音を数式と物理モデルから生成する Pure C# ライブラリであり、Unity アプリ本体 **PhysSE_3D** のコアエンジンです。同居する **PhysSE_MCP**（`PhysSE.McpServer`）を使うことで、AI エージェント（Claude Desktop / Cursor / Codex 等）から直接 WAV 生成・加工・スペクトル解析まで実行できます。

## 主な特徴

- **外部依存ゼロ**: `PhysSE.Core`（34 ファイル・18,958 行）および `PhysSE.McpServer`（6 ファイル・3,354 行）ともに `.NET` 標準ライブラリのみで完結。
- **10 現象 × 3 モードルーター**: `Single` / `Compound` / `Ambient` を `PhysSEEngine.ResolveEffectiveMode()` で一元分岐（20 剛体素材、共通 `DspPrimitives`）。
- **14 プリミティブ・ハイブリッド合成 (`AtomicRecipeSynthesizer`)**:
  - **基本音響 (8)**: `HardClick`, `ModalBody`, `FrictionSlide`, `VortexTone`, `ShockPulse`, `BubbleChirp`, `GrainBurst`, `TonalOsc`
  - **実物理ブリッジ (2)**: `MaterialImpact`, `MaterialFriction`
  - **精密機構 (4)**: `MechLatch`, `RailSlide`, `RatchetTrain`, `CoilSpring`
- **物理安全制約（v4）**: 非物理的なサイレン発振（旧 Helmholtz モード）を撤去し、`RailSlide` を 12–180 ms にクランプ＋疎な金属アスペリティ微細衝撃パルス化。実銃 CC0 録音準拠の 8 モード鋼鉄クラスターを搭載。
- **MCP 6 ツール**: `inspect_capabilities`, `generate_material`, `synthesize_recipe`, `process_audio`, `mix_timeline`, `analyze_audio`

## Unity への導入（UPM）

`src/PhysSE.Core` には `package.json`、`noEngineReferences: true` の `PhysSE.Core.asmdef`、全スクリプト・アセンブリ定義の `.meta`（既存 GUID 維持）、および単体配布用の `LICENSE` が同梱されています。

### 1. 新規 Unity プロジェクトへの Git UPM 導入手順

1. Unity Editor で **Window > Package Manager** を開きます。
2. 左上の **`+` > Add package from git URL...** を選択し、以下の URL を入力します。

```text
https://github.com/gureno-n/PhysSE_Core.git?path=src/PhysSE.Core
```

3. 必要に応じて、利用側の `.asmdef` の **Assembly Definition References** に `PhysSE.Core` を追加します。
4. Git 未導入の環境では、Releases から配布用 ZIP を展開し **Add package from disk...** で `src/PhysSE.Core/package.json` を選択してください。

### 2. 既存 `PhysSE_3D` の内蔵 `Assets/Scripts/Core` からの差し替え手順

現行 `PhysSE_3D`（`Assets/Scripts/Core/`）には同名の `PhysSE.Core.asmdef` が内蔵されているため、そのまま UPM を追加するとアセンブリ名が重複します。**必ず以下の順で差し替えてください**（UPM 側には既存の `.cs.meta` / `PhysSE.Core.asmdef.meta` の GUID をそのまま同梱しているため、既存参照や `.asmdef` 参照は維持されます）：

1. Unity Editor を終了（または変更前に Git コミットで退避）します。
2. `Assets/Scripts/Core/` フォルダおよび `Assets/Scripts/Core.meta` を削除します。
3. `Packages/manifest.json` の `dependencies` に以下を追加します（または Package Manager の **Add package from git URL...** から追加します）：

```json
"com.physse.core": "https://github.com/gureno-n/PhysSE_Core.git?path=src/PhysSE.Core"
```

4. Unity Editor を再起動し、コンパイルエラー 0 件・EditMode テスト（`PhysSEMcpAndDspTests` 等）全件パスを確認します。

## MCP サーバーのビルドと実行（.NET 10）

```bash
dotnet build PhysSE.sln -c Release
dotnet run --project src/PhysSE.McpServer/PhysSE.McpServer.csproj -c Release
```

任意の外部プリセットフォルダを読み込む場合は環境変数 `PHYSSE_PRESETS_DIR` を指定します（未指定時は内蔵の `ScenePresetLibrary` を自動使用）。

### MCP クライアント設定例

```json
{
  "mcpServers": {
    "physse": {
      "command": "dotnet",
      "args": [
        "/path/to/physse-core/src/PhysSE.McpServer/bin/Release/net10.0/PhysSE.McpServer.dll"
      ]
    }
  }
}
```

## リポジトリ構成

```text
PhysSE_Core/
├── src/
│   ├── PhysSE.Core/        # PhysSE_Core Pure C# ライブラリ（netstandard2.1 + net10.0 / UPM対応）
│   └── PhysSE.McpServer/   # PhysSE_MCP .NET 10 スタンドアロン MCP stdio サーバー
├── PhysSE.sln
├── README.md
└── LICENSE
```

## License

MIT License (`LICENSE` を参照)
