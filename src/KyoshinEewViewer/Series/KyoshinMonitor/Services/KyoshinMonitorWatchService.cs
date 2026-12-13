using KyoshinEewViewer.Core;
using KyoshinEewViewer.Services;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Core.Models.KyoshinMonitorObservationPoint;
using KyoshinEewViewer.Core.ShakeDetection;
using KyoshinEewViewer.Series.KyoshinMonitor.Models;
using KyoshinEewViewer.Series.KyoshinMonitor.Services.Eew;
using KyoshinMonitorLib;
using KyoshinMonitorLib.UrlGenerator;
using Sentry;
using SkiaSharp;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace KyoshinEewViewer.Series.KyoshinMonitor.Services;

public class KyoshinMonitorWatchService
{
	private static readonly bool DrillOnly = true; // 訓練専用
	private static HttpClient? _httpClient;
	private static WarmSocketPool? _socketPool;
	private static HttpRequestDiagnostics? _httpDiagnostics;
	private static readonly Lock _staticInitLock = new();

	private static HttpClient HttpClient => _httpClient
		?? throw new InvalidOperationException("HttpClient が初期化されていません。コンストラクタが先に呼ばれている必要があります。");

	private static void EnsureStaticsInitialized(ILogger<KyoshinMonitorWatchService> logger)
	{
		if (_httpClient is not null) return;
		lock (_staticInitLock)
		{
			if (_httpClient is not null) return;
			_httpDiagnostics = new HttpRequestDiagnostics(logger);

			// 訓練専用派生のため実強震モニタへの接続プールは作らない
			var handler = new SocketsHttpHandler()
			{
				AutomaticDecompression = DecompressionMethods.All,
				MaxConnectionsPerServer = 1,
			};

			// 接続後の応答待ちを含む要求全体の期限は FetchTimeout で制御する。
			_httpClient = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
		}
	}

	/// <summary>ホストを管理する Series から、共有プールの稼働状態を反映する。</summary>
	internal static void SetSocketPoolEnabled(bool enabled) => _socketPool?.SetEnabled(enabled);
	internal static HttpMetricsSnapshot GetHttpMetrics() => _httpDiagnostics?.Metrics.GetSnapshot() ?? new();

	private ILogger Logger { get; }
	private KyoshinEewViewerConfiguration Config { get; }

	/// <summary>
	/// 取得遅延の警告を表示するまでの時間(取得間隔の2倍)
	/// </summary>
	private TimeSpan DelayWarningThreshold => TimeSpan.FromSeconds(Math.Max(Config.KyoshinMonitor.FetchFrequency, 1) * 2);

	/// <summary>
	/// 取得タイムアウト(警告表示閾値+8秒)。
	/// サーバー負荷を抑えるため in-flight のリクエストは常に1本とし、これを超えるまで打ち切らずに
	/// 遅延したレスポンスもそのまま処理する。超過時は接続が死んでいるとみなしてキャンセルし、接続ごと破棄する
	/// </summary>
	private TimeSpan FetchTimeout => DelayWarningThreshold + TimeSpan.FromSeconds(8);
	private ObservationPointsUpdateService ObservationPointsUpdateService { get; }

	private KyoshinMonitorLib.ApiResult.WebApi.Eew? LatestEew { get; set; }
	private EewController EewController { get; }
	private ShakeDetectionEngine ShakeDetectionEngine { get; }

	private Stopwatch Stopwatch { get; } = Stopwatch.StartNew();
	/// <summary>
	/// タイムシフトなども含めた現在時刻
	/// </summary>
	/// <remarks>
	/// シナリオ時刻の凍結中（rate=0）は遅延タイマーの時刻が変わらず Stopwatch が
	/// 再起動されないため、そのまま実時間の経過分を足すと P波・S波の円だけが
	/// 広がり続ける。凍結中は凍結時刻そのものを返す
	/// </remarks>
	public DateTime CurrentDisplayTime =>
		Config.Drill.TimeSyncMode == 0 && TimerService.ScenarioFrozenTime() is { } frozen
			? frozen
			: LastElapsedDelayedTime + Stopwatch.Elapsed;
	private DateTime LastElapsedDelayedTime { get; set; }
	
	public ObservationPointsFileHeader? PointsFileHeader { get; private set; }

	public event Action<(DateTime time, RealtimeObservationPoint[] data, KyoshinEvent[] events)>? RealtimeDataUpdated;
	public event Action<DateTime>? RealtimeDataParseProcessStarted;
	public event Action<string>? WarningMessageUpdated;
	/// <summary>
	/// 画像取得成功時刻の比較で時刻ジャンプを検出した際に発火する
	/// </summary>
	public event Action<TimeSpan>? TimeJumpDetected;
	/// <summary>
	/// 強震モニタを長時間受信できず表示を停止したとき (true) と、受信が戻ったとき (false) に発火する
	/// </summary>
	public event Action<bool>? DisconnectedStateChanged;
	/// <summary>
	/// PCの時刻が進んでいるために受信できないと判断し、時刻同期のやり直しを求めるときに発火する
	/// </summary>
	public event Action? TimeSyncRequested;

	/// <summary>
	/// 強震モニタを長時間受信できず、表示を停止して再試行しているか
	/// </summary>
	public bool IsDisconnected => ConnectionMonitor.IsDisconnected;

	private DateTime? _lastSuccessfulFetchTime;
	private KyoshinMonitorOffsetAdjuster OffsetAdjuster { get; } = new();
	private KyoshinMonitorConnectionMonitor ConnectionMonitor { get; } = new();
	private KyoshinEewViewerConfiguration.KyoshinMonitorConfig.Mode? _lastReceiveMode;
	/// <summary>受信できない間に表示している警告</summary>
	private string? _failureMessage;
	/// <summary>受信できない間に時刻同期のやり直しを求めたか</summary>
	private bool _timeSyncRequested;

	private enum FailureCause
	{
		Connection,
		DataNotUpdated,
		OffsetTooShort,
		ClockAhead,
	}

	public KyoshinMonitorWatchService(ILogger<KyoshinMonitorWatchService> logger, KyoshinEewViewerConfiguration config, EewController eewControlService, ObservationPointsUpdateService observationPointsUpdateService)
	{
		EnsureStaticsInitialized(logger);

		Logger = logger;
		EewController = eewControlService;
		Config = config;
		ObservationPointsUpdateService = observationPointsUpdateService;
		ShakeDetectionEngine = new ShakeDetectionEngine(AppLog.Create<ShakeDetectionEngine>());
		TrainingStationsResetRequested += () =>
		{
			if (ShakeDetectionEngine.Points is not { } pts) return;
			foreach (var point in pts)
				point.Update(null, null);
			// 揺れ検知イベント・履歴も消す
			ShakeDetectionEngine.ResetHistories();
			RealtimeDataUpdated?.Invoke((LastElapsedDelayedTime, pts, []));
		};
	}

	public async Task Initalize()
	{
		if (!TravelTimeTableService.IsInitialized)
		{
			Logger.LogInformation("走時表を準備しています。");
			TravelTimeTableService.Initialize();
			Logger.LogInformation("走時表を準備しました。");
		}

		if (ShakeDetectionEngine.Points == null)
		{
			Logger.LogInformation("観測点情報を読み込んでいます。");

			// ObservationPointsUpdateServiceから観測点データを取得
			var observationPoints = await ObservationPointsUpdateService.GetObservationPointsAsync();
			PointsFileHeader = ObservationPointsUpdateService.CurrentHeader;

			// RealtimeObservationPointを新規作成
			var points = observationPoints
				.Where(p => p is { Point: not null, IsSuspended: false })
				.Select(p => new RealtimeObservationPoint(p))
				.ToArray();

			// ShakeDetectionEngineを初期化
			ShakeDetectionEngine.Initialize(points);

			Logger.LogInformation("観測点情報を読み込みました。");
		}
		UpdateWarningMessage("初回のデータ取得中です。しばらくお待ち下さい。");
	}

	private bool IsRunning { get; set; }
	public async Task TimerElapsed(DateTime time)
	{
		// 観測点が読み込みできていなければ処理しない
		if (ShakeDetectionEngine.Points == null)
			return;

		// 訓練検証: 実強震モニタへ接続せず、ローカル模擬ストリームで観測点を駆動する
		if (DrillOnly)
		{
			var lpgmMode = Config.KyoshinMonitor.ReceiveMode == KyoshinEewViewerConfiguration.KyoshinMonitorConfig.Mode.Lmoni;
			if (lpgmMode ? Config.Drill.EnableLpgmMonitor : Config.Drill.EnableStationStream)
				await TimerElapsedTraining(time);
			return;
		}

		// 時刻が変化したときのみ
		if (LastElapsedDelayedTime != time)
			Stopwatch.Restart();
		LastElapsedDelayedTime = time;

		// 通信量制限モードが有効であればその間隔以外のものについては処理しない
		var hasConfirmedShakeDetect = ShakeDetectionEngine.KyoshinEvents.Any(e => e.IsConfirmed && e.Level >= Config.KyoshinMonitor.EventNotificationLevel);
		if (Config.KyoshinMonitor.FetchFrequency > 1
		 && (!EewController.Found || !Config.KyoshinMonitor.ForcefetchOnEew)
		 && (!hasConfirmedShakeDetect || !Config.KyoshinMonitor.ForcefetchOnShakeDetect)
		 && ((DateTimeOffset)time).ToUnixTimeSeconds() % Config.KyoshinMonitor.FetchFrequency != 0)
			return;

		// すでに処理中であれば戻る
		if (IsRunning)
			return;

		// 受信モードが変わったら、以前の取得先での接続状態を引き継がない
		var receiveMode = Config.KyoshinMonitor.ReceiveMode;
		if (_lastReceiveMode != receiveMode)
		{
			_lastReceiveMode = receiveMode;
			if (ConnectionMonitor.Reset())
				OnRecovered();
		}

		// 無効化時はなにもしない
		if (receiveMode == KyoshinEewViewerConfiguration.KyoshinMonitorConfig.Mode.None)
		{
			RealtimeDataUpdated?.Invoke((time, [], []));
			return;
		}

		// 切断中は再接続を試みる時刻になるまで取得せず、観測点を表示しないまま時刻だけ進める
		if (!ConnectionMonitor.ShouldAttempt())
		{
			RealtimeDataUpdated?.Invoke((time, [], []));
			return;
		}

		IsRunning = true;
		RealtimeDataParseProcessStarted?.Invoke(time);
		var trans = SentrySdk.StartTransaction("kyoshin-monitor", "process");
		var imageUrl = Config.KyoshinMonitor.ReceiveMode switch
		{
			KyoshinEewViewerConfiguration.KyoshinMonitorConfig.Mode.Kmoni => WebApiUrlGenerator.Generate(WebApiUrlType.RealtimeImg, time, RealtimeDataType.Shindo, false),
			KyoshinEewViewerConfiguration.KyoshinMonitorConfig.Mode.Lmoni => LpgmWebApiUrlGenerator.Generate(LpgmWebApiUrlType.RealtimeImg, time, RealtimeDataType.Shindo, false),
			_ => throw new InvalidOperationException("不明な受信モードです")
		};
		try
		{
			// 画像をGET (タイムアウトまで打ち切らず、遅延データもそのまま処理する)
			var offset = Config.Timer.Offset;
			var autoAdjust = Config.Timer.AutoOffsetIncrement;
			using var response = await OffsetAdjuster.FetchAsync(
				Config.Timer, () => GetWithDelayWarningAsync(imageUrl, time));
			if (response.StatusCode != HttpStatusCode.OK)
			{
				if (response.StatusCode == HttpStatusCode.NotFound)
				{
					if (ReportNotFound(time, offset, autoAdjust, response))
						return;
				}
				else if (ReportFetchFailure(time, $"HTTP {(int)response.StatusCode}", FailureCause.Connection))
					return;
				UpdateWarningMessage(response.StatusCode == HttpStatusCode.NotFound
					? Config.Timer.Offset != offset
						? $"{time:HH:mm:ss} オフセットを調整しました。"
						: $"{time:HH:mm:ss} オフセットを調整してください。"
					: $"{time:HH:mm:ss} HTTPエラー ({(int)response.StatusCode})");
				return;
			}
			ReportReachable();

			// 画像取得成功時の時刻ジャンプ検出
			if (_lastSuccessfulFetchTime is { } lastTime)
			{
				var gap = (time - lastTime).Duration();
				var threshold = TimeSpan.FromSeconds(Math.Max(Config.KyoshinMonitor.FetchFrequency, 1) * 5);
				if (gap >= threshold)
				{
					Logger.LogWarning("画像取得時刻のジャンプを検出しました: {TotalSeconds:F1}秒 ({LastTime:HH:mm:ss} -> {Time:HH:mm:ss})", gap.TotalSeconds, lastTime, time);
					ResetHistories();
					TimeJumpDetected?.Invoke(time - lastTime);
				}
			}
			_lastSuccessfulFetchTime = time;

			//画像から取得
			byte[]? imageBytes = null;
			using (var stream = await response.Content.ReadAsStreamAsync())
			{
				// 設定が有効な場合は画像データを保持
				if (Config.KyoshinMonitor.SaveResponseOnHighMissingRate)
				{
					using var memoryStream = new MemoryStream();
					await stream.CopyToAsync(memoryStream);
					imageBytes = memoryStream.ToArray();

					// Content-Lengthと実際のレスポンスサイズを比較
					var contentLength = response.Content.Headers.ContentLength;
					if (contentLength.HasValue && imageBytes.Length != contentLength.Value)
					{
						Logger.LogWarning("{Time:yyyy/MM/dd HH:mm:ss} レスポンスサイズが不一致です: Content-Length={ContentLength}, 実際のサイズ={ActualLength}", time, contentLength.Value, imageBytes.Length);
					}

					using var imageStream = new MemoryStream(imageBytes);
					var bitmap = SKBitmap.Decode(imageStream);
					if (bitmap != null)
						using (bitmap)
							ShakeDetectionEngine.ProcessImage(bitmap, time);
				}
				else
				{
					var bitmap = SKBitmap.Decode(stream);
					if (bitmap != null)
						using (bitmap)
							ShakeDetectionEngine.ProcessImage(bitmap, time);
				}
			}

			// 観測点の欠損率をチェック
			if (ShakeDetectionEngine.Points is { } points)
			{
				var totalPoints = points.Length;
				var missingPoints = points.Count(p => p.LatestIntensity == null);
				var missingRate = (double)missingPoints / totalPoints;
				if (missingRate >= 0.5)
				{
					// 毎秒記録されることがあり、ログや Sentry のパンくずが埋まってしまうため調査時 (-d で起動) のみ記録する
					Logger.LogDebug("{Time:yyyy/MM/dd HH:mm:ss} 観測点の欠損率が高くなっています: {MissingPoints}/{TotalPoints} ({MissingRate:P1})", time, missingPoints, totalPoints, missingRate);

					// 設定が有効な場合はレスポンス画像を保存
					if (Config.KyoshinMonitor.SaveResponseOnHighMissingRate && imageBytes != null)
					{
						try
						{
							var saveDirectory = Path.Combine(PlatformDirectories.ApplicationData, "HighMissingRateResponses");
							Directory.CreateDirectory(saveDirectory);
							var fileName = $"{time:yyyyMMdd_HHmmss}_{(int)Math.Floor(missingRate * 100):D2}.png";
							var filePath = Path.Combine(saveDirectory, fileName);
							await File.WriteAllBytesAsync(filePath, imageBytes);
							Logger.LogInformation("レスポンス画像を保存しました: {FilePath}", filePath);
						}
						catch (Exception ex)
						{
							Logger.LogWarning(ex, "レスポンス画像の保存に失敗しました");
						}
					}
				}
			}

			if (Config.Eew.EnableKyoshinMonitor)
			{
				var eewResult = await GetEewInfo(time);
				if (eewResult.IsSucceeded)
					UpdateKyoshinMonitorEew(eewResult.Data, time);
				else
					Logger.LogWarning("{Time:yyyy/MM/dd HH:mm:ss} EEW情報の取得に失敗しました: {FailureReason}", time, eewResult.FailureReason);
			}
			// 確定済みイベントのみを送信
			var confirmedEvents = ShakeDetectionEngine.KyoshinEvents.Where(e => e.IsConfirmed).ToArray();
			RealtimeDataUpdated?.Invoke((time, ShakeDetectionEngine.Points!, confirmedEvents));

			trans.Finish(SpanStatus.Ok);
		}
		catch (AggregateException ex)
		{
			if (!ReportFetchFailure(time, ex.Message, FailureCause.Connection))
			{
				UpdateWarningMessage($"{time:HH:mm:ss} 取得エラー");
				Logger.LogWarning(ex, "取得に失敗しました。");
			}
			trans.Finish(ex, SpanStatus.InternalError);
		}
		catch (TaskCanceledException ex)
		{
			if (!ReportFetchFailure(time, "タイムアウト", FailureCause.Connection))
			{
				UpdateWarningMessage($"{time:HH:mm:ss} タイムアウトしました。");
				Logger.LogWarning(ex, "取得にタイムアウトしました。");
			}
			trans.Finish(ex, SpanStatus.DeadlineExceeded);
		}
		catch (KyoshinMonitorException ex)
		{
			UpdateWarningMessage($"{time:HH:mm:ss} {ex.Message}");
			Logger.LogWarning(ex, "取得にタイムアウトしました。");
			trans.Finish(ex, SpanStatus.DeadlineExceeded);
		}
		catch (HttpRequestException ex)
		{
			if (!ReportFetchFailure(time, ex.Message, FailureCause.Connection))
			{
				UpdateWarningMessage($"{time:HH:mm:ss} HTTPエラー");
				Logger.LogWarning(ex, "HTTPエラー");
			}
			trans.Finish(ex);
		}
		catch (Exception ex)
		{
			UpdateWarningMessage($"{time:HH:mm:ss} 汎用エラー({ex.Message})");
			Logger.LogWarning(ex, "汎用エラー");
			trans.Finish(ex);
		}
		finally
		{
			IsRunning = false;
		}
	}

	public void LoadImageForReplay(DateTime time, byte[]? bitmapBytes, string? eewJson)
	{
		// 観測点が読み込みできていなければ処理しない
		if (ShakeDetectionEngine.Points == null)
			return;

		// 時刻ジャンプ検出
		if (_lastSuccessfulFetchTime is { } lastTime)
		{
			var gap = (time - lastTime).Duration();
			var threshold = TimeSpan.FromSeconds(Math.Max(Config.KyoshinMonitor.FetchFrequency, 1) * 5);
			if (gap >= threshold)
			{
				Logger.LogWarning("リプレイ時刻のジャンプを検出しました: {TotalSeconds:F1}秒 ({LastTime:HH:mm:ss} -> {Time:HH:mm:ss})", gap.TotalSeconds, lastTime, time);
				ResetHistories();
				TimeJumpDetected?.Invoke(time - lastTime);
			}
		}
		_lastSuccessfulFetchTime = time;

		if (bitmapBytes != null)
		{
			var bitmap = SKBitmap.Decode(bitmapBytes);
			using (bitmap)
				ShakeDetectionEngine.ProcessImage(bitmap, time);
		}

		if (!string.IsNullOrEmpty(eewJson) && Config.Eew.EnableKyoshinMonitor)
		{
			UpdateKyoshinMonitorEew(
				JsonSerializer.Deserialize<KyoshinMonitorLib.ApiResult.WebApi.Eew>(json: eewJson),
				time);
		}
		// 確定済みイベントのみを送信
		var confirmedEvents = ShakeDetectionEngine.KyoshinEvents.Where(e => e.IsConfirmed).ToArray();
		RealtimeDataUpdated?.Invoke((time, ShakeDetectionEngine.Points, confirmedEvents));
	}

	public void ResetHistories()
	{
		ShakeDetectionEngine.ResetHistories();
		LatestEew = null;
		_lastSuccessfulFetchTime = null;
	}

	private void ReportReachable()
	{
		if (ConnectionMonitor.ReportReachable() is not { } outage)
			return;
		Logger.LogInformation("強震モニタの受信が戻りました (約{Seconds:0}秒間受信できませんでした)", outage.TotalSeconds);
		OnRecovered();
	}

	private void OnRecovered()
	{
		_failureMessage = null;
		_timeSyncRequested = false;
		DisconnectedStateChanged?.Invoke(false);
	}

	/// <summary>
	/// 404 を記録する。オフセットの自動調整で解消する見込みがある間は、これだけでは受信失敗としない
	/// </summary>
	/// <param name="offset">取得前のオフセット。取得中に自動調整で延びた値では判断しない</param>
	/// <returns>受信失敗の状態のため、取得ごとの警告を出さない場合 true</returns>
	private bool ReportNotFound(DateTime time, int offset, bool autoAdjust, HttpResponseMessage response)
	{
		var serverDate = response.Headers.Date;
		var clockAhead = KyoshinMonitorConnectionMonitor.EstimateClockAhead(time, offset, serverDate);
		var cause = clockAhead >= KyoshinMonitorConnectionMonitor.ClockAheadThreshold ? FailureCause.ClockAhead
			: autoAdjust ? FailureCause.DataNotUpdated
			: FailureCause.OffsetTooShort;
		var canAdjust = autoAdjust && offset < KyoshinMonitorOffsetAdjuster.MaximumOffset;
		return ReportFetchFailure(time,
			$"HTTP 404 (Offset={offset}ms, Date={serverDate:yyyy/MM/dd HH:mm:ss zzz}, Age={response.Headers.Age}, ずれ={clockAhead?.TotalSeconds:0.0}秒)",
			cause, clockAhead, canDisconnect: !canAdjust);
	}

	/// <summary>
	/// 受信に失敗したことを記録する。失敗が続いた場合は表示を停止する
	/// </summary>
	/// <param name="canDisconnect">false の場合、これだけでは受信失敗の状態に入らない</param>
	/// <returns>受信失敗の状態のため、取得ごとの警告を出さない場合 true</returns>
	private bool ReportFetchFailure(DateTime time, string reason, FailureCause cause, TimeSpan? clockAhead = null, bool canDisconnect = true)
	{
		var entered = ConnectionMonitor.ReportFailure(canDisconnect);
		if (!ConnectionMonitor.IsDisconnected)
			return false;

		if (entered)
		{
			Logger.LogWarning("強震モニタを{Threshold:0}秒以上受信できないため、表示を停止します。{Delay:0}秒後から再試行します: {Reason}",
				KyoshinMonitorConnectionMonitor.DisconnectThreshold.TotalSeconds, ConnectionMonitor.NextRetryDelay.TotalSeconds, reason);
			ResetHistories();
			DisconnectedStateChanged?.Invoke(true);
		}
		else if (canDisconnect)
			Logger.LogInformation("強震モニタを受信できませんでした。{Delay:0}秒後に再試行します: {Reason}", ConnectionMonitor.NextRetryDelay.TotalSeconds, reason);
		// 失敗した試行の間も、観測点を表示しないまま時刻を進める
		RealtimeDataUpdated?.Invoke((time, [], []));

		// オフセットを自動調整している間は、直前の原因の表示を残す
		if (!canDisconnect)
			return true;

		var message = cause switch
		{
			FailureCause.ClockAhead => $"PCの時刻が約{Math.Round(clockAhead?.TotalSeconds ?? 0):0}秒進んでいます。時刻を確認してください。",
			FailureCause.DataNotUpdated => "強震モニタのデータが更新されていません。",
			FailureCause.OffsetTooShort => "データを取得できません。オフセットを確認してください。",
			_ => "強震モニタに接続できません。自動で再接続します。",
		};
		if (message != _failureMessage)
		{
			_failureMessage = message;
			WarningMessageUpdated?.Invoke(message);
		}

		if (cause == FailureCause.ClockAhead && !_timeSyncRequested)
		{
			_timeSyncRequested = true;
			Logger.LogWarning("PCの時刻が強震モニタより約{Seconds:0.0}秒進んでいるため、時刻同期をやり直します", clockAhead?.TotalSeconds);
			TimeSyncRequested?.Invoke();
		}
		return true;
	}

	/// <summary>
	/// 警告を通知する。受信失敗の状態ではその表示を上書きしない
	/// </summary>
	private void UpdateWarningMessage(string message)
	{
		if (ConnectionMonitor.IsDisconnected)
			return;
		WarningMessageUpdated?.Invoke(message);
	}

	private void UpdateKyoshinMonitorEew(KyoshinMonitorLib.ApiResult.WebApi.Eew? eewData, DateTime time)
	{
		// 新しい情報の場合のみ更新を通知する
		if (eewData?.ReportId != LatestEew?.ReportId ||
			eewData?.ReportNum > LatestEew?.ReportNum)
		{
			// キャンセルの場合はキャンセル通知
			if (string.IsNullOrEmpty(eewData?.ReportId))
				EewController.Cancelled(null, time);
			else
				EewController.Update(
					new Models.Eew
					{
						Source = EewSource.KyoshinMonitor,
						DisplaySource = "強震モニタ",
						Id = eewData.ReportId,
						SerialNo = eewData.ReportNum ?? 0,
						IsFinal = eewData.IsFinal ?? false,
						MaxIntensity = eewData.Calcintensity ?? JmaIntensity.Error,
						Hypocenter = new EewHypocenter()
						{
							OccurrenceTime = eewData.OriginTime ?? time,
							Place = eewData.RegionName,
							Location = eewData.Location,
							Magnitude = eewData.Magunitude ?? 0,
							Depth = eewData.Depth ?? 0,
							IsTemporary = eewData.Depth == 10 && eewData.Magunitude is { } m && Math.Abs(m - 1.0) < 0.01,
						},
						ReceiveTime = eewData.ReportTime ?? time,
						IsWarning = eewData.IsAlert,
					}, time);
		}
		LatestEew = eewData;
	}

	/// <summary>
	/// 遅延警告を表示しつつ GET する。
	/// 新規 TCP 接続が張りにくい環境 (MAP-E など) では確立済みの keep-alive 接続が貴重なため、
	/// <see cref="FetchTimeout"/> までリクエストを打ち切らず、遅延したレスポンスもそのまま処理できるようにする
	/// </summary>
	private async Task<HttpResponseMessage> GetWithDelayWarningAsync(string url, DateTime time)
	{
		var timeout = FetchTimeout;
		using var trace = _httpDiagnostics?.Begin(url, timeout);
		using var timeoutCts = new CancellationTokenSource(timeout);
		try
		{
			var responseTask = HttpClient.GetAsync(url, timeoutCts.Token);
			if (await Task.WhenAny(responseTask, Task.Delay(DelayWarningThreshold)) != responseTask)
			{
				trace?.MarkDelayed();
				UpdateWarningMessage($"{time:HH:mm:ss} 取得が遅延しています。");
			}
			var response = await responseTask;
			trace?.Complete(response);
			return response;
		}
		catch (Exception ex)
		{
			trace?.Fail(ex, timeoutCts.IsCancellationRequested);
			// 使用中の接続は HttpClient が閉じる。別の待機接続は次回の死活確認に任せる。
			throw;
		}
	}

	private async Task<EewFetchResult> GetEewInfo(DateTime time)
	{
		var url = Config.KyoshinMonitor.ReceiveMode switch
		{
			KyoshinEewViewerConfiguration.KyoshinMonitorConfig.Mode.Kmoni => WebApiUrlGenerator.Generate(WebApiUrlType.EewJson, time),
			KyoshinEewViewerConfiguration.KyoshinMonitorConfig.Mode.Lmoni => LpgmWebApiUrlGenerator.Generate(LpgmWebApiUrlType.EewJson, time),
			_ => throw new InvalidOperationException("不明な受信モードです")
		};
		try
		{
			using var response = await GetWithDelayWarningAsync(url, time);
			if (!response.IsSuccessStatusCode)
				return EewFetchResult.Failed($"HTTP {(int)response.StatusCode} {response.StatusCode}");
			return EewFetchResult.Succeeded(JsonSerializer.Deserialize<KyoshinMonitorLib.ApiResult.WebApi.Eew>(await response.Content.ReadAsStringAsync()));
		}
		catch (TaskCanceledException ex)
		{
			return EewFetchResult.Failed("Request Timeout: " + url, ex);
		}
		catch (HttpRequestException ex)
		{
			return EewFetchResult.Failed("HTTP Error: " + url, ex);
		}
		catch (JsonException ex)
		{
			return EewFetchResult.Failed("Invalid JSON: " + url, ex);
		}
	}

	private record EewFetchResult(bool IsSucceeded, KyoshinMonitorLib.ApiResult.WebApi.Eew? Data, string FailureReason)
	{
		public static EewFetchResult Succeeded(KyoshinMonitorLib.ApiResult.WebApi.Eew? data)
			=> new(true, data, "");

		public static EewFetchResult Failed(string reason, Exception? exception = null)
			=> new(false, null, exception == null ? reason : $"{reason} ({exception.Message})");
	}

	public static event Action? TrainingStationsResetRequested;
	public static void RequestTrainingStationsReset() => TrainingStationsResetRequested?.Invoke();

	private static readonly HttpClient TrainingHttp = new() { Timeout = TimeSpan.FromSeconds(3) };
	private DateTime _trainingLastFetch = DateTime.MinValue;

	// 強震モニタのリアルタイム震度カラースケール（模擬側と同一の停止点）
	private static SKColor TrainingIntensityColor(double v)
	{
		(double V, byte R, byte G, byte B)[] stops =
		[
			(-3.0, 0, 0, 205), (-2.0, 0, 72, 250), (-1.0, 0, 208, 139), (0.0, 63, 250, 54),
			(1.0, 189, 255, 12), (2.0, 255, 255, 0), (3.0, 255, 221, 0), (4.0, 255, 144, 0),
			(5.0, 255, 68, 0), (6.0, 245, 0, 0), (7.0, 170, 0, 0),
		];
		v = Math.Clamp(v, -3.0, 7.0);
		for (var i = 1; i < stops.Length; i++)
		{
			if (v > stops[i].V) continue;
			var f = (v - stops[i - 1].V) / (stops[i].V - stops[i - 1].V);
			return new SKColor(
				(byte)(stops[i - 1].R + (stops[i].R - stops[i - 1].R) * f),
				(byte)(stops[i - 1].G + (stops[i].G - stops[i - 1].G) * f),
				(byte)(stops[i - 1].B + (stops[i].B - stops[i - 1].B) * f));
		}
		return new SKColor(170, 0, 0);
	}

	// 長周期階級相当値（0〜4）を表示色用の震度換算値にする
	private static double LpgmToIntensity(double lg)
		=> lg <= 0.05 ? -2.0 : 1.5 + lg;

	// 長周期地震動モニタの対象点。実長周期階級観測点は約300点規模のため、
	// 強震モニタ用マスター（K-NET/KiK-net約1600点）を0.45度格子で間引いて約310点にする。
	// 格子ごとに観測点コード順で先頭の1点を残す決定的な選択。
	private System.Collections.Generic.HashSet<RealtimeObservationPoint>? _lpgmPoints;
	private (bool, int, int)? _lastTrainingCountKey;

	private System.Collections.Generic.HashSet<RealtimeObservationPoint> LpgmPoints()
	{
		if (_lpgmPoints is not null)
			return _lpgmPoints;
		var cells = new System.Collections.Generic.HashSet<(int, int)>();
		_lpgmPoints = [];
		foreach (var point in ShakeDetectionEngine.Points!.OrderBy(p => p.Code, StringComparer.Ordinal))
		{
			var key = ((int)Math.Floor(point.Location.Latitude / 0.45),
				(int)Math.Floor(point.Location.Longitude / 0.45));
			if (cells.Add(key))
				_lpgmPoints.Add(point);
		}
		Logger.LogInformation("長周期モニタ対象点: {Count}点 / 全{Total}点", _lpgmPoints.Count, ShakeDetectionEngine.Points!.Length);
		return _lpgmPoints;
	}

	private async Task TimerElapsedTraining(DateTime time)
	{
		if ((DateTime.Now - _trainingLastFetch).TotalMilliseconds < 900)
			return;
		_trainingLastFetch = DateTime.Now;
		if (LastElapsedDelayedTime != time)
			Stopwatch.Restart();
		LastElapsedDelayedTime = time;
		try
		{
			var lpgmMode = Config.KyoshinMonitor.ReceiveMode == KyoshinEewViewerConfiguration.KyoshinMonitorConfig.Mode.Lmoni;
			var api = lpgmMode ? Config.Drill.LpgmBaseUrl : Config.Drill.StationBaseUrl;
			var json = await TrainingHttp.GetStringAsync(api + "/stations.json");
			using var doc = JsonDocument.Parse(json);
			var root = doc.RootElement;
			// 表示時刻はシナリオ時刻に合わせる
			var displayTime = root.TryGetProperty("time", out var timeEl)
				&& DateTime.TryParse(timeEl.GetString(), out var scenarioTime)
				? scenarioTime : time;
			if (displayTime != time)
			{
				var rate = root.TryGetProperty("rate", out var rateEl)
					&& rateEl.TryGetDouble(out var r) ? r : 1.0;
				TimerService.ReportScenarioTime(displayTime, authoritative: false, rate);
			}
			// 長周期地震動モニタ表示では4番目の長周期階級相当値を震度換算して使う
			var src = root.GetProperty("points").EnumerateArray()
				.Select(e => (Lat: e[0].GetDouble(), Lon: e[1].GetDouble(),
					V: lpgmMode && e.GetArrayLength() > 3 ? LpgmToIntensity(e[3].GetDouble()) : e[2].GetDouble()))
				.ToArray();
			// 緯度0.1度グリッドで近傍探索
			var grid = new System.Collections.Generic.Dictionary<(int, int), System.Collections.Generic.List<int>>();
			for (var i = 0; i < src.Length; i++)
			{
				var key = ((int)Math.Floor(src[i].Lat * 10), (int)Math.Floor(src[i].Lon * 10));
				if (!grid.TryGetValue(key, out var list))
					grid[key] = list = [];
				list.Add(i);
			}
			var lpgmPoints = lpgmMode ? LpgmPoints() : null;
			foreach (var point in ShakeDetectionEngine.Points!)
			{
				// 長周期モニタでは対象点以外を表示・検知の対象から外す
				point.IsHiddenInCurrentMode = lpgmPoints is not null && !lpgmPoints.Contains(point);
				if (point.IsHiddenInCurrentMode)
				{
					point.Update(null, null);
					continue;
				}
				var lat = point.Location.Latitude;
				var lon = point.Location.Longitude;
				var best = double.MaxValue;
				double? value = null;
				for (var dLat = -1; dLat <= 1; dLat++)
				for (var dLon = -1; dLon <= 1; dLon++)
				{
					var key = ((int)Math.Floor(lat * 10) + dLat, (int)Math.Floor(lon * 10) + dLon);
					if (!grid.TryGetValue(key, out var list)) continue;
					foreach (var i in list)
					{
						var d = (src[i].Lat - lat) * (src[i].Lat - lat)
							+ (src[i].Lon - lon) * (src[i].Lon - lon);
						if (d < best) { best = d; value = src[i].V; }
					}
				}
				if (value is { } v && best < 0.01)
					point.Update(TrainingIntensityColor(v), v);
				else
					point.Update(null, null);
			}
			// 対象点数の変化時だけログに残す（強震約1600点／長周期約310点の確認用）
			var valuedCount = ShakeDetectionEngine.Points!.Count(p => p.LatestIntensity is not null);
			var hiddenCount = ShakeDetectionEngine.Points!.Count(p => p.IsHiddenInCurrentMode);
			var countKey = (lpgmMode, valuedCount, hiddenCount);
			if (_lastTrainingCountKey != countKey)
			{
				_lastTrainingCountKey = countKey;
				Logger.LogInformation("訓練用観測点ストリーム: mode={Mode} 値あり={Valued}点 対象外={Hidden}点 全{Total}点",
					lpgmMode ? "Lmoni" : "Kmoni", valuedCount, hiddenCount, ShakeDetectionEngine.Points!.Length);
			}
			// 揺れ検知（都道府県・地域名表示）も観測点値から駆動する
			ShakeDetectionEngine.ProcessPoints(displayTime);
			var confirmedEvents = ShakeDetectionEngine.KyoshinEvents.Where(e => e.IsConfirmed).ToArray();
			UpdateWarningMessage("");
			// 表示時刻は電文側（/time.json）を正とし、観測点ストリームの
			// 配信遅延（2.5秒）分古い時刻で表示しない。揺れ検知の処理時刻は
			// 観測点時刻のままにする
			RealtimeDataUpdated?.Invoke((TimerService.ScenarioNow() ?? displayTime, ShakeDetectionEngine.Points!, confirmedEvents));
		}
		catch (Exception ex)
		{
			Logger.LogDebug(ex, "模擬観測点ストリーム取得失敗");
			UpdateWarningMessage(Config.KyoshinMonitor.ReceiveMode == KyoshinEewViewerConfiguration.KyoshinMonitorConfig.Mode.Lmoni
				? "長周期地震動モニタに接続できません。" : "強震モニタに接続できません。");
			RealtimeDataUpdated?.Invoke((time, ShakeDetectionEngine.Points!, []));
		}
	}
}
