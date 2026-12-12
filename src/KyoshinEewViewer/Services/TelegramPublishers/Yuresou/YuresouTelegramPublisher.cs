using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using System.Text.Json;

namespace KyoshinEewViewer.Services.TelegramPublishers.Yuresou;

/// <summary>
/// 揺想 Yuresou の訓練報API（127.0.0.1:8765）のSSEを受ける検証用Publisher。
/// 環境変数 YURESOU_TRAINING=1 のときだけ有効。Status=訓練 の電文以外は破棄する。
/// </summary>
public class YuresouTelegramPublisher(ILogger<YuresouTelegramPublisher> logger) : TelegramPublisher
{
	private ILogger Logger { get; } = logger;
	private CancellationTokenSource? Cts { get; set; }
	private static bool Enabled =>
		Environment.GetEnvironmentVariable("YURESOU_TRAINING") == "1";
	private static string BaseUrl =>
		Environment.GetEnvironmentVariable("YURESOU_TRAINING_API") ?? "http://127.0.0.1:8765";

	public override Task InitializeAsync() => Task.CompletedTask;

	public override Task<InformationCategory[]> GetSupportedCategoriesAsync()
		=> Task.FromResult(Enabled
			? new[]
			{
				InformationCategory.Earthquake,
				InformationCategory.EewForecast,
				InformationCategory.EewWarning,
				InformationCategory.Tsunami,
			}
			: Array.Empty<InformationCategory>());

	public override void Start(InformationCategory[] categories)
	{
		if (!Enabled || Cts != null)
			return;
		Cts = new CancellationTokenSource();
		_ = Task.Run(() => SubscribeAsync(Cts.Token));
		_ = Task.Run(() => FetchHistoryAsync(categories, Cts.Token));
	}

	// 履歴を返さないと受信側が「読み込み中/取得中」のままになるため、
	// 再生到達済み電文をカテゴリ別に履歴として渡す（無ければ空配列）
	private async Task FetchHistoryAsync(InformationCategory[] categories, CancellationToken token)
	{
		for (var attempt = 0; attempt < 12 && !token.IsCancellationRequested; attempt++)
		{
			try
			{
				using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
				var json = await client.GetStringAsync($"{BaseUrl}/history.json", token);
				using var doc = JsonDocument.Parse(json);
				var byCategory = categories.ToDictionary(c => c, _ => new List<Telegram>());
				foreach (var el in doc.RootElement.EnumerateArray())
				{
					var xml = el.GetProperty("xml").GetString() ?? "";
					if (!xml.Contains("<Status>訓練</Status>"))
						continue;
					var category = Categorize(xml);
					if (!byCategory.TryGetValue(category, out var list))
						continue;
					var m = System.Text.RegularExpressions.Regex.Match(xml, "<Title>([^<]+)</Title>");
					var title = m.Success ? m.Groups[1].Value : "訓練電文（Yuresou）";
					list.Add(new YuresouTelegram($"yuresou-history-{list.Count}-{title}", title, xml));
				}
				foreach (var (category, list) in byCategory)
					OnHistoryTelegramArrived("揺想 Yuresou（疑似電文）", category, list.ToArray());
				return;
			}
			catch (OperationCanceledException) { return; }
			catch (Exception ex)
			{
				Logger.LogWarning(ex, "Yuresou訓練報API履歴取得失敗。5秒後に再試行します");
				try { await Task.Delay(5000, token); }
				catch (OperationCanceledException) { return; }
			}
		}
		// 取得できなくても空履歴で初期化を完了させる
		foreach (var category in categories)
			OnHistoryTelegramArrived("揺想 Yuresou（疑似電文）", category, []);
	}

	// 予報電文の本文にも警戒区域の区分名「緊急地震速報（警報）」が含まれるため、
	// Control/Title（最初のTitle要素）で判定し、予報を先に見る
	private static InformationCategory Categorize(string xml)
	{
		var m = System.Text.RegularExpressions.Regex.Match(xml, "<Title>([^<]+)</Title>");
		var title = m.Success ? m.Groups[1].Value : "";
		return title.Contains("地震動予報") || title == "緊急地震速報（予報）" ? InformationCategory.EewForecast :
		title == "緊急地震速報（警報）" ? InformationCategory.EewWarning :
		xml.Contains("VTSE41") || xml.Contains("VTSE51") || title.Contains("津波") ? InformationCategory.Tsunami :
		InformationCategory.Earthquake;
	}

	/// <summary>表示リセット後に模擬側の履歴を再取得して表示を戻す</summary>
	public void RefreshHistory(InformationCategory[] categories)
	{
		if (!Enabled || Cts == null)
			return;
		_ = Task.Run(() => FetchHistoryAsync(categories, Cts.Token));
	}

	public override void Stop(InformationCategory[] categories)
	{
		Cts?.Cancel();
		Cts = null;
	}

	private async Task SubscribeAsync(CancellationToken token)
	{
		using var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
		while (!token.IsCancellationRequested)
		{
			try
			{
				Logger.LogInformation("Yuresou訓練報APIへ接続します: {Url}/events", BaseUrl);
				using var response = await client.GetAsync(
					$"{BaseUrl}/events", HttpCompletionOption.ResponseHeadersRead, token);
				response.EnsureSuccessStatusCode();
				using var reader = new StreamReader(
					await response.Content.ReadAsStreamAsync(token), Encoding.UTF8);
				var data = new StringBuilder();
				while (!token.IsCancellationRequested)
				{
					var line = await reader.ReadLineAsync(token);
					if (line == null)
						break;
					if (line.Length == 0)
					{
						if (data.Length > 0)
							Dispatch(data.ToString());
						data.Clear();
					}
					else if (line.StartsWith("data:"))
						data.AppendLine(line[5..].TrimStart());
				}
			}
			catch (OperationCanceledException) { return; }
			catch (Exception ex)
			{
				Logger.LogWarning(ex, "Yuresou訓練報API接続失敗。5秒後に再接続します");
				try { await Task.Delay(5000, token); }
				catch (OperationCanceledException) { return; }
			}
		}
	}

	private void Dispatch(string xml)
	{
		// 訓練電文以外は受け付けない（実運用との混同防止）
		if (!xml.Contains("<Status>訓練</Status>"))
		{
			Logger.LogWarning("訓練以外の電文を破棄しました");
			return;
		}
		var category = Categorize(xml);
		var key = $"yuresou-{DateTime.Now:yyyyMMddHHmmssfff}";
		// Telegram.Title は Control/Title と一致させる（受信側の種別判定に使われる）
		var m = System.Text.RegularExpressions.Regex.Match(xml, "<Title>([^<]+)</Title>");
		var title = m.Success ? m.Groups[1].Value : "訓練電文（Yuresou）";
		OnTelegramArrived(category, new YuresouTelegram(key, title, xml));
	}

	private class YuresouTelegram(string key, string title, string xml)
		: Telegram(key, title, key, DateTime.Now)
	{
		public override Task<Stream> GetBodyAsync()
			=> Task.FromResult<Stream>(new MemoryStream(Encoding.UTF8.GetBytes(xml)));
		public override void Cleanup() { }
	}
}
