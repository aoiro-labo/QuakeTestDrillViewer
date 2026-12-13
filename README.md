# Quake Test Drill Viewer from KEVi

> [!WARNING]
> 本リポジトリは KyoshinEewViewer for ingen をもとにした非公式の訓練・検証専用派生です。ローカルの模擬接続で疑似電文（訓練電文のみ）を受信し、実サービスへは接続しません。

略称は QTDV です。実際の地震監視には本家を利用してください。

## 位置づけと見解

本ソフトは既存ソフトをもとにした訓練・検証用の派生です。実データの配信をめぐる事情には関与しません。

画面に表示される地震・津波・緊急地震速報などの情報は、すべてシミュレーションで作ったもので、本物の観測や発表ではありません。本ソフトは実サービスへ接続せず、実際の観測データから予報や警報を作ることもありません。気象業務法や各サービスの規約に触れないよう、この前提で作られています。

画面には「実際の情報ではありません」の表示が常に重なります。この表示は設定で消すことができません。電文内の訓練表記を無視する設定を有効にした場合も、この表示だけは残ります。

上記は開発者の見解であり、法解釈の正しさを保証するものではありません。

## 概要

本家の見た目と操作感のまま、接続先だけを模擬接続先に替えた訓練専用版です。緊急地震速報、地震・津波情報、強震モニタ観測点、長周期地震動モニタ、雨雲レーダー、災害・危機管理通報の表示を、模擬配信で検証できます。表示される情報はすべて訓練用で、実際の地震・津波・緊急地震速報ではありません。

- 受信先は設定「模擬接続」の接続先（既定 `127.0.0.1:8765`）だけです。接続先は模擬配信を出す側（Yuresouなど）を指します。経路ごとにホスト・ポートを変えることもできます。ホストはループバック／プライベートアドレスのみ有効です。
- アカウント連携、自動更新、クラッシュ送信は無効です。
- 表示時刻は模擬接続のシナリオ時刻に同期できます。手動設定もできます。

## 通信仕様

模擬接続先が用意する経路は次のとおりです。詳細は[模擬接続の仕様と飛ばし方](docs/mock-connection.md)にあります。

- 防災情報XML（フィードと電文履歴）
- DM-D.S.S（模擬認証・契約・WebSocket配信）
- AXIS（サーバー一覧とWebSocket、緊急地震速報チャンネル）
- 強震モニタ観測点・長周期地震動モニタ（観測点ストリーム）
- 雨雲レーダー（タイル配信）
- 災害・危機管理通報（DCレポートのTCP配信）
- シナリオ時刻（`/time.json` と観測点ストリームの時刻）

電文は訓練表記（`Control/Status=訓練`）付きのものだけを表示します。取得元の表示はシミュレートしている経路名（DM-D.S.S、AXIS、防災情報XMLなど）で出ます。

## 関連ソフト・資料

- [Yuresou](https://github.com/aoiro-labo/Yuresou)
  疑似電文を作って模擬配信するシナリオ作成ソフトです。QTDVの模擬接続先として使えます。
- [Quake Test Drill Peer from P2PQuake（QTDP）](https://github.com/aoiro-labo/QuakeTestDrillPeer)
  P2P地震情報をもとにした訓練専用の派生です。
- [模擬接続の仕様と飛ばし方](https://github.com/aoiro-labo/QuakeTestDrillViewer/blob/drill-only/docs/mock-connection.md)
  Yuresouを使わずに模擬配信を用意する場合の接続先・形式・訓練標記と、電文リファレンスへのリンク集です。

## ビルド

.NET 11 SDK が必要です（デスクトップ版のターゲットは `net11.0-windows10.0.19041.0`）。

```powershell
git clone --recursive https://github.com/aoiro-labo/QuakeTestDrillViewer.git
cd QuakeTestDrillViewer
git checkout drill-only
dotnet publish src/KyoshinEewViewer.Desktop/KyoshinEewViewer.Desktop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish/win-x64
```

生成される実行ファイルは `QTDV.exe` です。本家と同時に起動できます。

## ライセンス

派生元は [KyoshinEewViewer for ingen](https://github.com/ingen084/KyoshinEewViewerIngen) です。MITライセンスで、著作権表示とライセンス文は `LICENSE` に保持しています。改変したものを配布する場合は[派生物の配布と名称・アイコンの利用](fork-policy.md)を確認してください。
