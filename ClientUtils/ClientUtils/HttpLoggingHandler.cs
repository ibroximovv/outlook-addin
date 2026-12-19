using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using CommonUtils.Db;

namespace ClientUtils;

/// <summary>
/// Agent -> backend o'rtasidagi HAR BIR so'rov va javobni yozib boradi (diagnostika uchun). Ikki joyga:
///   * DB: core.dll -> HttpLog jadvali (Time, Method, Url, Status, DurationMs, Request, Response)
///   * Event Viewer: Windows Logs -> Application, source "ProFlowMock", Event ID 4000
/// DB ishlamasa — zaxira matnli fayl: %APPDATA%\ProFlowMock\Temp\Datagaze\&lt;Y&gt;\&lt;M&gt;\&lt;D&gt;\http.log
///
/// Nega DelegatingHandler: HttpClient so'rovni yuborishdan oldin uni "handler"lar zanjiridan o'tkazadi.
/// Bu klass zanjirning bir halqasi: so'rovni ko'radi -> keyingi halqaga (pinning handler -> tarmoq) beradi ->
/// javobni ko'radi -> chaqiruvchiga qaytaradi. Shuning uchun /create, /config, data/* — hammasi bitta joydan o'tadi.
///
/// Nega Fiddler emas: server HTTPS + SPKI pinning. Fiddler o'z sertifikatini qo'yadi, pinning uni rad etadi.
/// Nega Log jadvali emas: Log jadvali serverga 'log' kanali bilan ketadi — o'sha so'rov yana Log'ga tushib,
/// cheksiz aylanish bo'lardi. HttpLog esa Channels ro'yxatida yo'q, serverga yuborilmaydi.
/// </summary>
public class HttpLoggingHandler : DelegatingHandler
{
    // false qilinsa log yozilmaydi (handler zanjirda qoladi, lekin shunchaki o'tkazib yuboradi).
    public static bool Enabled { get; set; } = true;

    // Bitta tana logda shundan uzun bo'lsa qirqiladi (masalan katta Log batch'i).
    private const int MaxBodyChars = 20_000;

    // Javob sarlavhalaridan faqat foydalilari. Qolganlari (CSP, X-Frame-Options, HSTS...) — Express/helmet'ning
    // standart xavfsizlik sarlavhalari, har javobda bir xil va logni shovqin bilan to'ldiradi.
    private static readonly HashSet<string> UsefulResponseHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Content-Type", "Content-Length", "X-Request-ID", "Location", "Retry-After",
    };

    public HttpLoggingHandler(HttpMessageHandler inner) : base(inner) { }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (!Enabled) return await base.SendAsync(request, ct);

        var method = request.Method.Method;
        var url = request.RequestUri?.ToString();
        var sw = Stopwatch.StartNew();

        var req = new StringBuilder();
        AppendHeaders(req, request.Headers, null);
        if (request.Content != null)
        {
            AppendHeaders(req, request.Content.Headers, null);
            req.AppendLine();
            req.Append(await DescribeContent(request.Content));
        }

        HttpResponseMessage response;
        try
        {
            response = await base.SendAsync(request, ct);
        }
        catch (Exception ex)
        {
            // Javob kelmadi (ulanib bo'lmadi, timeout, TLS/pinning xatosi) — status 0.
            DB.WriteHttpLog(method, url, 0, sw.ElapsedMilliseconds, req.ToString(), $"{ex.GetType().Name}: {ex.Message}");
            throw;
        }

        var resp = new StringBuilder();
        AppendHeaders(resp, response.Headers, UsefulResponseHeaders);
        AppendHeaders(resp, response.Content.Headers, UsefulResponseHeaders);
        resp.AppendLine();
        // LoadIntoBufferAsync: javob tanasi xotiraga olinadi, shuning uchun biz o'qiganimizdan keyin
        // chaqiruvchi (ToResult, GetConfigAsync...) uni yana boshidan o'qiy oladi.
        await response.Content.LoadIntoBufferAsync();
        resp.Append(Cut(MaskToken(await response.Content.ReadAsStringAsync(ct))));

        DB.WriteHttpLog(method, url, (int)response.StatusCode, sw.ElapsedMilliseconds, req.ToString(), resp.ToString());
        return response;
    }

    // So'rov tanasini matn qiladi. Multipart'da fayl baytlarini O'QIMAYMIZ: StreamContent oqimini o'qisak,
    // u oxiriga yetib qoladi va serverga bo'sh fayl ketadi. Fayl uchun faqat nomi va hajmi yoziladi.
    private static async Task<string> DescribeContent(HttpContent content)
    {
        if (content is MultipartContent multipart)
        {
            var sb = new StringBuilder();
            foreach (var part in multipart)
            {
                var disp = part.Headers.ContentDisposition;
                var name = disp?.Name?.Trim('"');
                var file = disp?.FileName?.Trim('"');
                if (part is StreamContent)
                {
                    sb.AppendLine($"--part name={name} filename={file} [fayl, {part.Headers.ContentLength?.ToString() ?? "?"} bayt — tanasi logga yozilmaydi]");
                }
                else
                {
                    // StringContent/ByteArrayContent xotirada turadi — qayta o'qish xavfsiz.
                    sb.AppendLine($"--part name={name}");
                    sb.AppendLine(Cut(await part.ReadAsStringAsync()));
                }
            }
            return sb.ToString().TrimEnd();
        }

        if (content is StreamContent) return $"[oqim, {content.Headers.ContentLength?.ToString() ?? "?"} bayt — logga yozilmaydi]";
        return Cut(await content.ReadAsStringAsync());
    }

    // only == null — hamma sarlavha; aks holda faqat ro'yxatdagilar.
    private static void AppendHeaders(StringBuilder sb, System.Net.Http.Headers.HttpHeaders headers, HashSet<string> only)
    {
        foreach (var h in headers)
        {
            if (only != null && !only.Contains(h.Key)) continue;
            var value = string.Join(", ", h.Value);
            // Token parol bilan teng — logga faqat boshini yozamiz.
            if (h.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase)) value = Short(value);
            sb.AppendLine($"{h.Key}: {value}");
        }
    }

    // Javob ichidagi "token":"..." ni qisqartiradi (/create javobi).
    private static string MaskToken(string json) =>
        Regex.Replace(json ?? "", "\"token\"\\s*:\\s*\"([^\"]*)\"", m => $"\"token\":\"{Short(m.Groups[1].Value)}\"");

    private static string Short(string secret) => secret.Length <= 20 ? secret : secret.Substring(0, 20) + "…";

    private static string Cut(string s) =>
        s.Length <= MaxBodyChars ? s : s.Substring(0, MaxBodyChars) + $"… [+{s.Length - MaxBodyChars} belgi qirqildi]";
}
