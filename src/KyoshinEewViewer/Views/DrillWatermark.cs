using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using System;
using System.Globalization;

namespace KyoshinEewViewer.Views;

/// <summary>
/// 訓練専用派生であることを常時示すウォーターマーク。
/// 訓練標記のないデータが表示されても実情報と誤認しないよう、斜めタイルで薄く重ねる。
/// 設定では消せない。操作を妨げないようヒットテスト対象外。
/// </summary>
public class DrillWatermark : Control
{
	private const string Text = "実際の情報ではありません";
	// 白文字の不透明度。暗い地図・明るい画面のどちらでも読めるよう影と併用する。
	private const double TextOpacity = 0.13;
	private const double ShadowOpacity = 0.10;
	private const double FontSize = 30;
	private const double TileWidth = 460;
	private const double TileHeight = 200;
	private const double AngleDegrees = -24;

	public DrillWatermark()
	{
		IsHitTestVisible = false;
	}

	public override void Render(DrawingContext context)
	{
		base.Render(context);
		if (Bounds.Width <= 0 || Bounds.Height <= 0)
			return;

		var typeface = new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.Bold);
		var shadowBrush = new SolidColorBrush(Colors.Black, ShadowOpacity);
		var textBrush = new SolidColorBrush(Colors.White, TextOpacity);
		var shadow = new FormattedText(Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
			typeface, FontSize, shadowBrush);
		var foreground = new FormattedText(Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
			typeface, FontSize, textBrush);

		// 回転しても四隅まで覆えるよう対角線分だけ広げてタイル配置する
		var diagonal = Math.Sqrt(Bounds.Width * Bounds.Width + Bounds.Height * Bounds.Height);
		using (context.PushTransform(Matrix.CreateTranslation(Bounds.Width / 2, Bounds.Height / 2)
			* Matrix.CreateRotation(AngleDegrees * Math.PI / 180)))
		{
			var row = 0;
			for (var y = -diagonal / 2; y < diagonal / 2; y += TileHeight, row++)
			{
				// 段ごとに半タイルずらして格子感を弱める
				var offset = row % 2 == 0 ? 0 : TileWidth / 2;
				for (var x = -diagonal / 2 - TileWidth; x < diagonal / 2; x += TileWidth)
				{
					context.DrawText(shadow, new Point(x + offset + 1.5, y + 1.5));
					context.DrawText(foreground, new Point(x + offset, y));
				}
			}
		}
	}
}
