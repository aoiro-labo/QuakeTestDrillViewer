using KyoshinEewViewer.JmaXmlParser;
using KyoshinEewViewer.Series.Earthquake.Models;
using KyoshinEewViewer.Series.Earthquake.Services;
using KyoshinEewViewer.Services.TelegramPublishers;
using KyoshinMonitorLib;
using System.Text;

namespace KyoshinEewViewer.Tests.Series.Earthquake;

/// <summary>
/// 震度速報から震源・震度に関する情報への更新で最大震度等が追随することを検証する
/// </summary>
public class EarthquakeEventSyncTests
{
	private sealed class KeyedTelegram(string key) : Telegram(key, "title", "TEST", DateTime.UnixEpoch)
	{
		public override Task<Stream> GetBodyAsync() => throw new NotSupportedException();
		public override void Cleanup() { }
	}

	private static string Report(string title, string reportTime, string body)
		=> $"""
			<?xml version="1.0" encoding="UTF-8"?>
			<Report xmlns="http://xml.kishou.go.jp/jmaxml1/" xmlns:jmx="http://xml.kishou.go.jp/jmaxml1/">
				<Control>
					<Title>{title}</Title>
					<DateTime>2026-01-01T03:05:10Z</DateTime>
					<Status>訓練</Status>
					<EditorialOffice>Yuresou（疑似電文）</EditorialOffice>
					<PublishingOffice>Yuresou</PublishingOffice>
				</Control>
				<Head xmlns="http://xml.kishou.go.jp/jmaxml1/informationBasis1/">
					<Title>{title}</Title>
					<ReportDateTime>{reportTime}</ReportDateTime>
					<TargetDateTime>2026-01-01T12:00:00+09:00</TargetDateTime>
					<EventID>20260101120000</EventID>
					<InfoType>発表</InfoType>
					<Headline><Text>見出し文</Text></Headline>
				</Head>
				<Body xmlns="http://xml.kishou.go.jp/jmaxml1/body/seismology1/" xmlns:jmx_eb="http://xml.kishou.go.jp/jmaxml1/elementBasis1/">
					{body}
				</Body>
			</Report>
			""";

	private const string Earthquake = """
		<Earthquake>
			<OriginTime>2026-01-01T12:00:00+09:00</OriginTime>
			<ArrivalTime>2026-01-01T12:00:03+09:00</ArrivalTime>
			<Hypocenter>
				<Area>
					<Name>テスト地方</Name>
					<Code type="震央地名">495</Code>
					<jmx_eb:Coordinate description="北緯３５．２度　東経１３７．０度　深さ　１０ｋｍ">+35.2+137.0-10000/</jmx_eb:Coordinate>
				</Area>
			</Hypocenter>
			<jmx_eb:Magnitude type="Mj" description="Ｍ６．８">6.8</jmx_eb:Magnitude>
		</Earthquake>
		""";

	private static string Intensity(string maxInt) => $"""
		<Intensity>
			<Observation>
				<MaxInt>{maxInt}</MaxInt>
				<Pref>
					<Name>テスト県</Name><Code>23</Code><MaxInt>{maxInt}</MaxInt>
					<Area>
						<Name>テスト県西部</Name><Code>250</Code><MaxInt>{maxInt}</MaxInt>
						<City>
							<Name>テスト市</Name><Code>2320100</Code><MaxInt>{maxInt}</MaxInt>
							<IntensityStation><Name>テスト市役所</Name><Code>2320100</Code><Int>{maxInt}</Int></IntensityStation>
						</City>
					</Area>
				</Pref>
			</Observation>
		</Intensity>
		""";

	private const string TsunamiComment = """
		<Comments>
			<ForecastComment codeType="固定付加文"><Text>この地震による津波の心配はありません。</Text><Code>0215</Code></ForecastComment>
		</Comments>
		""";

	private const string EewComment = """
		<Comments>
			<ForecastComment codeType="固定付加文"><Text>この地震による津波の心配はありません。
		この地震について、緊急地震速報を発表しています。</Text><Code>0215 0241</Code></ForecastComment>
		</Comments>
		""";

	private static string Sokuhou() => Report("震度速報", "2026-01-01T12:01:30+09:00", Intensity("6-"));
	private static string Hypocenter() => Report("震源に関する情報", "2026-01-01T12:03:30+09:00", Earthquake + TsunamiComment);
	private static string Detail() => Report("震源・震度に関する情報", "2026-01-01T12:05:30+09:00", Earthquake + Intensity("7") + EewComment);

	private static void Process(EarthquakeEvent evt, string key, string xml)
		=> evt.ProcessTelegram(new KeyedTelegram(key), JmaXml.Read<EarthquakeFragmentView>(Encoding.UTF8.GetBytes(xml)));

	[Fact(DisplayName = "震度速報→震源情報→震源・震度情報で最大震度が更新される")]
	public void IntensityUpdatesFromSokuhouToDetail()
	{
		var evt = new EarthquakeEvent("20260101120000");

		Process(evt, "51-1", Sokuhou());
		Assert.Equal(JmaIntensity.Int6Lower, evt.Intensity);
		Assert.True(evt.IsSokuhou);

		Process(evt, "52-1", Hypocenter());
		Assert.Equal(JmaIntensity.Int6Lower, evt.Intensity);
		Assert.Equal(6.8f, evt.Magnitude);

		Process(evt, "53-1", Detail());
		Assert.Equal(JmaIntensity.Int7, evt.Intensity);
		Assert.False(evt.IsSokuhou);
		Assert.True(evt.IsDetailIntensityApplied);
		Assert.Contains("緊急地震速報を発表しています", evt.Comment);
	}

	[Fact(DisplayName = "震度速報が震源・震度情報より後に届いても最大震度とコメントが巻き戻らない")]
	public void LateSokuhouDoesNotOverwriteDetail()
	{
		var evt = new EarthquakeEvent("20260101120000");

		Process(evt, "53-1", Detail());
		Assert.Equal(JmaIntensity.Int7, evt.Intensity);

		// 履歴再取得や経路の遅延で古い震度速報が後から届く場合
		Process(evt, "51-1", Sokuhou());
		Assert.Equal(JmaIntensity.Int7, evt.Intensity);
		Assert.False(evt.IsSokuhou);
		Assert.Contains("緊急地震速報を発表しています", evt.Comment);
	}

	[Fact(DisplayName = "同じ電文が重複して届いても一度だけ処理される")]
	public void DuplicateTelegramIsIgnored()
	{
		var evt = new EarthquakeEvent("20260101120000");

		Process(evt, "53-1", Detail());
		Process(evt, "53-1", Detail());

		Assert.Single(evt.Fragments);
		Assert.Equal(JmaIntensity.Int7, evt.Intensity);
	}
}
