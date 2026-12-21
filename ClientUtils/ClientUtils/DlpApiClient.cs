using System.Net;
using System.Net.Http.Headers;
using System.Text;
using CommonUtils;
using CommonUtils.Db;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ClientUtils;

/// <summary>
/// Real: ClientUtils/DlpApiClient.cs — HTTPS REST, port 3501, SPKI pinning, v1 yo'llari (/api/client/...),
/// Authorization: xom JWT ("Bearer" so'zisiz).
/// </summary>
public class DlpApiClient
{
    private readonly HttpClient _http;

    // 401 — agent qayta ro'yxatdan o'tishi kerak.
    public event Action Unauthorized;

    public DlpApiClient(string host)
    {
        _http = new HttpClient(CertificatePinning.CreateHandler())
        {
            BaseAddress = new Uri($"https://{host}:{AgentInfo.ApiPort}/"),
            Timeout = TimeSpan.FromSeconds(30)
        };
    }

    // GET /health (oddiy HTTP :3504) -> {"status":true}.
    public static async Task<bool> HealthCheckAsync(string host)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var json = await http.GetStringAsync($"http://{host}:{AgentInfo.HealthCheckPort}/health");
            return JsonConvert.DeserializeObject<HealthResponse>(json)?.Status == true;
        }
        catch
        {
            return false;
        }
    }

    // POST /api/client/create — tokensiz yagona route.
    public async Task<RegisterResponse> RegisterAsync(RegisterRequest req)
    {
        var body = new StringContent(JsonConvert.SerializeObject(req), Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync("api/client/create", body);
        var text = await resp.Content.ReadAsStringAsync();
        // v1 xatolarning ko'pini ham 200 bilan qaytaradi; bu yerga faqat 500 (litsenziya) / 503 (disk to'la) kabilar tushadi.
        if (!resp.IsSuccessStatusCode) throw new HttpRequestException($"register: HTTP {(int)resp.StatusCode} {text}");
        DB.WriteLog($"register: HTTP {(int)resp.StatusCode} {MaskToken(text)}");
        return JsonConvert.DeserializeObject<RegisterResponse>(text);
    }

    // Token parol bilan teng — logda faqat dastlabki 20 belgisi qoladi.
    private static string MaskToken(string json) =>
        System.Text.RegularExpressions.Regex.Replace(json ?? "", "\"token\"\\s*:\\s*\"([^\"]{0,20})[^\"]*\"", m => $"\"token\":\"{m.Groups[1].Value}…\"");

    // GET /api/client/config — policy xom JSON holida (keshga aynan shu matn saqlanadi).
    public async Task<string> GetConfigAsync()
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "api/client/config");
        AddAuth(req);
        using var resp = await _http.SendAsync(req);
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { Unauthorized?.Invoke(); return null; }
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync();
    }

    // JSON kanal: {"Data":[...]}. Real: 3 urinish, 1 s / 2 s kutish (5xx bo'lsa 4 s).
    public async Task<ApiResult> PostJsonAsync(string channel, object rows)
    {
        var payload = JsonConvert.SerializeObject(new { Data = rows });
        if (Encoding.UTF8.GetByteCount(payload) > 8 * 1024 * 1024)
            return new ApiResult { Success = false, Status = 0, Raw = "JSON body 8 MiB dan katta" };

        ApiResult last = null;
        int[] delays = { 1000, 2000 };
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, $"api/client/data/{channel}")
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json"),
                };
                AddAuth(req);
                using var resp = await _http.SendAsync(req);
                last = await ToResult(resp);
                if (last.Status == 401) { Unauthorized?.Invoke(); return last; }
                if (last.Status >= 200 && last.Status < 300) return last;
                if (attempt == 2) break;
                await Task.Delay(last.Status >= 500 && attempt == 1 ? 4000 : delays[attempt]);
            }
            catch (Exception ex)
            {
                last = new ApiResult { Success = false, Status = 0, Raw = ex.Message };
                if (attempt < 2) await Task.Delay(delays[attempt]);
            }
        }
        return last;
    }

    // Batch (send cycle): userData = {"Data":[...]}. Qayta urinilmaydi — qatorlar keyingi siklda yana yuboriladi.
    public Task<ApiResult> PostMultipartAsync(string channel, object rows, bool isBlocked, IEnumerable<(string Path, string Name)> files) =>
        SendMultipartAsync(channel, JsonConvert.SerializeObject(new { Data = rows }), isBlocked, files, default);

    // Realtime (Outlook xati darhol): userData = bitta obyektning o'zi. {"Data":[...]} kelsa server uni batch deb
    // oladi va qaror bermaydi (doim block=false).
    public Task<ApiResult> PostMultipartRealtimeAsync(string channel, object record, bool isBlocked, IEnumerable<(string Path, string Name)> files, CancellationToken ct) =>
        SendMultipartAsync(channel, JsonConvert.SerializeObject(record), isBlocked, files, ct);

    // files: Path — diskdagi fayl, Name — multipart filename (server uni Files[].Id bilan solishtiradi).
    private async Task<ApiResult> SendMultipartAsync(string channel, string userDataJson, bool isBlocked, IEnumerable<(string Path, string Name)> files, CancellationToken ct)
    {
        try
        {
            using var form = new MultipartFormDataContent();
            form.Add(new StringContent(userDataJson, Encoding.UTF8), "userData");
            form.Add(new StringContent(isBlocked ? "true" : "false"), "isBlocked");
            var streams = new List<Stream>();
            try
            {
                // Diskda yo'q fayl o'tkazib yuboriladi.
                foreach (var (path, name) in files.Where(f => File.Exists(f.Path)))
                {
                    var s = File.OpenRead(path);
                    streams.Add(s);
                    var part = new StreamContent(s);
                    part.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                    form.Add(part, "files", name);
                }

                using var req = new HttpRequestMessage(HttpMethod.Post, $"api/client/data/{channel}") { Content = form };
                AddAuth(req);
                using var resp = await _http.SendAsync(req, ct);
                var r = await ToResult(resp);
                if (r.Status == 401) Unauthorized?.Invoke();
                return r;
            }
            finally
            {
                foreach (var s in streams) s.Dispose();
            }
        }
        catch (Exception ex)
        {
            return new ApiResult { Success = false, Status = 0, Raw = ex.Message };
        }
    }

    // Xom token, "Bearer" yo'q. Kalit bo'lmasa so'rov kalitsiz ketadi -> 401.
    private static void AddAuth(HttpRequestMessage req)
    {
        var key = AgentConfiguration.AuthKey;
        if (!string.IsNullOrEmpty(key))
            req.Headers.TryAddWithoutValidation("Authorization", key);
    }

    private static async Task<ApiResult> ToResult(HttpResponseMessage resp)
    {
        var raw = await resp.Content.ReadAsStringAsync();
        var r = new ApiResult { Status = (int)resp.StatusCode, Raw = raw };
        try
        {
            var j = JObject.Parse(raw);
            r.Success = j.Value<bool?>("success") ?? false;
            // {"field":"/Data/0","message":"..."} -> "maydon: xabar" (logda bitta qator).
            if (j["errors"] is JArray errs)
                r.Errors = errs.Select(e => e is JObject o
                    ? $"{o.Value<string>("field")}: {o.Value<string>("message")}"
                    : e.ToString()).ToList();
        }
        catch
        {
            r.Success = false;
        }
        return r;
    }
}
