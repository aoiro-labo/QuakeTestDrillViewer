using KyoshinEewViewer.Core.Models;
using KyoshinEewViewer.Series.KyoshinMonitor.Services;
using KyoshinEewViewer.Series.KyoshinMonitor.Services.Eew;
using KyoshinEewViewer.Services;
using Microsoft.Extensions.Logging.Abstractions;
using System.Reflection;

namespace KyoshinEewViewer.Tests.Services;

// TimerService のシナリオ時刻は静的に共有されるため、他のテストと並行に走らせない
[CollectionDefinition("TimerServiceScenario", DisableParallelization = true)]
public class TimerServiceScenarioCollection;

/// <summary>
/// シナリオ時刻の凍結（rate=0）で表示時刻が進まないことを検証する
/// </summary>
[Collection("TimerServiceScenario")]
public class TimerServiceScenarioFreezeTests
{
	[Fact(DisplayName = "rate=0で凍結中はTimerServiceと強震モニタ監視のCurrentDisplayTimeが進まない")]
	public async Task 凍結中はCurrentDisplayTimeが進まない()
	{
		var config = new KyoshinEewViewerConfiguration();
		var timerService = new TimerService(NullLogger<TimerService>.Instance, config);
		var controller = new EewController(
			NullLogger<EewController>.Instance,
			null!,
			config,
			new SoundPlayerService(config, NullLogger<SoundPlayerService>.Instance),
			new WorkflowService(NullLogger<WorkflowService>.Instance));
		var watcher = new KyoshinMonitorWatchService(
			NullLogger<KyoshinMonitorWatchService>.Instance,
			config,
			controller,
			new ObservationPointsUpdateService(NullLogger<ObservationPointsUpdateService>.Instance, config));

		var frozen = new DateTime(2026, 1, 1, 12, 0, 0);
		// 凍結直前の遅延タイマーで凍結時刻を受け取った状態にする。
		// このあと遅延タイマーの時刻が変わらないため Stopwatch は再起動されず、
		// そのままでは実時間の経過分だけ CurrentDisplayTime が進んでしまう
		typeof(KyoshinMonitorWatchService)
			.GetProperty("LastElapsedDelayedTime", BindingFlags.Instance | BindingFlags.NonPublic)!
			.SetValue(watcher, frozen);

		try
		{
			TimerService.ReportScenarioTime(frozen.AddSeconds(-10), authoritative: true, rate: 1);
			TimerService.ReportScenarioTime(frozen, authoritative: true, rate: 0);

			var watcherFirst = watcher.CurrentDisplayTime;
			var timerFirst = timerService.CurrentDisplayTime;
			await Task.Delay(350);

			Assert.Equal(frozen, watcherFirst);
			Assert.Equal(watcherFirst, watcher.CurrentDisplayTime);
			Assert.Equal(frozen, timerFirst);
			Assert.Equal(timerFirst, timerService.CurrentDisplayTime);
		}
		finally
		{
			// 静的なシナリオ時刻を実時刻相当へ戻し、他のテストへ凍結を持ち越さない
			TimerService.ReportScenarioTime(DateTime.Now, authoritative: true, rate: 1);
		}
	}
}
