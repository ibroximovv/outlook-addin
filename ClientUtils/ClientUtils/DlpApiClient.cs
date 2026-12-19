using System.Net;
using System.Net.Http.Headers;
using System.Text;
using CommonUtils;
using CommonUtils.Db;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ClientUtils;

/// <summary>
/// Real: ClientUtils/DlpApiClient.cs — HTTPS REST, port 3501, SPKI pinning (CertificatePinning.cs).
///
///  * https:// + SPKI pinning (CertificatePinning): server sertifikati public key'ining SHA-256 si
///    AgentInfo.ServerSpkiSha256 ro'yxatida bo'lmasa, hatto ishonchli CA imzolagan bo'lsa ham rad etiladi.
///  * Auth: v1 yo'llari (/api/client/...), chunki serverda v3 (/api/v3/client/...) o'chiq.
///  * Authorization sarlavhasi: xom JWT, "Bearer" so'zisiz (realdagidek).
/// </summary>
public class DlpApiClient
{
    // Bitta HttpClient qayta ishlatiladi — har so'rovda yangisini ochish socket'larni tugatib qo'yadi.
    private readonly HttpClient _http;
    private readonly string _host;

    /// <summary>401 kelganda — agent qayta ro'yxatdan o'tishi kerak.</summary>
    public event Action Unauthorized;

    // Server manzili bilan klient: barcha REST so'rovlar https://<host>:3501/ ga boradi.
    // O'zgarish sababi: real server 3501 da FAQAT HTTPS qabul qiladi (agent-auth.md §6; http:// ulanishni uzib yuboradi).
    // Sertifikati self-signed (CN=Datagaze) — Windows unga ishonmaydi, shuning uchun handler'da o'zimizning tekshiruv: SPKI pinning.
    public DlpApiClient(string host)
    {
        _host = host;
        // HttpLoggingHandler har bir so'rov/javobni http.log ga yozadi, keyin pinning handler'ga uzatadi.
        _http = new HttpClient(new HttpLoggingHandler(CertificatePinning.CreateHandler()))
        {
            BaseAddress = new Uri($"https://{host}:{AgentInfo.ApiPort}/"),
            Timeout = TimeSpan.FromSeconds(30)
        };
    }

    // Qaysi serverga ulanganini tashqaridan bilish uchun.
    public string Host => _host;

    // ------------------------------------------------------------------ health (plain HTTP :3504)

    // Server tirikmi? Natija IsServerHealthy ga yoziladi va barcha blockIfOffline qarorlari shunga bog'liq.
    public static async Task<bool> HealthCheckAsync(string host)
    {
        try
        {
            // 3504 — oddiy HTTP qoldi: real server bu portda HTTP ham, HTTPS ham javob beradi; health'da maxfiy ma'lumot yo'q.
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var json = await http.GetStringAsync($"http://{host}:{AgentInfo.HealthCheckPort}/health");
            var h = JsonConvert.DeserializeObject<HealthResponse>(json);
            return h != null && h.Status;
        }
        catch
        {
            return false;
        }
    }

    // ------------------------------------------------------------------ register / config

    // Qurilma ma'lumotlarini yuborib token oladi (POST /api/client/create — v1, tokensiz yagona route).
    // O'zgarish sababi: serverda v3 o'chiq. v3 da edi: POST /api/v3/client/create.
    public async Task<RegisterResponse> RegisterAsync(RegisterRequest req)
    {
        var body = new StringContent(JsonConvert.SerializeObject(req), Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync("api/client/create", body);
        var text = await resp.Content.ReadAsStringAsync();
        // Faqat 500 (litsenziya yaroqsiz) / 503 (disk to'la) kabi holatlar shu yerga tushadi — v1 qolganini 200 bilan qaytaradi.
        // v3 da bu yerda 400/409/422 ham exception bo'lardi.
        if (!resp.IsSuccessStatusCode) throw new HttpRequestException($"register: HTTP {(int)resp.StatusCode} {text}");
        // Javob tanasini logga yozamiz: v1 da xato ham 200 bilan keladi, sababi faqat shu matnda ko'rinadi.
        // Token logga TO'LIQ yozilmaydi — u parol bilan teng (kimning qo'lida bo'lsa, o'sha agent nomidan gapiradi).
        DB.WriteLog($"register: HTTP {(int)resp.StatusCode} {MaskToken(text)}");
        return JsonConvert.DeserializeObject<RegisterResponse>(text);
    }

    // Javob matnidagi tokenning faqat dastlabki 20 belgisini qoldiradi: "token":"eyJhbGciOiJIUzI1NiIs…".
    private static string MaskToken(string json)
    {
        return System.Text.RegularExpressions.Regex.Replace(json ?? "", "\"token\"\\s*:\\s*\"([^\"]{0,20})[^\"]*\"",
            m => $"\"token\":\"{m.Groups[1].Value}…\"");
    }

    /// <summary>GET /api/client/config — policy JSON'ini xom holda qaytaradi (keshlash uchun).</summary>
    // Policy'ni xom JSON holida oladi — keshga aynan shu matn saqlanadi. 401 bo'lsa Unauthorized hodisasi.
    // O'zgarish sababi: v3 o'chiq. v3 da edi: GET /api/v3/client/config.
    // Diqqat: v1 dagi aniq yo'l agent-auth.md da yozilmagan ("Config Manager" hujjatiga havola) — 404 kelsa, birinchi shu yerni tekshiring.
    public async Task<string> GetConfigAsync()
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "api/client/config");
        AddAuth(req);
        using var resp = await _http.SendAsync(req);
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { Unauthorized?.Invoke(); return null; }
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync();
    }

    // ------------------------------------------------------------------ send cycle

    /// <summary>
    /// JSON kanal: {"Data":[...]}. Real: faqat JSON post'lar qayta uriniladi —
    /// 3 urinish, 1 s / 2 s kutish (5xx bo'lsa 4 s); 401 -> qayta ro'yxatdan o'tish.
    /// </summary>
    // Send cycle'ning JSON kanallari (log) uchun. Vaqtinchalik tarmoq xatolarida 3 marta qayta urinadi.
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
                await Task.Delay(last.Status >= 500 ? (attempt == 1 ? 4000 : delays[attempt]) : delays[attempt]);
            }
            catch (Exception ex)
            {
                last = new ApiResult { Success = false, Status = 0, Raw = ex.Message };
                if (attempt < 2) await Task.Delay(delays[attempt]);
            }
        }
        return last;
    }

    /// <summary>
    /// Multipart kanal: userData (JSON {"Data":[...]}), isBlocked, files.
    /// Real: multipart post'lar QAYTA URINILMAYDI — qatorlar jadvalda qoladi va keyingi siklda yana yuboriladi.
    /// </summary>
    // Fayl bilan keladigan kanallar (email) uchun: JSON + fayllarni bitta so'rovda yuboradi.
    // files: Path — diskdan o'qiladigan fayl, Name — multipart'dagi filename.
    // Ular ataylab alohida: email'da server filename'ni Files[].Id bilan solishtiradi, diskdagi nom esa boshqacha bo'lishi mumkin.
    public Task<ApiResult> PostMultipartAsync(string channel, object rows, bool isBlocked, IEnumerable<(string Path, string Name)> files) =>
        SendMultipartAsync(channel, JsonConvert.SerializeObject(new { Data = rows }), isBlocked, files, default);

    /// <summary>
    /// REALTIME multipart: bitta yozuv, userData = OBYEKTNING O'ZI ({"DateTime":...,"From":...}), {"Data":[...]} EMAS.
    /// Manba: Postman "DLP Agent API — v1" — "realtime = one record, batch = {"Data":[...]}", server rejimni
    /// konvertdan aniqlaydi. Oldin Outlook xati ham {"Data":[...]} bilan ketardi — server uni batch deb qabul qilib,
    /// javobda doim bir xil {"success":true,"block":false} qaytarardi (ikki xil xatga ETag ham bir xil edi).
    /// ct: chaqiruvchi o'z muddatini beradi (HttpClient'ning 30 s Timeout'i realtime uchun juda uzun).
    /// </summary>
    public Task<ApiResult> PostMultipartRealtimeAsync(string channel, object record, bool isBlocked, IEnumerable<(string Path, string Name)> files, CancellationToken ct = default) =>
        SendMultipartAsync(channel, JsonConvert.SerializeObject(record), isBlocked, files, ct);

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
                // Diskda yo'q fayl o'tkazib yuboriladi (masalan qo'lda o'chirilgan) — so'rov baribir ketadi.
                foreach (var (path, name) in files.Where(f => File.Exists(f.Path)))
                {
                    var s = File.OpenRead(path);
                    streams.Add(s);
                    var part = new StreamContent(s);
                    part.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                    // Hamma fayl bir xil "files" maydoni bilan (ro'yxat bo'lib) ketadi; ularni filename ajratadi.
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

    // ------------------------------------------------------------------ helpers

    // Har bir so'rovga keshdagi auth key'ni qo'shadi (kalit bo'lmasa so'rov kalitsiz ketadi -> server 401).
    private static void AddAuth(HttpRequestMessage req)
    {
        var key = AgentConfiguration.AuthKey;
        if (!string.IsNullOrEmpty(key))
            Auth.AgentAuth.ApplyAuthHeader(req, key);
    }

    // HTTP javobini ApiResult ga aylantiradi: status, success va errors[] (ServerRejected holatini aniqlash uchun).
    private static async Task<ApiResult> ToResult(HttpResponseMessage resp)
    {
        var raw = await resp.Content.ReadAsStringAsync();
        var r = new ApiResult { Status = (int)resp.StatusCode, Raw = raw };
        try
        {
            var j = JObject.Parse(raw);
            r.Success = j.Value<bool?>("success") ?? false;
            // Real server xatolari obyekt: {"field":"/Data/0","message":"must have required property 'Icon'",...}.
            // Ixcham "maydon: xabar" ko'rinishiga keltiramiz — logda har biri bitta qator bo'lsin (oldin ko'p qatorli JSON chiqardi).
            // Mock esa oddiy satr qaytaradi — u o'zgarishsiz olinadi.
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
