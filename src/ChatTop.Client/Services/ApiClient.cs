using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;

namespace ChatTop.Client.Services;

public sealed class ApiResult
{
    public bool Ok { get; init; }
    public int Status { get; init; }
    public string Error { get; init; } = "";
    public JsonElement Data { get; init; }

    public string Str(string name)
        => Data.ValueKind == JsonValueKind.Object && Data.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? "" : "";

    public bool Bool(string name)
        => Data.ValueKind == JsonValueKind.Object && Data.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    public int Int(string name)
        => Data.ValueKind == JsonValueKind.Object && Data.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
            ? v.GetInt32() : 0;

    public List<string> StrList(string name)
    {
        var list = new List<string>();
        if (Data.ValueKind != JsonValueKind.Object || !Data.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var item in arr.EnumerateArray())
            if (item.ValueKind == JsonValueKind.String) list.Add(item.GetString() ?? "");
        return list;
    }
}

public sealed class ApiClient
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(25) };
    private readonly AppConfig _cfg;

    public string? Token { get; set; }

    public ApiClient(AppConfig cfg) => _cfg = cfg;

    public string BaseUrl => _cfg.ServerUrl;

    public string WsUrl => _cfg.ServerUrl.Replace("https://", "wss://").Replace("http://", "ws://") + "/ws?token=" + Uri.EscapeDataString(Token ?? "");

    public Task<ApiResult> PostAsync(string path, object? body = null) => SendAsync(HttpMethod.Post, path, body);

    public Task<ApiResult> GetAsync(string path) => SendAsync(HttpMethod.Get, path, null);

    private async Task<ApiResult> SendAsync(HttpMethod method, string path, object? body)
    {
        try
        {
            using var req = new HttpRequestMessage(method, _cfg.ServerUrl + path);
            if (!string.IsNullOrEmpty(Token))
                req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Token);
            if (body is not null)
                req.Content = JsonContent.Create(body);

            using var res = await _http.SendAsync(req);
            var text = await res.Content.ReadAsStringAsync();

            using var doc = string.IsNullOrWhiteSpace(text) ? JsonDocument.Parse("{}") : JsonDocument.Parse(text);
            var root = doc.RootElement.Clone();
            var ok = res.IsSuccessStatusCode;
            var error = "";
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.String)
                error = err.GetString() ?? "";

            return new ApiResult { Ok = ok, Status = (int)res.StatusCode, Error = error, Data = root };
        }
        catch (Exception ex)
        {
            using var empty = JsonDocument.Parse("{}");
            return new ApiResult { Ok = false, Status = 0, Error = "连不上服务器：" + ex.Message, Data = empty.RootElement.Clone() };
        }
    }
}
