## このアプリについて

Quake Test Drill Viewer from KEVi（QTDV）は、KyoshinEewViewer for ingen をもとにした非公式の訓練・検証用派生です。ローカルの模擬接続で疑似電文（訓練電文のみ）を受け取り、実サービスへは接続しません。実際の地震監視には本家を利用してください。

- 派生元: [KyoshinEewViewer for ingen](https://github.com/ingen084/KyoshinEewViewerIngen)
- この派生のリポジトリ: [aoiro-labo/KyoshinEewViewerIngen](https://github.com/aoiro-labo/KyoshinEewViewerIngen)
- ライセンス: MIT License（詳細はライセンス画面にあります）
- 配布する場合は本家の [fork-policy.md](https://github.com/ingen084/KyoshinEewViewerIngen/blob/develop/fork-policy.md) に従ってください

## 揺れの到達予想円について

JMA2001走時表を線形補間で表示しています。  
走時表の都合上、予想円の半径が2000km以上になる場合表示されなくなります。

## データの受け取り方

表示する地震・津波・緊急地震速報の電文と観測点の値は、すべてローカルの模擬接続から受け取ります。経路は DM-D.S.S、防災情報XML、強震モニタ観測点、電文の更新・履歴を模したもので、訓練電文（Status=訓練）以外は受け付けません。接続先と経路ごとの有効・無効は設定の模擬接続で変更できます。

## 著作権情報

- 地図データ: 気象庁/国土数値情報 行政区域(日本)/Natural Earth(日本以外)
- 観測点･観測情報: 防災科学技術研究所(NIED)
- 地震情報･雨雲レーダー等防災情報: 気象庁

## 謝辞

[こんぽ](https://twitter.com/compo031)様 (制作にあたってのノウハウなど)  
[M-nohira](https://github.com/M-nohira)様 (距離と中心座標から円を描画するアルゴリズムの提供)  
[JQuake(フランソワ)](https://jquake.net/)様 ([多項式補間を使用して強震モニタ画像から数値データを決定する](https://qiita.com/NoneType1/items/a4d2cf932e20b56ca444))  
[Fuku1213](https://twitter.com/fuku121303)様 (Quarog カラーテーマ)
