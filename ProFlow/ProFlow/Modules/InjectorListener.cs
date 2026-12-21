using System.Globalization;
using System.Net;
using System.Text;
using ClientUtils;
using CommonUtils;
using CommonUtils.Db;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ProFlow.Modules;

/// <summary>
/// Agent ichidagi HTTP server http://localhost:3555/ — Outlook add-in (ThisAddIn.cs) faqat shu yerga murojaat qiladi.
/// Himoya — statik token ("Authorization: Bearer ..."): sir emas, begona dastur tasodifan ulanmasin deb.
///   GET  /system  — {"blockMessage","isBlockIfOffline","whatsapp","telegram","outlook","extensions"}
///                   (real agent javobidan olingan shakl); add-in isBlockIfOffline'ni keshlaydi.
///   POST /outlook — "shu xatni yuborsam bo'ladimi?" -> {block, reason}; "queued": true — navbatdagi (allaqachon bloklangan) xat.
/// Real (KNOWLEDGEBASE §4.7): HTTP + WebSocket, /system, /telegram, /whatsapp, /outlook.
/// Real /system Content-Type'da charset yo'q (PowerShell 5.1 kirillni buzib ko'rsatadi). Mock: charset=utf-8.
/// TAXMIN: real /outlook "queued", "time", "reason" ni qanday qabul qilishi — mentordan tekshiriladi.
/// </summary>
public static class InjectorListener
{
    // Add-in agentni 10 s kutadi. Serverga undan kamroq — aks holda server qarori Outlook'ga yetib bormasdi.
    private static readonly TimeSpan BackendTimeout = TimeSpan.FromSeconds(8);

    private static HttpListener _listener;

    // Port band bo'lsa xato loglanadi, agent ishlashda davom etadi (faqat Outlook nazorati ishlamaydi).
    public static void Start()
    {
        if (_listener != null) return;
        try
        {
            _listener = new HttpListener();
            _listener.Prefixes.Add($"http://localhost:{AgentInfo.InjectorPort}/");
            _listener.Start();
            _ = Task.Run(Loop);
            DB.WriteLog($"InjectorListener: http://localhost:{AgentInfo.InjectorPort}/outlook");
        }
        catch (Exception ex)
        {
            DB.WriteError("InjectorListener.Start", ex);
            _listener = null;
        }
    }

    public static void Stop()
    {
        try { _listener?.Stop(); _listener?.Close(); } catch { }
        _listener = null;
    }

    // Har so'rov alohida Task'da — bitta xat backend'ni kutib qolsa ham boshqalari navbatda turmaydi.
    private static async Task Loop()
    {
        while (_listener is { IsListening: true })
        {
            HttpListenerContext ctx;
            // Stop() chaqirilganda GetContextAsync xato tashlaydi — bu "to'xta" signali.
            try { ctx = await _listener.GetContextAsync(); }
            catch { break; }

            _ = Task.Run(() => HandleSafe(ctx));
        }
    }

    // Har qanday xatoda 500 — add-in uni ko'rib xatni o'tkazib yuboradi (fail-open).
    private static void HandleSafe(HttpListenerContext ctx)
    {
        try
        {
            if (ctx.Request.Headers["Authorization"] != "Bearer " + AgentInfo.InjectorToken)
            {
                Write(ctx, 401, new { error = "invalid token" });
                return;
            }

            var path = ctx.Request.Url!.AbsolutePath.TrimEnd('/').ToLowerInvariant();
            if (path == "/outlook")
            {
                var body = new StreamReader(ctx.Request.InputStream, Encoding.UTF8).ReadToEnd();
                OutlookMail mail;
                try { mail = JsonConvert.DeserializeObject<OutlookMail>(body); }
                catch (JsonException) { mail = null; }

                // 400 = "bu xat hech qachon qabul qilinmaydi" — add-in navbat faylini .bad qiladi.
                if (mail == null) Write(ctx, 400, new { error = "invalid mail" });
                else if (mail.Queued) Write(ctx, 200, HandleQueued(mail));
                else Write(ctx, 200, HandleOutlook(mail));
            }
            else if (path == "/system")
            {
                // Real agent javobi bilan bir xil tekis shakl. Mock: whatsapp/telegram modullari yo'q — false.
                var outlook = DlpRule.Current.Outlook;
                Write(ctx, 200, new SystemInfo
                {
                    BlockMessage = AgentInfo.BlockMessage,
                    IsBlockIfOffline = outlook.BlockIfOffline,
                    Whatsapp = false,
                    Telegram = false,
                    Outlook = outlook.Enabled,
                    Extensions = AgentInfo.OutlookExtensions,
                });
            }
            else
            {
                Write(ctx, 404, new { error = "unknown route" });
            }
        }
        catch (Exception ex)
        {
            DB.WriteError("InjectorListener", ex);
            try { Write(ctx, 500, new { error = ex.Message }); } catch { }
        }
    }

    /// <summary>
    /// Qarorni SERVER beradi:
    ///   1) Server oxirgi health check'da o'lik — serverga urinilmaydi, darhol 3-qadam.
    ///   2) Xat darhol serverga yuboriladi, javobdagi "block" add-in'ga qaytadi.
    ///   3) Server javob bermadi — xat Email jadvaliga (MainSender keyin yuboradi), qaror blockIfOffline bo'yicha.
    /// </summary>
    private static object HandleOutlook(OutlookMail mail)
    {
        var files = new List<EmailFile>();
        try
        {
            var row = BuildRow(mail, DB.Now(), files);
            var verdict = AgentConfiguration.IsServerHealthy
                ? AskBackend(row)
                : new BackendVerdict(false, false, "server offline (health check)");

            if (verdict.Delivered)
            {
                // Server xatni oldi — lokal jadvalga yozilmaydi (aks holda ikki marta ketardi).
                DeleteFiles(files);
                DB.Event($"outlook: \"{mail.Subject}\" -> {mail.Recipients} : {(verdict.Block ? "BLOK" : "ruxsat")} (backend: {verdict.Reason})", verdict.Block);
                return new { block = verdict.Block, reason = verdict.Reason };
            }

            bool block = DlpRule.Current.Outlook.BlockIfOffline;
            // Foydalanuvchi oynasida ko'rinadi — ingliz tilida.
            var reason = $"server unavailable ({verdict.Reason})";
            row["IsBlocked"] = block ? 1 : 0;
            row["Reason"] = reason;
            DB.Insert("Email", row);
            DB.Event($"outlook: \"{mail.Subject}\" -> {mail.Recipients} : {(block ? "BLOK" : "ruxsat")} ({reason})", block);
            return new { block, reason };
        }
        catch
        {
            // Yozuv hech qayerga tushmadi — ilova fayllari yetim qolmasin.
            DeleteFiles(files);
            throw;
        }
    }

    /// <summary>
    /// "queued": true — agent o'chiq paytda add-in bloklagan xat. Qaror kerak emas: Email jadvaliga IsBlocked=1 bilan
    /// yoziladi, MainSender darhol uyg'otiladi. Javob: {"queued": true}.
    /// </summary>
    private static object HandleQueued(OutlookMail mail)
    {
        // Asl yuborish vaqti saqlanadi; buzuq bo'lsa — hozirgi.
        var time = DateTime.TryParseExact(mail.Time, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            ? mail.Time
            : DB.Now();
        var reason = string.IsNullOrWhiteSpace(mail.Reason) ? "blocked while agent was offline" : mail.Reason;

        var files = new List<EmailFile>();
        try
        {
            var row = BuildRow(mail, time, files);
            row["IsBlocked"] = 1;
            row["Reason"] = reason;
            DB.Insert("Email", row);
        }
        catch
        {
            DeleteFiles(files);
            throw;
        }

        DB.Event($"outlook (navbatdan): \"{mail.Subject}\" -> {mail.Recipients} : BLOK ({reason}, vaqt {time})", true);
        MainSender.TriggerNow();
        return new { queued = true };
    }

    // Ilovalar att\<guid> ga yoziladi (asl nom xavfli bo'lishi mumkin, u OrginalName'da).
    // Server multipart fayl nomini Files[].Id bilan solishtiradi — shuning uchun Id = diskdagi GUID.
    private static Dictionary<string, object> BuildRow(OutlookMail mail, string time, List<EmailFile> files)
    {
        Directory.CreateDirectory(DataPaths.Attachments);
        foreach (var a in mail.Attachments ?? new())
        {
            var id = Guid.NewGuid().ToString("N");
            var path = Path.Combine(DataPaths.Attachments, id);
            File.WriteAllBytes(path, Convert.FromBase64String(a.ContentBase64 ?? ""));
            files.Add(new EmailFile { OrginalName = string.IsNullOrWhiteSpace(a.Name) ? "attachment.bin" : a.Name, Id = id, Path = path });
        }

        return new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
        {
            ["Time"] = time, ["Source"] = "outlook", ["Sender"] = mail.Sender,
            ["Recipients"] = mail.Recipients ?? "",
            ["Subject"] = mail.Subject, ["Body"] = mail.Body,
            ["AttachmentNames"] = string.Join(";", files.Select(f => f.OrginalName)),
            ["Files"] = files.Count > 0 ? JsonConvert.SerializeObject(files) : null,
        };
    }

    private static void DeleteFiles(List<EmailFile> files)
    {
        foreach (var f in files) try { File.Delete(f.Path); } catch { }
    }

    private record BackendVerdict(bool Delivered, bool Block, string Reason);

    // Delivered=false — server xatni QABUL QILMADI (offline, timeout, HTTP xato, errors[]) — chaqiruvchi jadvalga yozadi.
    private static BackendVerdict AskBackend(Dictionary<string, object> row)
    {
        if (string.IsNullOrEmpty(AgentConfiguration.AuthKey))
            return new BackendVerdict(false, false, "no auth token");

        // MainSender bilan bir xil tarjima.
        var wire = new Dictionary<string, object>(row, StringComparer.OrdinalIgnoreCase);
        var uploads = new List<(string Path, string Name)>();
        MainSender.ExtractFiles(wire, uploads);
        ServerContract.Apply("email", wire);

        ApiResult res;
        using (var cts = new CancellationTokenSource(BackendTimeout))
        {
            // isBlocked=false: agent bloklamadi, qarorni server chiqaradi.
            res = Agent.Api.PostMultipartRealtimeAsync("email", wire, isBlocked: false, uploads, cts.Token)
                           .GetAwaiter().GetResult();
        }

        if (res.Status != 200 || !res.Success)
            return new BackendVerdict(false, false, res.Status == 0 ? DB.Trim(res.Raw, 120) : $"HTTP {res.Status}: {DB.Trim(res.Raw, 120)}");
        if (res.Errors.Count > 0)
            return new BackendVerdict(false, false, "rejected by server: " + string.Join(" | ", res.Errors.Distinct().Take(3)));

        // Javob: {"success":true,"block":false}. "reason" hozircha kelmaydi — kelsa o'shani ko'rsatamiz.
        try
        {
            var j = JObject.Parse(res.Raw);
            bool block = j.Value<bool?>("block") ?? j.Value<bool?>("isBlocked") ?? false;
            var reason = j.Value<string>("reason") ?? (block ? "blocked by server" : "allowed by server");
            return new BackendVerdict(true, block, reason);
        }
        catch (Exception ex)
        {
            // Xat serverda bor — qayta yubormaymiz; qaror noma'lum = ruxsat.
            return new BackendVerdict(true, false, "unreadable server reply: " + ex.Message);
        }
    }

    private static void Write(HttpListenerContext ctx, int status, object body)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(body));
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        ctx.Response.OutputStream.Write(bytes);
        ctx.Response.Close();
    }

    // "OrginalName" imlosi real server kontraktidan — TUZATILMAYDI. Path serverga yuborilmaydi.
    public class EmailFile
    {
        [JsonProperty("OrginalName")] public string OrginalName { get; set; }
        [JsonProperty("Id")] public string Id { get; set; }
        [JsonProperty("Path")] public string Path { get; set; }
    }

    // GET /system javobi. Nomlar real agent javobidan — o'zgartirmang.
    public class SystemInfo
    {
        [JsonProperty("blockMessage")] public string BlockMessage { get; set; }
        [JsonProperty("isBlockIfOffline")] public bool IsBlockIfOffline { get; set; }
        [JsonProperty("whatsapp")] public bool Whatsapp { get; set; }
        [JsonProperty("telegram")] public bool Telegram { get; set; }
        [JsonProperty("outlook")] public bool Outlook { get; set; }
        [JsonProperty("extensions")] public string Extensions { get; set; }
    }

    // Nomlar add-in'dagi OutlookMailPayload bilan bir xil. queued/time/reason — faqat navbatdagi xatda.
    public class OutlookMail
    {
        [JsonProperty("sender")] public string Sender { get; set; }
        [JsonProperty("recipients")] public string Recipients { get; set; }
        [JsonProperty("subject")] public string Subject { get; set; }
        [JsonProperty("body")] public string Body { get; set; }
        [JsonProperty("attachments")] public List<OutlookAttachment> Attachments { get; set; }
        [JsonProperty("queued")] public bool Queued { get; set; }
        [JsonProperty("time")] public string Time { get; set; }
        [JsonProperty("reason")] public string Reason { get; set; }
    }

    public class OutlookAttachment
    {
        [JsonProperty("name")] public string Name { get; set; }
        [JsonProperty("contentBase64")] public string ContentBase64 { get; set; }
    }
}
