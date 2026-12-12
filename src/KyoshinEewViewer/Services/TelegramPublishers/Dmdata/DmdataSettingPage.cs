using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using DmdataSharp.Redundancy;
using KyoshinEewViewer.Core;
using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Series;
using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace KyoshinEewViewer.Services.TelegramPublishers.Dmdata;

public partial class DmdataSettingPage : ObservableObject, ISettingPage
{
	public bool IsVisible => true;

	public string? Icon => null;

	public string Title => "DM-D.S.S";
	public bool IsDrillMode => true;

	public Control DisplayControl => new DmdataPage() { DataContext = this };

	public ISettingPage[] SubPages => [];

	private ILogger Logger { get; }
	public DmdataRedundantTelegramPublisher DmdataRedundantTelegramPublisher { get; }
	public KyoshinEewViewerConfiguration Config { get; }


	[ObservableProperty]
	public partial string DmdataStatusString { get; set; } = "模擬接続先からDM-D.S.S形式の電文を受け取ります";


	public DmdataSettingPage(
		ILogger<DmdataSettingPage> logger,
		DmdataRedundantTelegramPublisher dmdataTelegramPublisher,
		KyoshinEewViewerConfiguration config)
	{
		Logger = logger;
		Config = config;
		DmdataRedundantTelegramPublisher = dmdataTelegramPublisher;

		UpdateDmdataStatus();
		Config.Drill.ObservePropertyChanged(x => x.EnableDmdata)
			.SubscribeLoggingErrors(_ => UpdateDmdataStatus());
		
		// WebSocket接続状態を監視
		DmdataRedundantTelegramPublisher.ObservePropertyChanged(x => x.RedundancyStatus)
			.SubscribeLoggingErrors(status =>
			{
				IsWebSocketConnected = status == RedundancyStatus.FullyConnected || 
				                      status == RedundancyStatus.PartiallyConnected;
			});
	}

	/// <summary>
	/// WebSocket接続を即座に再接続します
	/// </summary>
	public async Task ReconnectImmediately()
	{
		try
		{
			await DmdataRedundantTelegramPublisher.ReconnectImmediatelyAsync();
			DmdataStatusString = "再接続を開始しました";
		}
		catch (Exception ex)
		{
			Logger.LogError(ex, "即時再接続に失敗しました");
			DmdataStatusString = "再接続に失敗しました";
		}
	}

	/// <summary>
	/// WebSocketが接続されているかどうかを取得します
	/// </summary>
	[ObservableProperty]
	public partial bool IsWebSocketConnected { get; private set; }

	private void UpdateDmdataStatus()
	{
		DmdataStatusString = Config.Drill.EnableDmdata
			? "模擬接続先からDM-D.S.S形式の電文を受け取ります"
			: "この経路は無効になっています";
	}
}
