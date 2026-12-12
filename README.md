# Quake Test Drill Viewer from KEVi

> [!WARNING]
> 本リポジトリは本家 KyoshinEewViewer for ingen をもとにした非公式の訓練・検証用派生です。訓練専用で、ローカルの模擬接続で疑似電文（訓練電文のみ）を受信します。実サービスへは接続しません。

### 注意事項

- 実地震の監視: 本派生は訓練・検証用です。実際の地震監視には本家を利用してください。
- 再配布: 配布する場合は本家のfork-policy.md（名称やアイコンを本家と区別できるようにすること等）に従ってください。

## 関連ソフト・資料

- [Yuresou](https://github.com/aoiro-labo/Yuresou)
  疑似電文を作って模擬配信するシナリオ作成ソフトです。QTDVの模擬接続先として使えます。
- [Quake Test Drill Peer from P2PQuake（QTDP）](https://github.com/aoiro-labo/QuakeTestDrillPeer)
  P2P地震情報をもとにした訓練専用の派生です。
- [模擬接続の飛ばし方](docs/mock-connection.md)
  Yuresouを使わずに模擬配信を用意する場合の接続先・形式・訓練標記と、電文リファレンスへのリンク集です。

<p align="center">
<img src="kevi_icon.png" width="128">
</p>

![downloads-latest](https://img.shields.io/github/downloads/aoiro-labo/QuakeTestDrillViewer/latest/total)
![downloads-pre](https://img.shields.io/github/downloads-pre/aoiro-labo/QuakeTestDrillViewer/latest/total)
![downloads-total](https://img.shields.io/github/downloads/aoiro-labo/QuakeTestDrillViewer/total)

## 概要

Quake Test Drill Viewer from KEVi（QTDV）は、KyoshinEewViewer for ingen をもとにした非公式の訓練・検証専用の派生です。強震ネットワークの観測データや気象庁からの緊急地震速報・地震情報を統合し、包括的な地震監視システムを提供します。

### 主な機能

- **リアルタイム地震監視**: 強震モニタと緊急地震速報の表示
- **マルチデータソース対応**: 気象庁XML、DM-D.S.S、強震ネットワークなど複数の情報源を統合
- **地理情報可視化**: 高精度な地図投影による震源・震度分布・津波情報の表示
- **災害危機管理通報**: QZSS（準天頂衛星）による災害・危機管理通報の受信と表示
- **ワークフローシステム**: カスタマイズ可能な自動応答・通知システム
- **音声アラート**: VoiceVoxとの連携による音声通知機能
- **クロスプラットフォーム**: Windows、Linux、macOS対応

![アプリケーション画面](https://github.com/ingen084/KyoshinEewViewerIngen/assets/5910959/4c35a365-fa94-46e5-b84f-9d73a946e2cb)

## システム要件

### 動作環境
- **Windows**: Windows 10 1809以降 (x64/ARM64)
- **Linux** (x64/ARM64)
- **macOS** (x64/ARM64)

### 開発環境
- **.NET SDK**: 9.0以降
- **IDE**: Visual Studio 2022 / Visual Studio Code / JetBrains Rider
- **Git**: サブモジュール対応

## インストール・使用方法

### リリース版のダウンロード
[GitHub Releases](https://github.com/aoiro-labo/QuakeTestDrillViewer/releases)から最新版をダウンロードしてください。

### 自動更新機能

**v0.20以降**、アプリケーション本体に自動更新機能が組み込まれています：

- **Windows/Linux**: アプリ内の「更新を適用する」ボタンで自動更新
- **macOS**: アプリ内の「更新を適用する」ボタンで自動更新（書き込み権限がない場所では手動更新が必要です）

**v0.19以前からの更新**：既存のアップデータ（`KyoshinEewViewer.Updater`）を使用してv0.20へ更新できます。v0.20以降は自己更新機能を使用します。

### 開発環境のセットアップ

```bash
# リポジトリのクローン（サブモジュール含む）
git clone --recursive https://github.com/aoiro-labo/QuakeTestDrillViewer.git
cd KyoshinEewViewerIngen

# サブモジュールの初期化（既存リポジトリの場合）
git submodule update --init --recursive

# 依存関係の復元
dotnet restore

# アプリケーションの実行
dotnet run --project src/KyoshinEewViewer.Desktop/KyoshinEewViewer.Desktop.csproj
```

## ビルド方法

### 開発・デバッグ

```bash
# 開発モードでの実行
dotnet run --project src/KyoshinEewViewer.Desktop/KyoshinEewViewer.Desktop.csproj

# ホットリロード対応の監視実行
dotnet watch run --project src/KyoshinEewViewer/KyoshinEewViewer.csproj

# 全プロジェクトのビルド
dotnet build
```

### 本番用ビルド

```bash
# Windows x64向けシングルファイル配布
dotnet publish src/KyoshinEewViewer.Desktop/KyoshinEewViewer.Desktop.csproj \
  -c Release \
  -r win-x64 \
  -o publish/win-x64 \
  -p:PublishSingleFile=true \
  --self-contained true

# Linux x64向け
dotnet publish src/KyoshinEewViewer.Desktop/KyoshinEewViewer.Desktop.csproj \
  -c Release \
  -r linux-x64 \
  -o publish/linux-x64 \
  -p:PublishSingleFile=true \
  --self-contained true

# macOS向け
dotnet publish src/KyoshinEewViewer.Desktop/KyoshinEewViewer.Desktop.csproj \
  -c Release \
  -r osx-x64 \
  -o publish/osx-x64 \
  -p:PublishSingleFile=true \
  --self-contained true
```

### テスト実行

```bash
# 全テストの実行
dotnet test

# 特定プロジェクトのテスト
dotnet test tests/KyoshinEewViewer.JmaXmlParser.Tests/
dotnet test tests/KyoshinEewViewer.DCReportParser.Tests/
```

## クレジット・謝辞

### スペシャルサンクス（敬称略）
- **[こんぽ](https://twitter.com/compo031)**: ソフトウェア名称使用許可・開発ノウハウ提供
- **[M-nohira](https://github.com/M-nohira)**: 地理計算アルゴリズム（円描画処理）
- **[JQuake](https://jquake.net/)**: [強震モニタ画像解析手法](https://qiita.com/NoneType1/items/a4d2cf932e20b56ca444)
- **Douglas Peucker Algorithm**: [ライン簡略化アルゴリズム](https://www.codeproject.com/Articles/18936/A-C-Implementation-of-Douglas-Peucker-Line-Appro)

### データ・リソース提供
- **[気象庁](https://www.jma.go.jp/)**: [予報区等GISデータ](https://www.data.jma.go.jp/developer/gis.html)・[JMA2001走時表](https://www.data.jma.go.jp/svd/eqev/data/bulletin/catalog/appendix/trtime/trt_j.html)
- **[Natural Earth](https://www.naturalearthdata.com/)**: 世界地理データ
- **FontAwesome**: フリーアイコンセット
- **Noto Sans JP**: フォントファミリー
- **[Avalonia.ThemeManager](https://github.com/wieslawsoltes/Avalonia.ThemeManager)**: テーマ管理機能ベース

### ライセンス

このプロジェクトは [MIT License](LICENSE) の下で配布されています。

改変したものを配布する場合や、名称・アイコンを利用する場合は、[派生物の配布と名称・アイコンの利用](fork-policy.md)を確認してください。

---

## リンク

- **本家リポジトリ**: https://github.com/ingen084/KyoshinEewViewerIngen
- **この派生のリポジトリ**: https://github.com/aoiro-labo/QuakeTestDrillViewer
- **リリース版ダウンロード**: https://github.com/aoiro-labo/QuakeTestDrillViewer/releases
- **イシュー報告**: https://github.com/aoiro-labo/QuakeTestDrillViewer/issues
- **行動規範**: [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md)
- **開発ドキュメント**: [CLAUDE.md](CLAUDE.md)
