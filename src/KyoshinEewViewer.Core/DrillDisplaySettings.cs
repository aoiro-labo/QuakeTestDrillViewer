namespace KyoshinEewViewer.Core;

/// <summary>
/// 訓練表示まわりの表示設定。設定画面の「電文内の訓練表記を無視する」と連動する。
/// 有効時は電文内の訓練・試験表記を通常の情報として表示する。
/// 画面全体の「実際の情報ではありません」オーバーレイはこの設定では消えない。
/// </summary>
public static class DrillDisplaySettings
{
	public static bool IgnoreTrainingNotation { get; set; }
}
