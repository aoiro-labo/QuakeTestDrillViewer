# 模擬接続の飛ばし方（QTDV）

QTDVは訓練専用です。実サービスへは接続せず、設定「模擬接続」で指定した
接続先（既定 `127.0.0.1:8765`）だけを受信します。接続先はループバック／
プライベートアドレスのみ有効で、それ以外を指定すると `127.0.0.1` に寄せます。
Yuresouを使わない場合も、同じ形式で配信するサーバーを用意すれば受信できます。

## 経路と形式

経路ごとに接続先を分けることもできます。共通の接続先を使う場合は、
以下のパスを1つのHTTPサーバーで配信してください。

| 経路 | パス | 形式 |
| --- | --- | --- |
| 電文更新・履歴 | `GET /events`、`GET /history.json` | SSE／JSON。電文XMLを含みます |
| DM-D.S.S | `GET /dmdata/v2/contract`、`POST /dmdata/v2/socket`、`GET /dmdata/v2/telegram`、`WS /dmdata/ws` | DM-D.S.S API v2形式。認証はダミーで構いません |
| 防災情報XML | `GET /jmaxml/feed/eqvol.xml`、`GET /jmaxml/feed/extra.xml` | Atomフィード。entryのlink先に電文XMLを置きます |
| AXIS | `GET /axis/api/server/list/`、`WS /axis/socket` | サーバー一覧JSONとWebSocket。接続直後に `hello`、pingの `hb` に `hb` で応答します |
| 強震モニタ／長周期地震動モニタ | `GET /stations.json` | 観測点のリアルタイム震度と長周期階級相当値を1秒間隔で返します |
| 雨雲レーダー | `GET /bosai/jmatile/` 配下 | 気象庁jmatile形式の時刻一覧とタイルPNGです |
| 表示時刻 | `GET /time.json` | `{"time": "2026-12-13T02:00:00+09:00"}` 形式です |
| 災危通報 | TCP（既定ポートは設定で指定） | DCレポートのフレームを4秒間隔で送ります |

電文は気象庁防災情報XML形式です。DM-D.S.S経由では電文XMLをbase64で
`body` に入れ、区分は `telegram.earthquake`、`telegram.weather`、
`eew.forecast`、`eew.warning` を使います。AXIS経由では `channel: "eew"` の
JSONで、震源・予測震度・報番などを含めます。

## 訓練標記

疑似電文には必ず訓練標記を付けてください。

- 電文XMLは `Control/Status` を `訓練` にし、本文の前後に
  「＊＊＊これは訓練です＊＊＊」を入れます。
- AXIS形式では `Flag.is_training` を `true` にします。
- 災危通報では訓練・試験区分を使います。
- 訓練標記のない電文は実際の電文と取り違えるおそれがあります。
  QTDV側の画面表示（ウォーターマーク）は消せませんが、配信側でも
  標記を外さないでください。

## 参考資料

- [気象庁防災情報XMLフォーマット情報提供ページ](http://xml.kishou.go.jp/)
  電文の仕様書とコード表があります。
- [Project DM-D.S.S](https://dmdata.jp/)
  APIのドキュメントとリファレンスがあります。
- [AXIS](https://axis.prioris.jp/)
  緊急地震速報などの配信サービスの案内があります。
- [強震モニタ](https://www.kyoshin.bosai.go.jp/kyoshin/)
  観測点表示の本家です。
- [長周期地震動モニタ](https://www.lmoniexp.bosai.go.jp/)
  長周期地震動階級の表示の本家です。
- [みちびき 災害・危機管理通報サービス](https://qzss.go.jp/overview/services/sv08_dc-report.html)
  災危通報の概要と仕様への案内があります。
- [Yuresou](https://github.com/aoiro-labo/Yuresou)
  上記の模擬配信をまとめて行うシナリオ作成ソフトです。
