using KyoshinEewViewer.Core;
using KyoshinEewViewer.Services.ExternalPublishers.Axis.ApiModels;
using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace KyoshinEewViewer.Services.ExternalPublishers.Axis;

public class AxisApiClient
{
	private HttpClient HttpClient { get; } = new HttpClient();

	public string? Jwt { get; set; } = "drill-mock";
	public string BaseUrl { get; set; } = "http://127.0.0.1:8765";

	public AxisApiClient()
	{
		HttpClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"QTDV_{Utils.Version}");
	}

	public async Task<string[]> GetServers()
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, BaseUrl + "/axis/api/server/list/");
		request.Headers.Add("Authorization", "Bearer " + Jwt);

		using var response = await HttpClient.SendAsync(request);
		if (!response.IsSuccessStatusCode)
			throw new Exception("サーバー一覧の取得に失敗しました");

		var json = await response.Content.ReadAsStringAsync();
		var servers = JsonSerializer.Deserialize<GetServersResponse>(json);
		if (servers == null)
			throw new Exception("レスポンスのパースに失敗しました");

		return servers.Servers ?? throw new Exception("サーバー一覧が取得できません");
	}

}
