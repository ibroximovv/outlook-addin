using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace CommonUtils;

/// <summary>
/// Windows Event Log'ga yozish (Event Viewer -> Windows Logs -> Application, source "ProFlowMock").
///
/// FAQAT MOCKDA: real agent Event Log'ga yozmaydi (loglar — DB va matnli fayl, KNOWLEDGEBASE §6).
/// Bu yerda Event Viewer'da agentning server bilan aloqasini kuzatish qulay bo'lishi uchun qo'shilgan.
///
/// Nima yoziladi (hammasi emas — agent ko'p log yozadi, Application jurnali tez to'lib ketardi):
///   * barcha xatolar (DB.WriteError)                         -> Error
///   * server bilan aloqa: register, 401, ServerRejected, ... -> Warning / Information (Rules ro'yxati)
///
/// Old shart — source bir marta ro'yxatdan o'tkazilgan bo'lishi kerak (admin huquqi bilan):
///   New-EventLog -LogName Application -Source ProFlowMock
/// Source yo'q bo'lsa — hech narsa yozilmaydi va xato ham chiqmaydi (agent ishlashda davom etadi).
/// Source agent ishlab turganda qo'shilsa — agentni qayta ishga tushirish kerak (tekshiruv start'da bir marta bo'ladi).
///
/// System.Diagnostics.EventLog paketi o'rniga to'g'ridan-to'g'ri advapi32 ishlatilgan: qo'shimcha NuGet paket kerak emas.
/// </summary>
public static class EventLogSink
{
    public const string Source = "ProFlowMock";

    public enum Level : ushort
    {
        Error = 0x0001,       // EVENTLOG_ERROR_TYPE
        Warning = 0x0002,     // EVENTLOG_WARNING_TYPE
        Information = 0x0004, // EVENTLOG_INFORMATION_TYPE
    }

    // Event ID — Event Viewer'da filtrlash uchun: 1000 server aloqasi, 3000 xato, 4000 backend HTTP trafigi.
    public const uint IdServer = 1000, IdError = 3000, IdHttp = 4000;

    /// <summary>
    /// Qaysi log qatori Event Log'ga tushishini hal qiladigan qoidalar. Birinchi mos kelgan qoida ishlaydi —
    /// shuning uchun aniqroq (Warning) qoidalar umumiy "register:" (Information) dan OLDIN turadi.
    /// </summary>
    private static readonly (string Marker, Level Level)[] Rules =
    {
        ("ServerRejected", Level.Warning),                  // server 200 + errors[] — kontrakt mos emas
        ("Yuborilmadi", Level.Warning),                     // kanal yuborilmadi (HTTP xato)
        ("401 —", Level.Warning),                           // "401 — auth key yaroqsiz" (faqat "401" emas: pcId GUID'ida ham uchrashi mumkin)
        ("register: rad etildi", Level.Warning),
        ("register: so'rov validatsiyadan", Level.Warning), // majburiy maydon yetishmaydi
        ("register: vaqtinchalik rad", Level.Warning),      // purge (retryable)
        ("register: success=false", Level.Warning),         // litsenziyasiz token
        ("OFFLINE", Level.Warning),                         // "Server holati o'zgardi: OFFLINE"
        ("Autonomy period", Level.Warning),                 // uzoq offline -> token tozalandi
        ("register:", Level.Information),                   // server javobi (HTTP 200 {...})
        ("Serverda ro'yxatdan o'tildi", Level.Information),
        ("Policy olindi", Level.Information),
        ("Server holati o'zgardi", Level.Information),      // ONLINE
        ("Server: ", Level.Information),                    // "Server: 192.168.100.21, health = OK"
    };

    // Source handle'i — birinchi yozishda bir marta ochiladi. IntPtr.Zero = source yo'q, yozilmaydi.
    private static readonly Lazy<IntPtr> _handle = new(Open);

    /// <summary>Oddiy log qatori: Rules'ga mos kelsa yoziladi, aks holda e'tiborsiz qoldiriladi.</summary>
    public static void FromLog(string process, string message)
    {
        if (string.IsNullOrEmpty(message)) return;
        foreach (var (marker, level) in Rules)
        {
            if (message.Contains(marker, StringComparison.Ordinal))
            {
                Write(level, IdServer, process, message);
                return;
            }
        }
    }

    /// <summary>Xato — har doim yoziladi.</summary>
    public static void FromError(string process, string source, string message, string stack) =>
        Write(Level.Error, IdError, process, $"{source}: {message}" + (string.IsNullOrEmpty(stack) ? "" : $"\r\n\r\n{stack}"));


    /// <summary>
    /// Backend REST almashinuvi (HttpLoggingHandler): so'rov va javob bitta yozuvda. Event ID 4000.
    /// Information — 2xx; Warning — 4xx/5xx yoki javob kelmagan (status 0).
    /// Event Viewer'da faqat shularni ko'rish: Application -> Filter Current Log -> Event IDs: 4000.
    /// </summary>
    public static void FromHttp(string process, string method, string url, int status, long durationMs, string request, string response)
    {
        var level = status is >= 200 and < 400 ? Level.Information : Level.Warning;
        var head = $"{method} {url} -> {(status == 0 ? "JAVOB YO'Q" : "HTTP " + status)} ({durationMs} ms)";
        Write(level, IdHttp, process, $"{head}\r\n\r\n>>> SO'ROV\r\n{request}\r\n\r\n<<< JAVOB\r\n{response}");
    }

    // Bitta yozuv. Hech qachon exception chiqarmaydi — log yozish agentni yiqitmasligi kerak.
    public static void Write(Level level, uint eventId, string process, string message)
    {
        try
        {
            var h = _handle.Value;
            if (h == IntPtr.Zero) return;
            // Bitta satr ~31 839 belgidan oshmasligi kerak (ReportEvent cheklovi).
            var text = $"[{process}] {message}";
            if (text.Length > 30000) text = text[..30000] + " …";
            ReportEventW(h, (ushort)level, 0, eventId, IntPtr.Zero, 1, 0, new[] { text }, IntPtr.Zero);
        }
        catch { /* jim */ }
    }

    // Source ro'yxatdan o'tganmi (registry'ni o'qish admin talab qilmaydi) va handle ochish.
    // Ro'yxatdan o'tmagan source'ga ham Windows yozadi, lekin Event Viewer xabar o'rniga
    // "The description for Event ID ... cannot be found" ko'rsatadi — shuning uchun bunday holatda umuman yozmaymiz.
    private static IntPtr Open()
    {
        try
        {
            if (!OperatingSystem.IsWindows()) return IntPtr.Zero;
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\EventLog\Application\{Source}");
            if (key == null) return IntPtr.Zero;
            return RegisterEventSourceW(null, Source);
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    // advapi32: source handle'ini ochish va yozuv qo'shish. Handle jarayon tugaguncha ochiq qoladi.
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr RegisterEventSourceW(string lpUNCServerName, string lpSourceName);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ReportEventW(IntPtr hEventLog, ushort wType, ushort wCategory, uint dwEventID,
        IntPtr lpUserSid, ushort wNumStrings, uint dwDataSize, string[] lpStrings, IntPtr lpRawData);
}
