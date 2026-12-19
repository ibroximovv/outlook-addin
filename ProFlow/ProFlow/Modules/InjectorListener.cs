using System.Net;
using System.Text;
using ClientUtils;
using CommonUtils;
using CommonUtils.Db;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ProFlow.Modules;

/// <summary>
/// Real: InjectorListener — ProFlow ichidagi HttpListener, http://localhost:3555/ (HTTP + WebSocket).
/// Statik bearer token bilan himoyalangan ("interlock, sir emas"). Realda /system, /telegram, /whatsapp ham bor.
/// Mock: faqat HTTP va faqat Outlook marshrutlari:
///   POST /outlook         — Outlook VSTO add-in (ItemSend) — ThisAddIn.cs SHU YERGA YUBORADI
///   GET  /outlook/policy  — {blockMode}: add-in /outlook ni chaqirish-chaqirmaslikni shundan biladi
///   POST /outlook/queued  — add-in agent yo'qligida bloklab navbatga yozgan xatlar (agent qaytgach fonda)
/// Server offline bo'lsa lokal saqlanadi va send cycle bilan ketadi.
/// </summary>
public static class InjectorListener
{
    // Lokal HTTP server (faqat localhost) — Outlook add-in shu yerga murojaat qiladi.
    private static HttpListener _listener;

    // 3555 portda tinglashni boshlaydi; port band bo'lsa xatoni loglaydi, agent ishlashda davom etadi.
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

    // Tinglovchini yopadi.
    public static void Stop()
    {
        try { _listener?.Stop(); _listener?.Close(); } catch { }
        _listener = null;
    }

    // "Eshik oldidagi navbatchi": kelgan so'rovni qabul qiladi, ishlovchiga topshiradi va darhol keyingisini kutadi.
    // Start() uni bir marta fonda ishga tushiradi va u Stop() chaqirilguncha aylanib turadi.
    //
    // Bir aylanish:
    //   1) keyingi HTTP so'rov kelguncha kutish  (GetContextAsync)
    //   2) so'rovni HandleSafe'ga alohida Task'da berib yuborish
    //   3) javobni KUTMASDAN 1-qadamga qaytish
    // Natija: bitta xat backend javobini kutib qolsa ham, shu payt kelgan boshqa xat navbatda turmaydi.
    private static async Task Loop()
    {
        // Pattern: "_listener null EMAS va IsListening == true".
        // Stop() listener'ni yopadi (yoki null qiladi) — shart false bo'ladi va sikl tugaydi.
        while (_listener is { IsListening: true })
        {
            // ctx = bitta so'rov + unga javob yozish uchun "quvur" (ctx.Request / ctx.Response).
            // Sikl ichida e'lon qilingan: har aylanishda YANGI o'zgaruvchi, shuning uchun pastdagi lambda
            // aynan o'z so'rovini ushlab qoladi (keyingi so'rov uni ustidan yozib yubormaydi).
            HttpListenerContext ctx;

            // await: so'rov yo'q paytda thread band qilinmaydi — shunchaki "so'rov kelsa uyg'ot" deyiladi.
            // Stop() chaqirilganda kutayotgan GetContextAsync xato tashlaydi — bu "to'xta" signali,
            // shuning uchun xatoni loglamasdan siklni tark etamiz.
            try { ctx = await _listener.GetContextAsync(); }
            catch { break; }

            // Task.Run: HandleSafe thread pool'dagi boshqa thread'da ishlaydi.
            // "_ =" — Task'ni ataylab kutmaymiz (await yo'q); aks holda so'rovlar birma-bir, navbat bilan ishlanardi.
            // Kutilmagan Task'dagi xato hech kimga yetib bormaydi — shu sababli HandleSafe barcha xatolarni o'zi ushlaydi.
            _ = Task.Run(() => HandleSafe(ctx));
        }
    }

    // Bitta so'rov: tokenni tekshiradi, yo'l bo'yicha marshrutlaydi; har qanday xatoda 500 qaytaradi (agent yiqilmasligi uchun).
    private static void HandleSafe(HttpListenerContext ctx)
    {
        try
        {
            var auth = ctx.Request.Headers["Authorization"] ?? "";
            if (auth != "Bearer " + AgentInfo.InjectorToken)
            {
                Write(ctx, 401, new { error = "invalid token" });
                return;
            }

            var path = ctx.Request.Url!.AbsolutePath.TrimEnd('/').ToLowerInvariant();
            string body = ctx.Request.HasEntityBody ? new StreamReader(ctx.Request.InputStream, Encoding.UTF8).ReadToEnd() : "";

            if (path == "/outlook")
                Write(ctx, 200, HandleOutlook(JsonConvert.DeserializeObject<OutlookMail>(body)));
            // Add-in xat yuborishdan oldin so'raydi: blockMode=true bo'lsagina /outlook ga (AskAgent) murojaat qiladi.
            // Qiymat backend policy'sidan (webcontrol, SMTP=true bo'lganda) — agent o'zi o'ylab topmaydi.
            // blockIfOffline: add-in policy'ni diskka keshlaydi va agent javob bermay qolganda xatni shu bayroq
            // bo'yicha bloklaydi (agent yo'qligida policy'ni boshqa joydan bilib bo'lmaydi).
            // Add-in agent yo'qligida bloklab, lokal navbatga yozgan xatlar (agent qaytgach fonda keladi).
            else if (path == "/outlook/queued")
            {
                QueuedOutlookMail queued;
                try { queued = JsonConvert.DeserializeObject<QueuedOutlookMail>(body); }
                catch (JsonException) { queued = null; }

                // 400 = "bu fayl hech qachon qabul qilinmaydi" — add-in uni chetga oladi va navbat tiqilib qolmaydi.
                if (queued == null) Write(ctx, 400, new { error = "invalid queued mail" });
                else Write(ctx, 200, HandleQueued(queued));
            }
            else if (path == "/outlook/policy")
                Write(ctx, 200, new
                {
                    blockMode = DlpRule.Current.Outlook.BlockMode,
                    blockIfOffline = DlpRule.Current.Outlook.BlockIfOffline,
                });
            else
                Write(ctx, 404, new { error = "unknown route" });
        }
        catch (Exception ex)
        {
            DB.WriteError("InjectorListener", ex);
            // Real Outlook add-in: xato bo'lsa FAIL-OPEN (xat ketadi). Shuning uchun 500 qaytaramiz, add-in o'zi qaror qiladi.
            try { Write(ctx, 500, new { error = ex.Message }); } catch { }
        }
    }

    /// <summary>
    /// /outlook kontrakti (README "Outlook add-in" bo'limida batafsil).
    /// So'rov:  { "sender", "recipients":"to(..); cc(..); bcc(..)", "subject", "body", "attachments":[{"name","contentBase64"}] }
    /// Javob:   { "block": bool, "reason": string }  -> block=true bo'lsa add-in ItemSend'da Cancel = true qiladi.
    /// </summary>
    // QAROR DOIM BACKEND'DAN: agent o'zi hech narsani tekshirmaydi (lokal policy/kengaytma/verdikt mantiqi olib tashlandi).
    //   1) Xat (matn + ilovalar) DARHOL backend'ning POST /api/client/data/email ga yuboriladi (send cycle'ni kutmasdan).
    //   2) Backend javobidagi "block" add-in'ga qaytariladi:  {"success":true,"block":false}
    //   3) Backend yetib bo'lmasa / timeout / xato: xat lokal Email jadvaliga yoziladi (send cycle keyin yuboradi),
    //      qaror esa backend bergan policy'dagi blockIfOffline bo'yicha (webcontrol). Default — ruxsat (fail-open).
    //
    // Ilovalar att\<guid> nomi bilan alohida saqlanadi: server multipart fayl qismining filename'ini
    // userData'dagi Files[].Id bilan solishtiradi. Diskdagi nom GUID — asl nom (xavfli bo'lishi mumkin) OrginalName'da.
    private static object HandleOutlook(OutlookMail mail)
    {
        var files = new List<EmailFile>();
        try
        {
            var row = BuildRow(mail, DB.Now(), files);

            var verdict = AskBackend(row);
            // Konsol/log qatori uchun — qabul qiluvchilar satri.
            var to = mail.Recipients ?? "";

            if (verdict.Delivered)
            {
                // Backend xatni qabul qildi va qaror berdi — lokal navbatga yozish shart emas (aks holda ikki marta ketadi).
                foreach (var f in files) try { File.Delete(f.Path); } catch { }
                DB.Event($"outlook: \"{mail.Subject}\" -> {to} : {(verdict.Block ? "BLOK" : "ruxsat")} (backend: {verdict.Reason})", verdict.Block);
                return new { block = verdict.Block, reason = verdict.Reason };
            }

            // Backend javob bermadi — xat yo'qolmasin: navbatga, send cycle keyinroq yuboradi.
            // blockIfOffline ham backend'dan kelgan policy qiymati (webcontrol), agent o'zi o'ylab topmaydi.
            bool block = DlpRule.Current.Outlook.BlockIfOffline;
            // reason add-in'ga qaytadi va foydalanuvchiga ko'rinadi — ingliz tilida.
            var reason = $"server unavailable ({verdict.Reason})";
            row["IsBlocked"] = block ? 1 : 0;
            row["Reason"] = reason;
            DB.Insert("Email", row);
            DB.Event($"outlook: \"{mail.Subject}\" -> {to} : {(block ? "BLOK" : "ruxsat")} ({reason})", block);
            return new { block, reason };
        }
        catch
        {
            // Yozuv hech qayerga tushmadi — diskdagi fayllar yetim qolmasin. Xato yuqoriga: HandleSafe 500 qaytaradi,
            // add-in esa fail-open qiladi.
            foreach (var f in files) try { File.Delete(f.Path); } catch { }
            throw;
        }
    }

    // Ilovalarni att\<guid> ga yozadi va lokal Email qatorini quradi. /outlook ham, /outlook/queued ham shuni ishlatadi —
    // backend'ga ikkala yo'lda bir xil shakl ketadi. Yozilgan fayllar `files` ga qo'shiladi (xatoda chaqiruvchi o'chiradi).
    private static Dictionary<string, object> BuildRow(OutlookMail mail, string time, List<EmailFile> files)
    {
        Directory.CreateDirectory(DataPaths.Attachments);
        foreach (var a in mail.Attachments ?? new())
        {
            var id = Guid.NewGuid().ToString("N");
            var path = Path.Combine(DataPaths.Attachments, id);
            File.WriteAllBytes(path, Convert.FromBase64String(a.ContentBase64 ?? ""));
            var originalName = string.IsNullOrWhiteSpace(a.Name) ? "attachment.bin" : a.Name;
            files.Add(new EmailFile { OrginalName = originalName, Id = id, Path = path });
        }

        // Lokal qator — MainSender ishlatadigan ustunlar bilan bir xil.
        return new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
        {
            ["Time"] = time, ["Source"] = "outlook", ["Sender"] = mail.Sender,
            // Add-in yig'ib bergan satr o'zgarishsiz saqlanadi: "to(a; b); cc(c); bcc()" (Bcc ham ichida).
            ["Recipients"] = mail.Recipients ?? "",
            ["Subject"] = mail.Subject, ["Body"] = mail.Body,
            ["AttachmentNames"] = string.Join(";", files.Select(f => f.OrginalName)),
            ["Files"] = files.Count > 0 ? JsonConvert.SerializeObject(files) : null,
        };
    }

    /// <summary>
    /// /outlook/queued kontrakti: /outlook tanasi + "time" (asl yuborish vaqti, "yyyy-MM-dd HH:mm:ss") + "reason".
    /// Javob: { "queued": true }.
    /// </summary>
    // Bu xat Outlook'da ALLAQACHON bloklangan (agent yo'q edi) — qaror kerak emas, backend'ni kutmaymiz.
    // Lokal Email jadvaliga IsBlocked=1 bilan yoziladi va send cycle darhol uyg'otiladi (TriggerNow):
    // add-in javobni bir zumda oladi, serverga yetkazishni esa MainSender fonda qiladi.
    private static object HandleQueued(QueuedOutlookMail mail)
    {
        // Asl vaqt saqlanadi (serverda xat qachon yuborilmoqchi bo'lgani ko'rinsin); buzuq bo'lsa — hozirgi vaqt.
        var time = DateTime.TryParseExact(mail.Time, "yyyy-MM-dd HH:mm:ss",
                       System.Globalization.CultureInfo.InvariantCulture,
                       System.Globalization.DateTimeStyles.None, out _)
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
            foreach (var f in files) try { File.Delete(f.Path); } catch { }
            throw;
        }

        DB.Event($"outlook (navbatdan): \"{mail.Subject}\" -> {mail.Recipients} : BLOK ({reason}, vaqt {time})", true);
        MainSender.TriggerNow();
        return new { queued = true };
    }

    // Add-in agentni 10 s kutadi (ThisAddIn.AgentTimeoutMs). Backend'ga undan kamroq beramiz, aks holda add-in
    // birinchi bo'lib voz kechadi va backend qarori (masalan block=true) Outlook'ga yetib bormaydi.
    private static readonly TimeSpan BackendTimeout = TimeSpan.FromSeconds(8);

    private record BackendVerdict(bool Delivered, bool Block, string Reason);

    // Xatni backend'ga realtime yuboradi va javobdagi "block" ni o'qiydi.
    // Delivered=false: backend xatni QABUL QILMADI (offline, timeout, HTTP xato, errors[]) — chaqiruvchi navbatga qo'yadi.
    private static BackendVerdict AskBackend(Dictionary<string, object> row)
    {
        if (Agent.Api == null || string.IsNullOrEmpty(AgentConfiguration.AuthKey))
            return new BackendVerdict(false, false, "no auth token");

        // Lokal qator -> backend shakli: MainSender bilan AYNAN bir xil tarjima (Files ajratish + ServerContract).
        var wire = new Dictionary<string, object>(row, StringComparer.OrdinalIgnoreCase);
        var uploads = new List<(string Path, string Name)>();
        MainSender.ExtractFiles(wire, uploads);
        ServerContract.Apply("email", wire, 0);

        ApiResult res;
        using (var cts = new CancellationTokenSource(BackendTimeout))
        {
            // isBlocked=false: qarorni agent emas, backend chiqaradi — agent "men bloklamadim" deydi xolos.
            // REALTIME konvert: userData = bitta obyekt (Postman: "Report outbound email — realtime").
            res = Agent.Api.PostMultipartRealtimeAsync("email", wire, isBlocked: false, uploads, cts.Token)
                           .GetAwaiter().GetResult();
        }

        if (res.Status != 200 || !res.Success)
            return new BackendVerdict(false, false, res.Status == 0 ? DB.Trim(res.Raw, 120) : $"HTTP {res.Status}: {DB.Trim(res.Raw, 120)}");
        if (res.Errors.Count > 0)
            return new BackendVerdict(false, false, "rejected by server: " + string.Join(" | ", res.Errors.Distinct().Take(3)));

        // Javob: {"success":true,"block":false}. Sabab maydoni hozircha kelmaydi — kelsa ("reason") o'shani ko'rsatamiz.
        try
        {
            var j = JObject.Parse(res.Raw);
            bool block = j.Value<bool?>("block") ?? j.Value<bool?>("isBlocked") ?? false;
            // Sabab matni add-in oynasida ko'rinadi — ingliz tilida.
            var reason = j.Value<string>("reason") ?? (block ? "blocked by server" : "allowed by server");
            return new BackendVerdict(true, block, reason);
        }
        catch (Exception ex)
        {
            // 200 + success, lekin JSON o'qilmadi — xat backend'da bor, qayta yubormaymiz; qaror noma'lum = ruxsat.
            return new BackendVerdict(true, false, "unreadable server reply: " + ex.Message);
        }
    }

    // Email.Files JSON'idagi bitta element. "OrginalName" imlosi real server kontraktidan — TUZATILMAYDI.
    // Path faqat agentning ichki ishi: MainSender uni faylni o'qish uchun oladi va serverga YUBORMAYDI.
    public class EmailFile
    {
        [JsonProperty("OrginalName")] public string OrginalName { get; set; }
        [JsonProperty("Id")] public string Id { get; set; }
        [JsonProperty("Path")] public string Path { get; set; }
    }

    // JSON javobni yozib, ulanishni yopadi.
    private static void Write(HttpListenerContext ctx, int status, object body)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(body));
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        ctx.Response.OutputStream.Write(bytes);
        ctx.Response.Close();
    }

    // /outlook so'rov tanasi modeli (add-in bilan kontrakt).
    public class OutlookMail
    {
        [JsonProperty("sender")] public string Sender { get; set; }
        // Barcha qabul qiluvchilar bitta satrda, add-in yig'ib beradi: "to(a; b); cc(c); bcc()".
        [JsonProperty("recipients")] public string Recipients { get; set; }
        [JsonProperty("subject")] public string Subject { get; set; }
        [JsonProperty("body")] public string Body { get; set; }
        [JsonProperty("attachments")] public List<OutlookAttachment> Attachments { get; set; }
    }

    // /outlook/queued tanasi: add-in navbat faylidagi QueuedMail bilan bir xil.
    public class QueuedOutlookMail : OutlookMail
    {
        [JsonProperty("time")] public string Time { get; set; }
        [JsonProperty("reason")] public string Reason { get; set; }
    }

    // Ilova: nomi va base64 kontenti.
    public class OutlookAttachment
    {
        [JsonProperty("name")] public string Name { get; set; }
        [JsonProperty("contentBase64")] public string ContentBase64 { get; set; }
    }
}
