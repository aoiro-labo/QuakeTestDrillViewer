using CommunityToolkit.Mvvm.ComponentModel;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Services.ExternalPublishers.Axis.ApiModels;
using System;
using System.Reactive.Linq;
using System.Threading;
using Microsoft.Extensions.Logging;

namespace KyoshinEewViewer.Services.ExternalPublishers.Axis;

public partial class AxisInformationProvider : ObservableObject
{
	private ILogger Logger { get; }
	private KyoshinEewViewerConfiguration Config { get; }

	private AxisApiClient ApiClient { get; } = new AxisApiClient();
	private AxisWebSocketConnection WebSocketConnection { get; }

	private double BackoffTime { get; set; } = 1;
	private Timer ReconnectTimer { get; }

	[ObservableProperty]
	public partial bool IsConnected { get; private set; }

	/// <summary>
	/// 現時点でこの機能が求められているかどうか<br/>
	/// 求められていない場合接続しない
	/// </summary>
	private bool IsFeatureRequired { get; set; }

	[ObservableProperty]
	public partial string? CurrentStatus { get; private set; } = "待機中";

	public event Action<AxisWebSocketMessage>? MessageReceived;

	public AxisInformationProvider(KyoshinEewViewerConfiguration config, ILogger<AxisInformationProvider> logger)
	{
		Logger = logger;
		Config = config;

		ReconnectTimer = new Timer(_ => TryReconnect(), null, Timeout.Infinite, Timeout.Infinite);

		WebSocketConnection = new AxisWebSocketConnection(ApiClient);
		WebSocketConnection.Connected += () =>
		{
			IsConnected = true;
			CurrentStatus = "接続完了";
			BackoffTime = 1;
		};
		WebSocketConnection.PingCompleted += time =>
		{
			CurrentStatus = $"接続完了 (RTT: {time.TotalMilliseconds:0.0}ms)";
		};
		WebSocketConnection.Error += (message, canRetry) =>
		{
			CurrentStatus = message;

		};
		WebSocketConnection.Disconnected += () =>
		{
			IsConnected = false;
			CurrentStatus = "切断されました";
			if (Config.Drill.EnableAxis)
			{
				CurrentStatus = $"切断されました。{BackoffTime:0}秒後に再接続を行います…";
				ReconnectTimer.Change(TimeSpan.FromSeconds(BackoffTime), Timeout.InfiniteTimeSpan);
			}
		};
		WebSocketConnection.MessageReceived += message =>
		{
			Logger.LogDebug("受信しました: {Channel}", message.Channel);
			MessageReceived?.Invoke(message);
		};

		Observable.CombineLatest(
				Config.Drill.ObservePropertyChanged(x => x.EnableAxis).AsUnitObservable(),
				Config.Drill.ObservePropertyChanged(x => x.MockHost).AsUnitObservable(),
				Config.Drill.ObservePropertyChanged(x => x.MockPort).AsUnitObservable(),
				Config.Drill.AxisEndpoint.ObservePropertyChanged(x => x.Mode).AsUnitObservable(),
				Config.Drill.AxisEndpoint.ObservePropertyChanged(x => x.Host).AsUnitObservable(),
				Config.Drill.AxisEndpoint.ObservePropertyChanged(x => x.Port).AsUnitObservable())
			.Skip(1)
			.Throttle(TimeSpan.FromSeconds(1))
			.SubscribeLoggingErrors(async _ =>
			{
				if (!IsFeatureRequired)
					return;
				await WebSocketConnection.DisconnectAsync();
				IsConnected = false;
				if (Config.Drill.EnableAxis)
					Connect();
				else
					CurrentStatus = "この経路は無効になっています";
			});
	}

	public void Initialize()
	{
		if (IsFeatureRequired)
			return;

		IsFeatureRequired = true;
		if (Config.Drill.EnableAxis)
			Connect();
		else
			CurrentStatus = "この経路は無効になっています";
	}

	private Random Random { get; } = new();
	private void TryReconnect()
	{
		if (!Config.Drill.EnableAxis)
			return;
		// 1.5倍～2.5倍の間で最大1時間までバックオフタイムを伸ばしていく
		BackoffTime = Math.Min(BackoffTime * (1.5 + Random.NextDouble()), 3600);
		Connect();
	}

	private bool IsConnecting { get; set; }
	private async void Connect()
	{
		if (IsConnecting || WebSocketConnection.IsConnected)
			return;
		try
		{
			IsConnecting = true;
			// 有効化
			CurrentStatus = "接続中…";
			ApiClient.BaseUrl = Config.Drill.AxisBaseUrl;
			await WebSocketConnection.ConnectAsync();
		}
		catch (Exception ex)
		{
			Logger.LogError(ex, "接続に失敗しました。");
			CurrentStatus = "接続に失敗しました。自動でリトライされます…";
			ReconnectTimer.Change(TimeSpan.FromSeconds(BackoffTime), Timeout.InfiniteTimeSpan);
			IsConnected = false;
		}
		IsConnecting = false;
	}

	private async void Disconnect()
	{
		try
		{
			CurrentStatus = "切断中…";
			ReconnectTimer.Change(Timeout.Infinite, Timeout.Infinite);
			await WebSocketConnection.DisconnectAsync();
			IsConnected = false;
		}
		catch (Exception ex)
		{
			Logger.LogError(ex, "切断に失敗しました。");
		}
		CurrentStatus = "切断しました";
	}

}
