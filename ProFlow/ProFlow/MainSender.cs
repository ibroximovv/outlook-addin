using ClientUtils;
using CommonUtils;
using CommonUtils.Db;
using Newtonsoft.Json.Linq;

namespace ProFlow;

/// <summary>
/// Real: ProFlow/MainSender.cs — "avval saqla, keyin yubor".
/// Startda darhol, keyin har sender.uploadPeriodInMinutes (default 2) — sikl TUGAGANDAN keyin sanaladi.
/// Har sikl: health check -> (kalit yo'q bo'lsa) register -> socket uzilgan bo'lsa qayta ulash -> har kanal uchun
/// bitta batch -> POST. Qatorlar faqat success && HTTP 200 bo'lsa o'chiriladi.
/// Socket shu siklda ulanadi: uzilsa, agent dashboard'da keyingi siklgacha (default 2 daqiqa) offline turadi.
/// </summary>
public static class MainSender
{
    // Bir martalik taymer, har sikl tugagach qayta rejalashtiriladi — sikllar ustma-ust tushmaydi.
    private static System.Threading.Timer _timer;

    private static int _running;
    private static volatile bool _stopped;

    public static void Start()
    {
        _stopped = false;
        _timer = new System.Threading.Timer(_ => Tick(), null, 0, Timeout.Infinite);
    }

    public static void Stop()
    {
        _stopped = true;
        _timer?.Dispose();
    }

    // Keyingi siklni kutmasdan hozir boshlash.
    public static void TriggerNow() => _timer?.Change(0, Timeout.Infinite);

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

    private static TimeSpan NextPeriod() => TimeSpan.FromMinutes(Math.Max(1, DlpRule.Current.Sender.UploadPeriodInMinutes));

    private static async Task RunCycle()
    {
        bool wasHealthy = AgentConfiguration.IsServerHealthy;
        AgentConfiguration.IsServerHealthy = await DlpApiClient.HealthCheckAsync(AgentConfiguration.ServerAddress);
        if (wasHealthy != AgentConfiguration.IsServerHealthy)
            DB.Event($"Server holati o'zgardi: {(AgentConfiguration.IsServerHealthy ? "ONLINE" : "OFFLINE")}", !AgentConfiguration.IsServerHealthy);

        if (!AgentConfiguration.IsServerHealthy)
        {
            CheckAutonomy();
            return;
        }
        AgentConfiguration.LastSuccessfulConnect = DateTime.Now;

        // Kalit yo'q (birinchi start offline bo'lgan yoki 401). Policy esa faqat agent startida olinadi.
        if (string.IsNullOrEmpty(AgentConfiguration.AuthKey))
        {
            Agent.Register();
            if (string.IsNullOrEmpty(AgentConfiguration.AuthKey)) return;
        }

        // Dashboard'dagi "online" shu ulanishga bog'liq.
        if (!Agent.Socket.IsConnected)
            await Agent.Socket.ConnectAsync(AgentConfiguration.ServerAddress, AgentConfiguration.AuthKey);
        // Socket tokenni rad etgan bo'lsa (44 Unauthorized) kalit tozalangan — keyingi sikl qayta ro'yxatdan o'tadi.
        if (string.IsNullOrEmpty(AgentConfiguration.AuthKey)) return;

        foreach (var ch in Channels.All)
        {
            try { await SendChannel(ch); }
            catch (Exception ex) { DB.WriteError($"MainSender[{ch.ServerChannel}]", ex); }
        }
    }

    private static async Task SendChannel(ChannelDef ch)
    {
        int batch = ch.Multipart
            ? (DlpRule.Current.Sender.UploadItemsCount <= 0 ? int.MaxValue : DlpRule.Current.Sender.UploadItemsCount)
            : 1000;

        string where = ch.MarkReadOnly ? "WHERE IsRead = 0" : "";
        var rows = DB.Query($"SELECT * FROM {ch.Table} {where} ORDER BY Id LIMIT @n", ("@n", batch));
        if (rows.Count == 0) return;

        if (!ch.Multipart)
        {
            await SendBatch(ch, rows, isBlocked: false);
            return;
        }

        // Multipart'da isBlocked butun so'rov uchun bitta — bloklangan va ruxsat berilgan xatlar alohida ketadi.
        var allowedRows = rows.Where(r => !IsBlockedRow(r)).ToList();
        var blockedRows = rows.Where(IsBlockedRow).ToList();

        if (allowedRows.Count > 0) await SendBatch(ch, allowedRows, isBlocked: false);
        if (blockedRows.Count > 0) await SendBatch(ch, blockedRows, isBlocked: true);
    }

    private static bool IsBlockedRow(Dictionary<string, object> row) =>
        row.TryGetValue("IsBlocked", out var b) && b != null && Convert.ToInt32(b) == 1;

    private static async Task SendBatch(ChannelDef ch, List<Dictionary<string, object>> rows, bool isBlocked)
    {
        var ids = rows.Select(r => Convert.ToInt64(r["Id"])).ToList();
        var uploads = new List<(string Path, string Name)>();

        var wire = rows.Select(r =>
        {
            var d = new Dictionary<string, object>(r, StringComparer.OrdinalIgnoreCase);
            d.Remove("Id");
            d.Remove("IsRead");
            ExtractFiles(d, uploads);
            if (ch.Table == "Error") d["Kind"] = "error";
            ServerContract.Apply(ch.ServerChannel, d);
            return d;
        }).ToList();

        ApiResult res = ch.Multipart
            ? await Agent.Api.PostMultipartAsync(ch.ServerChannel, wire, isBlocked, uploads)
            : await Agent.Api.PostJsonAsync(ch.ServerChannel, wire);

        if (!res.Success || res.Status != 200)
        {
            DB.WriteLog($"Yuborilmadi [{ch.ServerChannel}] HTTP {res.Status}: {DB.Trim(res.Raw, 150)} — qatorlar keyingi siklgacha qoladi.");
            return;
        }

        // Real agent kabi: server maydonni tanimasa ham (200 + errors[]) qatorlar o'chiriladi.
        if (res.Errors.Count > 0)
            DB.WriteLog($"ServerRejected [{ch.ServerChannel}] ({rows.Count} qator): {string.Join(" | ", res.Errors.Distinct().Take(8))} — qatorlar baribir o'chiriladi!");

        var idList = string.Join(",", ids);
        if (ch.MarkReadOnly)
        {
            DB.Execute($"UPDATE {ch.Table} SET IsRead = 1 WHERE Id IN ({idList})");
        }
        else
        {
            DB.Execute($"DELETE FROM {ch.Table} WHERE Id IN ({idList})");
            foreach (var (path, _) in uploads) TryDelete(path);
        }
        if (ch.Table != "Log" && ch.Table != "Error")
            DB.WriteLog($"Yuborildi: {ch.Table} -> {ch.ServerChannel}: {rows.Count} ta" + (uploads.Count > 0 ? $" (+{uploads.Count} fayl)" : ""));
    }

    /// <summary>
    /// Files ustuni (JSON [{"OrginalName","Id","Path"}]): har fayl uploads ga (Path, Id) qo'shiladi,
    /// d["Files"] esa serverga ketadigan [{"OrginalName","Id"}] ga almashtiriladi (Path — agentning ichki ishi).
    /// InjectorListener ham realtime yuborishda shuni ishlatadi.
    /// </summary>
    internal static void ExtractFiles(Dictionary<string, object> d, List<(string Path, string Name)> uploads)
    {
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
            // Buzuq JSON — qator abadiy yuborilmay qolmasin: fayllarsiz yuboramiz.
            DB.WriteLog($"MainSender: Files JSON buzuq, qator fayllarsiz yuboriladi ({ex.Message})");
            d.Remove("Files");
            return;
        }

        var wireFiles = new JArray();
        foreach (var f in stored.OfType<JObject>())
        {
            var id = f.Value<string>("Id");
            var path = f.Value<string>("Path");
            if (!string.IsNullOrEmpty(path) && !string.IsNullOrEmpty(id))
                uploads.Add((path, id));
            wireFiles.Add(new JObject { ["OrginalName"] = f["OrginalName"], ["Id"] = id });
        }
        d["Files"] = wireFiles;
    }

    // Real: server autonomyPeriodInDays (default 7) dan uzoq yetib bo'lmasa — auth key tozalanadi.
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

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
