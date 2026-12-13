using KyoshinEewViewer.Core;
using KyoshinEewViewer.Core.Models;
using KyoshinMonitorLib.Timers;
using System;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace KyoshinEewViewer.Services;

public partial class TimerService
{
	[GeneratedRegex("[^0-9]*(\\d+\\.\\d+)+.*", RegexOptions.Compiled)]

	private static partial Regex TimeRegex();

	private static readonly TimeSpan RegularSyncInterval = TimeSpan.FromMinutes(10);

	private HttpClient HttpClient { get; }

	/// <summary>
	/// 時刻同期など定期的なタスクを行うタイマー
	/// </summary>
	public Timer RegularlyTimer { get; }
	/// <summary>
	/// 正確な日本標準時を刻むだけのタイマー
	/// </summary>
	private SecondBasedTimer MainTimer { get; }
	private ILogger Logger { get; }
	/// <summary>
	/// 遅延タイマーが発行する時刻
	/// </summary>
	private DateTime DelayedTime { get; set; }
	/// <summary>
	/// 遅延タイマー 1秒未満のオフセットを処理する
	/// </summary>
	private Timer DelayedTimer { get; }
	/// <summary>
	/// 遅延タイマーが動作中かどうか
	/// </summary>
	private bool IsDelayedTimerRunning { get; set; }

	private KyoshinEewViewerConfiguration Config { get; }

	/// <summary>
	/// 遅延タイマーから計算される現在時刻
	/// </summary>
	public DateTime CurrentDisplayTime => ApplyDrillClock(LastElapsedDelayedTime + (DateTime.Now - LastElapsedDelayedLocalTime));

	private DateTime LastElapsedDelayedTime { get; set; }
	private DateTime LastElapsedDelayedLocalTime { get; set; }

	/// <summary>
	/// メインタイマーから計算される現在時刻
	/// </summary>
	public DateTime CurrentTime => ApplyDrillClock(LastElapsedTime + (DateTime.Now - LastElapsedLocalTime));

	// 模擬接続から受け取ったシナリオ時刻（カスタムデータ）。観測点ストリームの time や
	// 模擬接続先の /time.json から報告される。
	// 両者は基準が食い違うことがある（観測点は元の発震日時基準、電文は再生開始基準など）ため、
	// 同じ入れ物へ交互に上書きすると表示時刻が毎秒往復し、P波・S波の円が点滅する。
	// 電文側（/time.json）を正とし、観測点側は電文側が来ていないときだけ使う。
	// また報告時刻は秒までしか無いことが多く、そのまま基準にし直すと最大1秒戻るため、
	// 外挿した現在時刻より少しだけ古い報告では基準を動かさず、鮮度だけ更新する。
	private static readonly Lock _scenarioLock = new();
	private static DateTime? _scenarioTime;
	private static DateTime _scenarioReceivedAt;
	private static DateTime _scenarioLastReportAt;
	private static DateTime _authoritativeLastReportAt;
	private static DateTime? _lastAuthoritativeReportedTime;
	private static double _scenarioRate = 1;

	public static void ReportScenarioTime(DateTime scenarioTime, bool authoritative, double rate = 1)
	{
		lock (_scenarioLock)
		{
			var now = DateTime.Now;
			if (!authoritative && now - _authoritativeLastReportAt < TimeSpan.FromSeconds(10))
				return;
			if (authoritative)
			{
				_authoritativeLastReportAt = now;
				// 同じ時刻の繰り返しで進んでいる場合は基準を戻さない。
				// rate=0（一時停止・シーク凍結）は同じ時刻が正しいので受け付ける
				if (rate > 0 && _scenarioRate > 0 && _scenarioTime != null && _lastAuthoritativeReportedTime == scenarioTime)
				{
					_scenarioLastReportAt = now;
					return;
				}
				_lastAuthoritativeReportedTime = scenarioTime;
			}
			if (_scenarioTime is { } current && now - _scenarioLastReportAt < TimeSpan.FromSeconds(10))
			{
				var extrapolated = current + TimeSpan.FromSeconds((now - _scenarioReceivedAt).TotalSeconds * _scenarioRate);
				var behind = extrapolated - scenarioTime;
				// 秒切り捨てや配信遅延の範囲では時刻を戻さない。大きく戻る報告は
				// シーク・再生し直しとして受け付ける。凍結（rate=0）への遷移は即時反映する
				if (rate > 0 && _scenarioRate > 0 && behind > TimeSpan.Zero && behind <= TimeSpan.FromSeconds(2))
				{
					_scenarioLastReportAt = now;
					return;
				}
			}
			_scenarioTime = scenarioTime;
			_scenarioReceivedAt = now;
			_scenarioLastReportAt = now;
			_scenarioRate = Math.Max(0, rate);
		}
	}

	// 電文側（/time.json）を正としたシナリオ現在時刻。観測点ストリームの
	// 配信遅延分古い時刻を表示へ使わないための取得口
	public static DateTime? ScenarioNow()
	{
		lock (_scenarioLock)
		{
			if (_scenarioTime is { } scenario && DateTime.Now - _scenarioLastReportAt < TimeSpan.FromSeconds(10))
				return scenario + TimeSpan.FromSeconds((DateTime.Now - _scenarioReceivedAt).TotalSeconds * _scenarioRate);
		}
		return null;
	}

	// シナリオ時刻が凍結中（rate=0、一時停止・シーク凍結）の場合にその凍結時刻を返す。
	// 凍結中でない、または報告が古い場合は null
	public static DateTime? ScenarioFrozenTime()
	{
		lock (_scenarioLock)
		{
			if (_scenarioTime is { } scenario && _scenarioRate <= 0 && DateTime.Now - _scenarioLastReportAt < TimeSpan.FromSeconds(10))
				return scenario;
		}
		return null;
	}

	private DateTime ApplyDrillClock(DateTime realTime)
	{
		switch (Config.Drill.TimeSyncMode)
		{
			case 2:
				return realTime;
			case 1:
				return realTime.AddSeconds(Config.Drill.ManualTimeOffsetSeconds);
			default:
				lock (_scenarioLock)
				{
					if (_scenarioTime is { } scenario && DateTime.Now - _scenarioLastReportAt < TimeSpan.FromSeconds(10))
						return scenario + TimeSpan.FromSeconds((DateTime.Now - _scenarioReceivedAt).TotalSeconds * _scenarioRate);
				}
				return realTime.AddSeconds(Config.Drill.ManualTimeOffsetSeconds);
		}
	}

	private DateTime LastElapsedTime { get; set; }
	private DateTime LastElapsedLocalTime { get; set; }

	public event Action<DateTime>? TimerElapsed;
	public event Action<DateTime>? DelayedTimerElapsed;

	public TimerService(ILogger<TimerService> logger, KyoshinEewViewerConfiguration config)
	{
		Config = config;
		Logger = logger;
		HttpClient = new HttpClient { Timeout = TimeSpan.FromMilliseconds(1000) };
		HttpClient.DefaultRequestHeaders.TryAddWithoutValidation("UserAgent", "QTDVFallback");

		RegularlyTimer = new Timer(s =>
		{
			var nullableTime = GetNowTime();
			if (nullableTime is { } time)
			{
				Logger.LogDebug("時刻同期を行いました {Time:yyyy/MM/dd HH:mm:ss.fff}", time);
				MainTimer?.UpdateTime(time);
			}
		}, null, TimeSpan.FromMinutes(5), RegularSyncInterval);

		MainTimer = new SecondBasedTimer()
		{
			Offset = TimeSpan.Zero,//TimeSpan.FromMilliseconds(ConfigService.Configuration.Timer.Offset),
			Accuracy = TimeSpan.FromMilliseconds(100),
			BlockingMode = false,
		};

		DelayedTimer = new Timer(s =>
		{
			if (IsDelayedTimerRunning)
				return;

			IsDelayedTimerRunning = true;
			DelayedTimerElapsed?.Invoke(ApplyDrillClock(DelayedTime));
			LastElapsedDelayedTime = DelayedTime;
			LastElapsedDelayedLocalTime = DateTime.Now;
			IsDelayedTimerRunning = false;
		}, null, Timeout.Infinite, Timeout.Infinite);

		MainTimer.Elapsed += t =>
		{
			var delay = TimeSpan.FromMilliseconds(Config.Timer.Offset);
			DelayedTime = t.AddSeconds(-(int)delay.TotalSeconds);
			DelayedTimer.Change(TimeSpan.FromSeconds(delay.TotalSeconds % 1), Timeout.InfiniteTimeSpan);

			LastElapsedTime = t;
			LastElapsedLocalTime = DateTime.Now;

			TimerElapsed?.Invoke(ApplyDrillClock(t));
			return Task.CompletedTask;
		};
	}

	/// <summary>
	/// 定期の時刻同期を今すぐ実行し、以降は通常の間隔で続ける。同期はスレッドプール上で行う
	/// </summary>
	public void SyncTimeNow() => RegularlyTimer.Change(TimeSpan.Zero, RegularSyncInterval);

	public bool Started { get; private set; }
	public void StartMainTimer()
	{
		if (Started)
			return;
		Started = true;
		Logger.LogInformation("初回の時刻同期･メインタイマーを開始します。");
		var time = GetNowTime() ?? DateTime.UtcNow.AddHours(9);
		MainTimer.Start(time);
		Logger.LogInformation("メインタイマーを開始しました。");
	}

	public DateTime? GetNowTime()
	{
		try
		{
			// 訓練専用派生のためNTPへは接続しない（表示時刻は模擬接続のシナリオ時刻を優先）
			if (!Config.NetworkTime.Enable || true)
				return DateTime.UtcNow.AddHours(9);
			
			var count = 0;
			while (true)
			{
				count++;
				var time = GetNetworkTimeWithNtp(Config.NetworkTime.Address);
				if (time != null)
				{
					Logger.LogDebug("時刻同期結果: {Time:yyyy/MM/dd HH:mm:ss.fff}", time);
					return time;
				}
				if (count >= 10)
					throw new Exception("リトライ回数が上限を超えました");
			}
		}
		catch (Exception ex)
		{
			Logger.LogWarning(ex, "NTPによる時刻同期に失敗");
		}

		if (!Config.NetworkTime.EnableFallbackHttp)
			return null;

		// 訓練専用派生のためHTTP時刻取得は無効
		return null;
	}

	/// <summary>
	/// Ntp通信を使用してネットワーク上から時刻を取得します。
	/// </summary>
	/// <param name="hostName">ホスト名</param>
	/// <param name="port">ポート番号 通常はデフォルトのままで構いません。</param>
	/// <param name="timeout">タイムアウト時間(ミリ秒)</param>
	/// <returns>取得された時刻 取得に失敗した場合はnullが返されます。</returns>
	public DateTime? GetNetworkTimeWithNtp(string hostName = "ntp.nict.jp", ushort port = 123, int timeout = 1000)
	{
		try
		{
			// RFC 2030準拠
			var ntpData = new byte[48];

			//特に使用しません
			ntpData[0] = 0b00_100_011;//うるう秒指定子 = 0 (警告なし), バージョン = 4 (SNTP), Mode = 3 (クライアント)


			if (!IPAddress.TryParse(hostName, out var addr))
			{
				var addresses = Dns.GetHostEntry(hostName, AddressFamily.InterNetwork).AddressList;
				addr = addresses[new Random().Next(addresses.Length)];
			}

			DateTime sendedTime, recivedTime;
			var endPoint = new IPEndPoint(addr, port);
			using (var socket = new Socket(endPoint.AddressFamily, SocketType.Dgram, ProtocolType.Udp))
			{
				socket.Connect(endPoint);
				socket.ReceiveTimeout = timeout;

				sendedTime = DateTime.Now;
				socket.Send(ntpData);

				socket.Receive(ntpData);
				recivedTime = DateTime.Now;
			}

			//受信時刻=32 送信時刻=40
			var serverReceivedTime = ToTime(ntpData, 32);
			var serverSendedTime = ToTime(ntpData, 40);

			// (送信から受信までの時間 - 鯖側での受信から送信までの時間) / 2
			var delta = TimeSpan.FromTicks((recivedTime.Ticks - sendedTime.Ticks - (serverSendedTime.Ticks - serverReceivedTime.Ticks)) / 2);
			Logger.LogDebug("同期時間: {SendedTime} サーバー内処理時間: {ServerReceivedTime} 片道の通信時間: {Delta}", recivedTime - sendedTime, serverSendedTime - serverReceivedTime, delta);
			return serverSendedTime + delta;
		}
		catch (SocketException ex)
		{
			Logger.LogWarning(ex, "socket exception");
			return null;
		}
	}

	private static DateTime ToTime(byte[] bytes, ushort offset)
	{
		ulong intPart = SwapEndianness(BitConverter.ToUInt32(bytes, offset));
		ulong fractPart = SwapEndianness(BitConverter.ToUInt32(bytes, offset + 4));

		var milliseconds = (intPart * 1000) + (fractPart * 1000 / 0x100000000L);

		//時間生成
		return new DateTime(1900, 1, 1, 9, 0, 0).AddMilliseconds((long)milliseconds);
	}

	//ビット列を逆にする stackoverflow.com/a/3294698/162671
	internal static uint SwapEndianness(ulong x)
		=> (uint)(((x & 0x000000ff) << 24) +
				  ((x & 0x0000ff00) << 8) +
				  ((x & 0x00ff0000) >> 8) +
				  ((x & 0xff000000) >> 24));
}
