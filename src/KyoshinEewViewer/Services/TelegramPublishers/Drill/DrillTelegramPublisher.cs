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

namespace KyoshinEewViewer.Services.TelegramPublishers.Drill;

/// <summary>
/// 疑似電文の模擬配信API（127.0.0.1:8765）のSSEを受ける検証用Publisher。
/// 訓練専用のため常時有効。Status=訓練 の電文以外は破棄する。
/// </summary>
public class DrillTelegramPublisher(ILogger<DrillTelegramPublisher> logger, KyoshinEewViewer.Core.Models.KyoshinEewViewerConfiguration config) : TelegramPublisher
{
	private ILogger Logger { get; } = logger;
	private CancellationTokenSource? Cts { get; set; }
	private bool Enabled =>
		true && config.Drill.EnableSseHistory;
	private string BaseUrl => config.Drill.SseHistoryBaseUrl;

	private CancellationTokenSource? TimeCts { get; set; }

	public override Task InitializeAsync()
	{
		// 時刻同期はカテゴリ割当（経路優先順位）に依存させない。
		// DM-D.S.S等が割当経路になるとこのPublisherのStartが呼ばれず、
		// /time.jsonポーリングが止まって観測点ストリーム時刻（配信遅延分古い）
		// へ落ち、表示時刻が数秒遅れるため、初期化時に常時開始する。
		if (TimeCts == null)
		{
			TimeCts = new CancellationTokenSource();
			_ = Task.Run(() => PollScenarioTimeAsync(TimeCts.Token));
		}
		return Task.CompletedTask;
	}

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
					var title = ExtractTitle(xml);
					list.Add(new DrillTelegram(TelegramKey(xml, title), title, xml));
				}
				foreach (var (category, list) in byCategory)
					OnHistoryTelegramArrived("防災情報XML", category, list.ToArray());
				return;
			}
			catch (OperationCanceledException) { return; }
			catch (Exception ex)
			{
				Logger.LogWarning(ex, "模擬接続API履歴取得失敗。5秒後に再試行します");
				try { await Task.Delay(5000, token); }
				catch (OperationCanceledException) { return; }
			}
		}
		// 取得できなくても空履歴で初期化を完了させる
		foreach (var category in categories)
			OnHistoryTelegramArrived("防災情報XML", category, []);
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
	public override void RefreshHistory(InformationCategory[] categories)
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

	// カスタムデータとしてシナリオ時刻を受け取る口。
	// 模擬接続先が GET /time.json で {"time": "yyyy-MM-dd HH:mm:ss"} を返す場合に同期する
	private async Task PollScenarioTimeAsync(CancellationToken token)
	{
		using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
		while (!token.IsCancellationRequested)
		{
			try
			{
				var json = await client.GetStringAsync($"{BaseUrl}/time.json", token);
				using var doc = JsonDocument.Parse(json);
				if (doc.RootElement.TryGetProperty("time", out var el)
					&& DateTime.TryParse(el.GetString(), out var scenarioTime))
				{
					// rate: 再生速度（等速=1、一時停止・シーク凍結=0）。無い模擬接続先は等速扱い
					var rate = doc.RootElement.TryGetProperty("rate", out var rateEl)
						&& rateEl.TryGetDouble(out var r) ? r : 1.0;
					TimerService.ReportScenarioTime(scenarioTime, authoritative: true, rate);
				}
			}
			catch (OperationCanceledException) { return; }
			catch { /* 時刻を返さない模擬接続先では観測点ストリームの時刻を使う */ }
			try { await Task.Delay(500, token); }
			catch (OperationCanceledException) { return; }
		}
	}

	private async Task SubscribeAsync(CancellationToken token)
	{
		using var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
		while (!token.IsCancellationRequested)
		{
			try
			{
				Logger.LogInformation("模擬接続APIへ接続します: {Url}/events", BaseUrl);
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
				Logger.LogWarning(ex, "模擬接続API接続失敗。5秒後に再接続します");
				try { await Task.Delay(5000, token); }
				catch (OperationCanceledException) { return; }
			}
		}
	}

	private void Dispatch(string xml)
	{
		if (!Enabled)
			return;
		// 訓練電文以外は受け付けない（実運用との混同防止）
		if (!xml.Contains("<Status>訓練</Status>"))
		{
			Logger.LogWarning("訓練以外の電文を破棄しました");
			return;
		}
		var category = Categorize(xml);
		// Telegram.Title は Control/Title と一致させる（受信側の種別判定に使われる）
		var title = ExtractTitle(xml);
		OnTelegramArrived(category, new DrillTelegram(TelegramKey(xml, title), title, xml));
	}

	// Telegram.Title は Control/Title（最初のTitle要素）と一致させる
	private static string ExtractTitle(string xml)
	{
		var m = System.Text.RegularExpressions.Regex.Match(xml, "<Title>([^<]+)</Title>");
		return m.Success ? m.Groups[1].Value : "震源・震度に関する情報";
	}

	// 同じ電文が履歴とSSEの両方から届いても重複処理しないよう、
	// イベントID・電文名・報番・発表時刻から安定したキーを作る
	private static string TelegramKey(string xml, string title)
	{
		static string Extract(string xml, string tag)
		{
			var m = System.Text.RegularExpressions.Regex.Match(xml, $"<{tag}>([^<]+)</{tag}>");
			return m.Success ? m.Groups[1].Value : "";
		}
		return $"drill-{Extract(xml, "EventID")}-{title}-{Extract(xml, "Serial")}-{Extract(xml, "ReportDateTime")}";
	}

	// 発表時刻（ReportDateTime）を到着時刻として保持し、履歴の並び替えで
	// 震度速報が震源・震度に関する情報より後にならないようにする
	private static DateTime ReportTime(string xml)
	{
		var m = System.Text.RegularExpressions.Regex.Match(xml, "<ReportDateTime>([^<]+)</ReportDateTime>");
		return m.Success && DateTimeOffset.TryParse(m.Groups[1].Value, out var t) ? t.DateTime : DateTime.Now;
	}

	private class DrillTelegram(string key, string title, string xml)
		: Telegram(key, title, key, ReportTime(xml))
	{
		public override Task<Stream> GetBodyAsync()
			=> Task.FromResult<Stream>(new MemoryStream(Encoding.UTF8.GetBytes(xml)));
		public override void Cleanup() { }
	}
}
