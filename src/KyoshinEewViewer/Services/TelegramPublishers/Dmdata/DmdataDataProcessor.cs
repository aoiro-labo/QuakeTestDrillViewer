using DmdataSharp.Exceptions;
using DmdataSharp.Interfaces;
using DmdataSharp.WebSocketMessages.V2;
using KyoshinEewViewer.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;

namespace KyoshinEewViewer.Services.TelegramPublishers.Dmdata;

/// <summary>
/// Dmdataからのデータ取得と処理を担当する
/// </summary>
public class DmdataDataProcessor
{
	private ILogger Logger { get; }
	private InformationCacheService CacheService { get; }
	private IDmdataV2ApiClient? ApiClient { get; set; }

	// 受信済み電文リストの上限
	private const int MaxReceivedTelegramsCount = 1000;

	// カテゴリからタイプ郡へのマップ
	private static readonly Dictionary<InformationCategory, string[]> TypeMap = new()
	{
		{
			InformationCategory.Earthquake,
			[
				"VXSE51",
				"VXSE52",
				"VXSE53",
				"VXSE61",
				"VXSE62",
			]
		},
		{
			InformationCategory.EewForecast,
			[
				"VXSE42",
				"VXSE45",
			]
		},
		{ InformationCategory.EewWarning, [ "VXSE43" ] },
		{
			InformationCategory.Tsunami,
			[
				"VTSE41",
				"VTSE51",
				"VTSE52",
			]
		},
		{
			InformationCategory.Typhoon,
			[
				"VPTW60",
				"VPTW61",
				"VPTW62",
				"VPTW63",
				"VPTW64",
				"VPTW65",
			]
		}
	};

	// xmlReport が無い配信でも電文種別から表示名を決められるようにする
	private static readonly Dictionary<string, string> TitleMap = new()
	{
		{ "VXSE42", "緊急地震速報（予報）" },
		{ "VXSE43", "緊急地震速報（警報）" },
		{ "VXSE45", "緊急地震速報（地震動予報）" },
		{ "VXSE51", "震度速報" },
		{ "VXSE52", "震源に関する情報" },
		{ "VXSE53", "震源・震度に関する情報" },
		{ "VXSE61", "顕著な地震の震源要素更新のお知らせ" },
		{ "VXSE62", "長周期地震動に関する観測情報" },
		{ "VTSE41", "津波警報・注意報・予報" },
		{ "VTSE51", "津波情報" },
		{ "VTSE52", "沖合の津波観測に関する情報" },
	};

	private string? CursorToken { get; set; }
	private List<string> ReceivedTelegrams { get; } = [];
	private Dictionary<string, string> TelegramUrls { get; } = [];
	private static readonly HttpClient HttpClient = new();

	public DmdataDataProcessor(ILogger<DmdataDataProcessor> logger, InformationCacheService cacheService)
	{
		Logger = logger;
		CacheService = cacheService;
	}

	/// <summary>
	/// APIクライアントを設定する
	/// </summary>
	public void SetApiClient(IDmdataV2ApiClient? apiClient)
	{
		ApiClient = apiClient;
	}

	/// <summary>
	/// カーソルトークンと受信済み電文リストをリセットする
	/// </summary>
	public void ResetState()
	{
		CursorToken = null;
		ReceivedTelegrams.Clear();
	}

	/// <summary>
	/// WebSocketから受信したデータを処理する
	/// </summary>
	/// <returns>処理された電文情報(カテゴリ、電文オブジェクト)</returns>
	public async Task<(InformationCategory category, object telegram)?> ProcessWebSocketDataAsync(DataWebSocketMessage? e)
	{
		if (e is null)
		{
			Logger.LogError("WebSocketデータがnullです");
			return null;
		}

#if DEBUG
		var sb = new System.Text.StringBuilder();
		foreach (var p in e.Passing)
			sb.Append($" {p.Name}:{p.Time:ss.fff}");
		Logger.LogDebug("{Type}{Sb}", e.Head.Type, sb);
#endif

		if (!TypeMap.Any(c => c.Value.Contains(e.Head.Type)))
			return null;
		var category = TypeMap.First(c => c.Value.Contains(e.Head.Type)).Key;

		// xmlReport は補助情報であり、本文XMLがある電文を捨てる理由にはしない。
		// 模擬配信では xmlReport が null のまま本文だけが届くため、ここで弾くと
		// 経路優先順位で割り当てられた DM-D.S.S 経由の震度速報・EEW警報が全て消える。
		if (category == InformationCategory.EewForecast || category == InformationCategory.EewWarning)
		{
			return (category, e);
		}

		await using var stream = e.GetBodyStream();
		var mstream = new MemoryStream();
		await stream.CopyToAsync(mstream);
		var body = mstream.ToArray();
		var (title, dateTime) = ResolveTitleAndDateTime(e, body);

		var telegram = new
		{
			Id = e.Id,
			Title = title,
			Type = e.Head.Type,
			DateTime = dateTime,
			Body = body
		};

		_ = Task.Run(async () =>
		{
			try
			{
				mstream.Seek(0, SeekOrigin.Begin);
				await CacheService.CacheTelegramAsync(e.Id, () => mstream);
			}
			catch (Exception ex)
			{
				Logger.LogWarning(ex, "電文のキャッシュに失敗しました");
			}
			finally
			{
				mstream.Dispose();
			}
		}).ConfigureAwait(false);

		return (category, telegram);
	}

	private static (string title, DateTime dateTime) ResolveTitleAndDateTime(DataWebSocketMessage e, byte[] body)
	{
		if (e.XmlReport?.Control.Title is { } xmlTitle)
			return (xmlTitle, e.XmlReport.Control.DateTime);
		try
		{
			var doc = XDocument.Parse(System.Text.Encoding.UTF8.GetString(body));
			var control = doc.Root?.Elements().FirstOrDefault(x => x.Name.LocalName == "Control");
			var title = control?.Elements().FirstOrDefault(x => x.Name.LocalName == "Title")?.Value;
			var dateTimeText = control?.Elements().FirstOrDefault(x => x.Name.LocalName == "DateTime")?.Value;
			var dateTime = DateTimeOffset.TryParse(dateTimeText, out var parsed) ? parsed.DateTime : e.Head.Time;
			return (string.IsNullOrWhiteSpace(title) ? TitleMap.GetValueOrDefault(e.Head.Type, e.Head.Type) : title, dateTime);
		}
		catch
		{
			return (TitleMap.GetValueOrDefault(e.Head.Type, e.Head.Type), e.Head.Time);
		}
	}

	/// <summary>
	/// 電文リストを取得する
	/// </summary>
	/// <param name="filterCategory">フィルタするカテゴリ(nullの場合はすべて)</param>
	/// <param name="useCursorToken">カーソルトークンを使用するか</param>
	/// <param name="receiveTraining">訓練報を受信するか</param>
	/// <returns>電文情報の配列と次回のポーリング間隔</returns>
	public async Task<((string key, string title, string type, DateTime arrivalTime)[], int nextPoolingInterval)> FetchListAsync(
		InformationCategory? filterCategory,
		bool useCursorToken,
		bool receiveTraining)
	{
		if (ApiClient == null)
			throw new DmdataException("ApiClientが初期化されていません");

		var result = new List<(string key, string title, string type, DateTime arrivalTime)>();

		Logger.LogDebug("get telegram list CursorToken: {CursorToken}", CursorToken);

		string? type = null;
		if (filterCategory is { } ca)
		{
			if (ca == InformationCategory.Typhoon)
				type = "VPTW";
			else
				type = string.Join(",", TypeMap[ca]);
		}
		var resp = await ApiClient.GetTelegramListAsync(
			type: type,
			xmlReport: true,
			test: receiveTraining ? "including" : "no",
			cursorToken: useCursorToken ? CursorToken : null,
			limit: 50
		);

		if (resp.Status != "ok")
			throw new DmdataException($"dmdataからのリストの取得に失敗しました status: {resp.Status}, errorMessage: {resp.Error?.Message}");

		Logger.LogDebug("dmdata items count: {Length}", resp.Items.Length);
		foreach (var item in resp.Items)
		{
			if (!string.IsNullOrWhiteSpace(item.Url))
				TelegramUrls[item.Id] = item.Url;
			if (item.Format != "xml" || ReceivedTelegrams.Contains(item.Id))
				continue;

			result.Add((
				item.Id,
				item.XmlReport?.Control.Title ?? TitleMap.GetValueOrDefault(item.Head.Type, item.Head.Type),
				item.Head.Type,
				item.XmlReport?.Control.DateTime ?? item.Head.Time));

			if (!useCursorToken)
			{
				ReceivedTelegrams.Add(item.Id);
				// メモリリーク防止のため、上限を超えたら古いものから削除
				if (ReceivedTelegrams.Count > MaxReceivedTelegramsCount)
					ReceivedTelegrams.RemoveRange(0, MaxReceivedTelegramsCount / 2);
			}
		}
		if (useCursorToken)
		{
			CursorToken = resp.NextPooling;
			ReceivedTelegrams.Clear();
		}

		Logger.LogDebug("get telegram list nextpooling: {NextPoolingInterval}", resp.NextPoolingInterval);
		if (result.Count != 0)
			result.Reverse();
		return (result.ToArray(), resp.NextPoolingInterval);
	}

	/// <summary>
	/// 電文の内容を取得する
	/// </summary>
	public async Task<Stream> FetchContentAsync(string key)
	{
		var count = 0;
		while (true)
		{
			count++;
			try
			{
				Logger.LogInformation("dmdataから取得しています: {Key}", key);
				return await (ApiClient?.GetTelegramStreamAsync(key) ?? throw new Exception("ApiClientが初期化されていません"));
			}
			catch (DmdataException ex) when (TelegramUrls.TryGetValue(key, out var url))
			{
				// 電文リストが本文URLを返している場合はそちらから取得する。
				// 模擬配信は /v2/telegram/{id} を実装せずリストの url だけを持つため、
				// ここで拾わないと履歴・PULL経由の震度速報とEEW本文が全て404になる
				Logger.LogWarning(ex, "dmdata本文取得に失敗したためリストのURLから取得します: {Key}", key);
				return await HttpClient.GetStreamAsync(url);
			}
			catch (DmdataRateLimitExceededException ex)
			{
				Logger.LogWarning("レートリミットに引っかかっています try{Count} ({RetryAfter})", count, ex.RetryAfter);
				if (count > 10)
					throw;
				await Task.Delay(200);
			}
		}
	}

	/// <summary>
	/// 指定されたタイプが購読対象かどうかを判定する
	/// </summary>
	public static bool IsSubscribedType(string type, IEnumerable<InformationCategory> subscribingCategories)
	{
		if (!TypeMap.Any(c => c.Value.Contains(type)))
			return false;

		var category = TypeMap.First(c => c.Value.Contains(type)).Key;
		return subscribingCategories.Contains(category);
	}

	/// <summary>
	/// タイプからカテゴリを取得する
	/// </summary>
	public static InformationCategory? GetCategoryFromType(string type)
	{
		if (!TypeMap.Any(c => c.Value.Contains(type)))
			return null;

		return TypeMap.First(c => c.Value.Contains(type)).Key;
	}

	/// <summary>
	/// カテゴリから電文タイプを取得する
	/// </summary>
	public static string[] GetTypesFromCategory(InformationCategory category)
	{
		return TypeMap.TryGetValue(category, out var types) ? types : [];
	}
}
