# PhysSE_Core & PhysSE_MCP (PhysSoundEngine)

**PhysSE (PhysSoundEngine)** is a zero-dependency, pure C# procedural physical sound-effect synthesis engine (`PhysSE.Core`, UnityEngine-free / UPM-ready) paired with a standalone .NET 10 MCP server (`PhysSE.McpServer`) for AI agents (Claude Desktop, Cursor, Codex, Antigravity, etc.).

**PhysSE（正式名：PhysSoundEngine）** は、剛体衝突・表面摩擦・流体気泡・気流渦・燃焼衝撃波・精密機構などの効果音を数式と物理モデルから直接合成する Pure C# エンジン（外部 NuGet / UnityEngine 非依存）と、AI エージェントから WAV 生成・ミキシング・音響解析まで実行できる `.NET 10` MCP サーバーの統合リポジトリです。

## 注意事項 / Notice

- **AI による開発**: 本リポジトリのコーディングはすべて Gemini によって行われています。(All code in this repository is written by Gemini.)
- **開発中・動作不安定**: 現在も積極的に開発・実験中のプロジェクトであり、動作が不安定な場合や、事前の予告なく仕様・API が変更される場合があります。(Under active development; behavior may be unstable and APIs may change without notice.)
- **表現範囲の制約**: 実装されている物理モデルおよびプリミティブの範囲で音を合成するため、あらゆる効果音を作れるわけではありません。(Synthesizes sounds within the scope of its implemented physical models and primitives; it cannot generate every type of sound effect.)

## エンジン構成（3つの軸） / Engine Architecture

PhysSE は **「素材（何でできているか）」「現象（何が起きるか）」「レシピ用プリミティブ（どう組み立てるか）」** の 3 軸で音を合成します。

### 1. 素材 / Materials (`MaterialId` — 20 種)
- **石・土 (4)**: `Granite`, `Sandstone`, `Pebble`, `SoilSand`
- **金属 (6)**: `Steel`, `Aluminum`, `BrassBell`, `Gold`, `Silver`, `Copper`
- **木・ガラス・樹脂・布・葉 (9)**: `HardwoodOak`, `SoftwoodCedar`, `HollowWoodBox`, `Glass`, `TemperedGlass`, `HardPlastic`, `Rubber`, `ClothFabric`, `FoliageLeaf`
- **流体 (1)**: `Water`

### 2. 現象モデル / Phenomena (`PhenomenonId` — 10 種)
`generate_material` および `PhysSEEngine.ResolveEffectiveMode()`（`Single` / `Compound` / `Ambient` の 3 モード）から利用する物理現象エンジンです。
- `ContactFluid`, `FlowingWater`, `AirWind`, `BalloonBurst`, `FlameCombustion`, `PaperSheet`, `SpringRatchet`, `SizzleCut`, `CompoundAction`, `AtomicRecipe`

### 3. レシピ用プリミティブ / Recipe Primitives (`AtomicPrimitiveKind` — 15 種)
`synthesize_recipe`（`AtomicRecipeSynthesizer`）で多層レイヤーに組み合わせて音を作る発音モジュールです。
- **基本音響 (8)**: `HardClick`, `ModalBody`, `FrictionSlide`, `VortexTone`, `ShockPulse`, `BubbleChirp`, `GrainBurst`, `TonalOsc`
- **実物理ブリッジ (2)**: `MaterialImpact`, `MaterialFriction`
- **精密機構 (5)**: `MechLatch`, `RailSlide`, `RatchetTrain`, `CoilSpring`, `RotorHousing`

## 主な特徴 / Key Features

- **外部依存ゼロ (Zero External Dependencies)**: `PhysSE.Core`（`netstandard2.1` + `net10.0`）および `PhysSE.McpServer`（`net10.0`）ともに標準ライブラリのみで完結。
- **3D 空間音響・残響**: 共通 `DspPrimitives`、距離減衰・空気吸収 LPF、初期反射＋FDN 空間リバーブを内蔵。
- **MCP 6 ツール**:
  - `inspect_capabilities`: 利用可能な素材・現象・プリミティブ・プリセット・スキーマ照会
  - `generate_material`: 物理シーン定義からの単発・複合・環境音 WAV 生成（バリエーション / 速度バッチ対応）
  - `synthesize_recipe`: 15 プリミティブ × 20 素材を組み合わせた多層レシピ合成
  - `process_audio`: トリム・フェード・リサンプリング・空間リバーブ・ピーク正規化等の非音色加工
  - `mix_timeline`: 複数音源のタイムライン配置・3D 定位・ポアソン散布ミックス
  - `analyze_audio`: 客観的な物理音響計測（7 帯域エネルギー比、複素 STFT 位相コヒーレンス、離散オンセット検出、4 帯域 T20 減衰、5 パネル・マルチ解像度診断 PNG 生成）

## MCP サーバー導入 / MCP Server Quickstart

### 方法 1: ビルド済み単一バイナリを使う（.NET SDK 不要・推奨）

[GitHub Releases](https://github.com/gureno-n/PhysSE_Core/releases) からお使いの OS 用アーカイブ（`win-x64` / `osx-arm64` / `linux-x64`）をダウンロードして展開し、MCP クライアント設定に実行ファイルのパスを指定します。

```json
{
  "mcpServers": {
    "physse": {
      "command": "/path/to/PhysSE.McpServer"
    }
  }
}
```

### 方法 2: ソースからビルドする（.NET 10 SDK）

```bash
dotnet build PhysSE.sln -c Release
dotnet run --project src/PhysSE.McpServer/PhysSE.McpServer.csproj -c Release
```

MCP クライアントから `dll` を直接起動する場合の設定例：

```json
{
  "mcpServers": {
    "physse": {
      "command": "dotnet",
      "args": [
        "/path/to/PhysSE_Core/src/PhysSE.McpServer/bin/Release/net10.0/PhysSE.McpServer.dll"
      ]
    }
  }
}
```

### 出力先と起動オプション / Output & CLI Options

- **既定の出力先**: 引数なしで起動した場合、出力先未指定または相対パスのファイルは `<Documents>/PhysSoundEngine/Exports/MCP` に保存されます。プロンプト等で別の絶対パスを指定した場合はそちらへ保存されます（`--allowed-output-root` 未指定時）。
- `--output-dir <path>`: 出力先未指定・相対パス時の既定出力先フォルダを変更します。
- `--allowed-output-root <path>`: ファイル書き込みを許可するルートディレクトリを制限します（環境変数 `PHYSSE_ALLOWED_OUTPUT_ROOT`、または既定出力先配下のみに制限する `PHYSSE_STRICT_OUTPUT_ROOT=1` でも指定可能）。
- `--presets-dir <path>`: 任意の外部プリセットフォルダを読み込みます（環境変数 `PHYSSE_PRESETS_DIR` でも指定可能。未指定時は内蔵プリセットを使用）。

## Unity への導入 / Unity Package Manager (UPM)

`src/PhysSE.Core` には `package.json`、`noEngineReferences: true` の `PhysSE.Core.asmdef`、各種 `.meta`、および `LICENSE` が同梱されています。

1. Unity Editor で **Window > Package Manager** を開きます。
2. 左上の **`+` > Add package from git URL...** を選択し、以下の URL を入力します（バージョン固定する場合は末尾に `#v0.5.0` 等を付与）：

```text
https://github.com/gureno-n/PhysSE_Core.git?path=src/PhysSE.Core
```

3. 必要に応じて、利用側の `.asmdef` の **Assembly Definition References** に `PhysSE.Core` を追加します。
4. Git 未導入環境では、Releases の `PhysSE.Core-upm-*.zip` を展開し **Add package from disk...** から `package.json` を選択してください。

## リポジトリ構成 / Repository Layout

```text
PhysSE_Core/
├── .github/workflows/      # CI ビルド & タグ連動バイナリ自動リリース
├── docs/
│   └── physse-core-architecture.html  # 全体アーキテクチャ仕様 (v5 / HTML)
├── src/
│   ├── PhysSE.Core/        # Pure C# 物理音響エンジン (netstandard2.1 + net10.0 / UPM対応)
│   └── PhysSE.McpServer/   # .NET 10 スタンドアロン MCP stdio サーバー
├── tools/                  # 回帰ベンチマークハーネス (bench_loop.py / benchmark_suite.json)
├── PhysSE.sln
├── README.md
└── LICENSE
```

## License

MIT License (`LICENSE` を参照)

レビュー対策ブランチの追加仕様・検証方法は [レビュー対応ノート](docs/review-follow-up-20261214.md) を参照してください。
