using ClientUtils;
using CommonUtils;
using CommonUtils.Db;
using Newtonsoft.Json.Linq;

namespace ProFlow;

/// <summary>
/// Real: ProFlow/MainSender.cs — "avval saqla, keyin yubor".
///  * startda darhol, keyin har sender.uploadPeriodInMinutes (default 2, min 1) — sikl TUGAGANDAN keyin sanaladi.
///  * har sikl: health check -> har kanal uchun bitta batch -> POST. (Realda socket ham qayta ulanadi; mockda socket yo'q.)
///  * qatorlar faqat success && HTTP 200 bo'lsa o'chiriladi.
/// </summary>
public static class MainSender
{
    // Bir martalik taymer: har sikl TUGAGACH qayta rejalashtiriladi — sikllar ustma-ust tushmasligi uchun.
    private static System.Threading.Timer _timer;

    // true — server 200 + errors[] (ServerRejected) qaytarsa, qatorlar o'chirilmaydi va keyingi siklda qayta yuboriladi.
    // Real agent ularni o'chiradi; biz kontraktni o'rganish davrida ma'lumot yo'qotmaslik uchun saqlaymiz.
    // Kontrakt barqaror bo'lgach false qilib, real xatti-harakatga qaytarish mumkin.
    private const bool KeepRejectedRows = true;
    // 0/1 bayroq: bir vaqtda faqat bitta sikl ishlashini kafolatlaydi (Interlocked bilan).
    private static int _running;
    // Stop chaqirilgach taymer qayta rejalashtirilmasligi uchun.
    private static volatile bool _stopped;

    // Birinchi siklni darhol (0 ms) boshlaydi.
    public static void Start()
    {
        _stopped = false;
        _timer = new System.Threading.Timer(_ => Tick(), null, 0, Timeout.Infinite);
    }

    // Keyingi sikllarni bekor qiladi (agent yopilayotganda).
    public static void Stop()
    {
        _stopped = true;
        _timer?.Dispose();
    }

    /// <summary>Keyingi siklni kutmasdan qo'lda chaqirish ham mumkin.</summary>
    // Taymerni hozirga ko'chiradi — keyingi siklni kutmaslik uchun.
    public static void TriggerNow() => _timer?.Change(0, Timeout.Infinite);

    // Taymer callback'i: siklni bajaradi, xatoni loglaydi va keyingi siklni rejalashtiradi (xato bo'lsa ham sender to'xtamaydi).
    private static void Tick()
    {
        if (Interlocked.Exchange(ref _running, 1) == 1) return;
        try
        {
            RunCycle().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            DB.WriteError("MainSender", ex);
        }
        finally
        {
            Interlocked.Exchange(ref _running, 0);
            if (!_stopped) _timer?.Change(NextPeriod(), Timeout.InfiniteTimeSpan);
        }
    }

    // Keyingi sikl qachon: debug soniya berilgan bo'lsa shu, aks holda policy'dagi daqiqa (kamida 1).
    private static TimeSpan NextPeriod()
    {
        var s = DlpRule.Current.Sender;
        if (s.DebugUploadPeriodInSeconds > 0) return TimeSpan.FromSeconds(s.DebugUploadPeriodInSeconds);
        return TimeSpan.FromMinutes(Math.Max(1, s.UploadPeriodInMinutes));
    }

    // Bitta yuborish sikli: health -> (kerak bo'lsa) register -> barcha kanallar (Log, Error, Email).
    private static async Task RunCycle()
    {
        // 1. Health check -> IsServerHealthy (offline holat HAR siklda qayta baholanadi — agent o'zi tiklanadi)
        bool wasHealthy = AgentConfiguration.IsServerHealthy;
        AgentConfiguration.IsServerHealthy = await DlpApiClient.HealthCheckAsync(AgentConfiguration.ServerAddress);
        if (wasHealthy != AgentConfiguration.IsServerHealthy)
            DB.Event($"Server holati o'zgardi: {(AgentConfiguration.IsServerHealthy ? "ONLINE" : "OFFLINE")}", !AgentConfiguration.IsServerHealthy);

        if (!AgentConfiguration.IsServerHealthy)
        {
            CheckAutonomy();
            return; // hodisalar lokal DB'da qoladi
        }
        AgentConfiguration.LastSuccessfulConnect = DateTime.Now;

        // Kalit yo'q bo'lsa (birinchi start offline bo'lgan / 401) — ro'yxatdan o'tish
        if (string.IsNullOrEmpty(AgentConfiguration.AuthKey))
        {
            Agent.Register();
            if (string.IsNullOrEmpty(AgentConfiguration.AuthKey)) return;
            // Eslatma: policy server qaytganda QAYTA OLINMAYDI — faqat agent startida.
        }

        // 2. Har bir kanal — bitta batch
        foreach (var ch in Channels.All)
        {
            try { await SendChannel(ch); }
            catch (Exception ex) { DB.WriteError($"MainSender[{ch.ServerChannel}]", ex); }
        }
    }

    // Bitta kanal: jadvaldan batch o'qiydi va yuboradi; muvaffaqiyatli bo'lsa qatorlarni o'chiradi (yoki IsRead=1), aks holda keyingi siklga qoldiradi.
    private static async Task SendChannel(ChannelDef ch)
    {
        int batch = ch.Multipart
            ? (DlpRule.Current.Sender.UploadItemsCount <= 0 ? int.MaxValue : DlpRule.Current.Sender.UploadItemsCount)
            : 1000;

        string where = ch.MarkReadOnly ? "WHERE IsRead = 0" : "";
        var rows = DB.Query($"SELECT * FROM {ch.Table} {where} ORDER BY Id LIMIT @n", ("@n", batch));
        if (rows.Count == 0) return;

        // JSON kanallarda isBlocked maydoni yo'q — hammasi bitta so'rovda.
        if (!ch.Multipart)
        {
            await SendBatch(ch, rows, isBlocked: false);
            return;
        }

        // 5-bosqich. Multipart so'rovda isBlocked BUTUN so'rov uchun bitta qiymat. Oldin 50 ta xatdan bittasi
        // bloklangan bo'lsa, 50 tasi ham "bloklangan" bo'lib ketardi (va aksincha). Shuning uchun qatorlarni
        // ikki guruhga ajratib, har birini o'z isBlocked qiymati bilan alohida yuboramiz.
        // Har bir guruh mustaqil: biri muvaffaqiyatsiz bo'lsa, faqat o'sha guruh qatorlari keyingi siklga qoladi.
        var allowedRows = rows.Where(r => !IsBlockedRow(r)).ToList();
        var blockedRows = rows.Where(IsBlockedRow).ToList();

        if (allowedRows.Count > 0) await SendBatch(ch, allowedRows, isBlocked: false);
        if (blockedRows.Count > 0) await SendBatch(ch, blockedRows, isBlocked: true);
    }

    // Qatorning IsBlocked ustuni 1 mi. Ustun yo'q yoki NULL bo'lsa — bloklanmagan.
    private static bool IsBlockedRow(Dictionary<string, object> row) =>
        row.TryGetValue("IsBlocked", out var b) && b != null && b is not DBNull && Convert.ToInt32(b) == 1;

    // Bitta so'rov: berilgan qatorlarni server shakliga keltiradi, yuboradi va natijaga qarab o'chiradi yoki qoldiradi.
    private static async Task SendBatch(ChannelDef ch, List<Dictionary<string, object>> rows, bool isBlocked)
    {
        var ids = rows.Select(r => Convert.ToInt64(r["Id"])).ToList();

        // Yuboriladigan fayllar: Path — diskdan qaysi faylni o'qish, Name — multipart'da qaysi nom bilan ketishi.
        // Ikkalasi alohida, chunki server uchun nom = Files[].Id, diskdagi joylashuv esa agentning ichki ishi.
        var uploads = new List<(string Path, string Name)>();

        var wire = rows.Select(r =>
        {
            var d = new Dictionary<string, object>(r, StringComparer.OrdinalIgnoreCase);
            d.Remove("Id");
            d.Remove("IsRead");

            // Email: qator boshiga BIR NECHTA fayl, Files JSON ustunida.
            ExtractFiles(d, uploads);

            if (ch.Table == "Error") d["Kind"] = "error";
            // Lokal ustun nomlari -> real server kutadigan maydonlar (server errors[] dan o'rganilgan qoidalar).
            ServerContract.Apply(ch.ServerChannel, d, Convert.ToInt64(r["Id"]));
            return d;
        }).ToList();

        var files = uploads.Select(u => u.Path).ToList();
        ApiResult res = ch.Multipart
            ? await Agent.Api.PostMultipartAsync(ch.ServerChannel, wire, isBlocked, uploads)
            : await Agent.Api.PostJsonAsync(ch.ServerChannel, wire);

        if (res.Success && res.Status == 200)
        {
            if (res.Errors.Count > 0)
            {
                // Real agent: 200 + errors[] bo'lsa ham qatorlar O'CHIRILADI (ma'lumot yo'qoladi) — bu ma'lum xato (KNOWLEDGEBASE §7).
                // Real server kontraktini errors[] dan o'rganayotgan paytimizda bu xavfli: har bir taxmin ma'lumotni yeb ketadi.
                // Shuning uchun KeepRejectedRows=true: qatorlar jadvalda qoladi va ServerContract tuzatilgach qayta yuboriladi.
                // (Kamchiligi: tuzatilmaguncha har siklda shu xato takrorlanadi.)
                var distinct = res.Errors.Distinct().ToList();
                DB.WriteLog($"ServerRejected [{ch.ServerChannel}] ({rows.Count} qator): {string.Join(" | ", distinct.Take(8))}" +
                            (KeepRejectedRows ? " — qatorlar SAQLAB QOLINDI." : " — qatorlar baribir o'chiriladi!"));
                if (KeepRejectedRows) return;
            }

            var idList = string.Join(",", ids);
            if (ch.MarkReadOnly)
            {
                DB.Execute($"UPDATE {ch.Table} SET IsRead = 1 WHERE Id IN ({idList})");
            }
            else
            {
                DB.Execute($"DELETE FROM {ch.Table} WHERE Id IN ({idList})");
                foreach (var f in files) TryDelete(f);
            }
            if (ch.Table != "Log" && ch.Table != "Error")
                DB.WriteLog($"Yuborildi: {ch.Table} -> {ch.ServerChannel}: {rows.Count} ta" + (files.Count > 0 ? $" (+{files.Count} fayl)" : ""));
        }
        else
        {
            DB.WriteLog($"Yuborilmadi [{ch.ServerChannel}] HTTP {res.Status}: {DB.Trim(res.Raw, 150)} — qatorlar keyingi siklgacha qoladi.");
        }
    }

    /// <summary>
    /// Files ustuni (JSON: [{"OrginalName","Id","Path"}]) bo'lsa: har bir faylni uploads ro'yxatiga (Path, Id) qilib
    /// qo'shadi va d["Files"] ni serverga ketadigan ko'rinishga — [{"OrginalName","Id"}] — almashtiradi.
    /// </summary>
    // Path serverga YUBORILMAYDI: u agentning ichki ishi va kompyuterdagi papka tuzilishini oshkor qiladi.
    // Multipart fayl qismining nomi Id bo'ladi — server JSON'dagi yozuvni fayl bilan aynan shu nom orqali bog'laydi.
    // internal: InjectorListener ham Outlook xatini darhol (realtime) yuborishda aynan shu tarjimani ishlatadi.
    internal static void ExtractFiles(Dictionary<string, object> d, List<(string Path, string Name)> uploads)
    {
        // Ustun yo'q (boshqa jadvallar) yoki NULL (ilovasiz xat) — serverga "Files" umuman ketmaydi.
        if (!d.TryGetValue("Files", out var raw) || raw is not string json || json.Length == 0)
        {
            d.Remove("Files");
            return;
        }

        JArray stored;
        try
        {
            stored = JArray.Parse(json);
        }
        catch (Exception ex)
        {
            // Buzuq JSON — qatorni "abadiy yuborilmaydigan" qilib qo'ymaslik uchun fayllarsiz yuboramiz va loglaymiz.
            DB.WriteLog($"MainSender: Files JSON buzuq, qator fayllarsiz yuboriladi ({ex.Message})");
            d.Remove("Files");
            return;
        }

        var wireFiles = new JArray();
        foreach (var f in stored.OfType<JObject>())
        {
            var id = f.Value<string>("Id");
            var path = f.Value<string>("Path");

            // Fayl qismi: diskdagi faylni o'qiymiz, lekin "Id" nomi bilan yuboramiz.
            // (Fayl diskda yo'q bo'lsa, PostMultipartAsync uni o'tkazib yuboradi — server yozuvni faylsiz saqlaydi.)
            if (!string.IsNullOrEmpty(path) && !string.IsNullOrEmpty(id))
                uploads.Add((path, id));

            // JSON qismi: faqat server kutadigan ikki maydon.
            wireFiles.Add(new JObject { ["OrginalName"] = f["OrginalName"], ["Id"] = id });
        }
        d["Files"] = wireFiles;
    }

    /// <summary>
    /// Real: server sender.autonomyPeriodInDays (default 7) dan uzoq yetib bo'lmasa — auth key tozalanadi
    /// (log "Agent will be stopped" deydi, lekin modullar ishlashda davom etadi). "10 kun" qoidasi YO'Q.
    /// </summary>
    // Offline paytida chaqiriladi: server juda uzoq yo'q bo'lsa kalitni tozalaydi.
    private static void CheckAutonomy()
    {
        var last = AgentConfiguration.LastSuccessfulConnect;
        int days = Math.Max(1, DlpRule.Current.Sender.AutonomyPeriodInDays);
        if (last != null && DateTime.Now - last.Value > TimeSpan.FromDays(days) && !string.IsNullOrEmpty(AgentConfiguration.AuthKey))
        {
            AgentConfiguration.AuthKey = null;
            DB.WriteLog($"Autonomy period ({days} kun) tugadi — auth key tozalandi. Agent will be stopped (modullar baribir ishlaydi).");
        }
    }

    // Yuborilgan ilova faylini o'chiradi; xato bo'lsa jim (fayl band bo'lishi mumkin).
    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
