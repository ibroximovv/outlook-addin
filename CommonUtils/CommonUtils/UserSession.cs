using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace CommonUtils;

/// <summary>
/// Real: agent LocalSystem nomidan ishlaydi, lekin ma'lumotlari KIRGAN FOYDALANUVCHI profilida (SID orqali, KNOWLEDGEBASE §6),
///   helper esa foydalanuvchi sessiyasida ishga tushadi (§2; mockda helper yo'q).
/// Mock: xuddi shu g'oya. Jarayon SYSTEM bo'lsa ("servis rejimi") faol foydalanuvchi sessiyasini topamiz va
///   WTSQueryUserToken bilan uning tokenini olamiz (explorer tokenini dublikat qilishning soddaroq ekvivalenti).
///   Konsol rejimida (jarayonni foydalanuvchi o'zi ishga tushirgan) — "kirgan foydalanuvchi" = joriy jarayon egasi.
/// Barcha Win32 P/Invoke'lar shu faylda — boshqa joyda DllImport yo'q.
/// </summary>
public static class UserSession
{
    // Jarayon LocalSystem (S-1-5-18) nomidan ishlayaptimi. Mockda bu "servis rejimi" belgisi:
    // ProFlowSvc servis bo'lsa SYSTEM, u ishga tushirgan agent ham SYSTEM. Bir marta hisoblanadi (o'zgarmaydi).
    public static bool IsSystem { get; } = WindowsIdentity.GetCurrent().IsSystem;

    /// <summary>Kirgan foydalanuvchi haqida kerakli hamma narsa.</summary>
    // SessionId — foydalanuvchi sessiyasi; UserName/Domain/Sid — serverga register; RoamingAppData — DB qayerda.
    public sealed record LoggedOnUser(int SessionId, string UserName, string Domain, string Sid, string RoamingAppData);

    private static LoggedOnUser _cached;

    // Kirgan foydalanuvchi (topilmasa null). Topilgani keshlanadi: servis agentni har logon/unlock/logoff'da
    // qayta ishga tushiradi, shuning uchun bitta agent jarayoni davomida foydalanuvchi o'zgarmaydi.
    // null keshlanmaydi — keyingi chaqiruvda yana qidiriladi.
    public static LoggedOnUser Current => _cached ??= Resolve();

    // Keshsiz aniqlash.
    public static LoggedOnUser Resolve()
    {
        // Konsol rejimi: men = foydalanuvchi. %APPDATA% ham, HKCU ham o'zimniki.
        if (!IsSystem)
        {
            using var me = Process.GetCurrentProcess();
            return new LoggedOnUser(me.SessionId, Environment.UserName, Environment.UserDomainName,
                WindowsIdentity.GetCurrent().User?.Value, Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        }

        // Servis rejimi: foydalanuvchi sessiyasini topamiz.
        var sessionId = FindUserSessionId();
        if (sessionId == null) return null;

        using var token = QueryUserToken(sessionId.Value);
        if (token == null) return null;

        // Token -> WindowsIdentity: "DOMEN\user" nomi va SID.
        using var id = new WindowsIdentity(token.DangerousGetHandle());
        var parts = id.Name.Split('\\', 2);
        var domain = parts.Length == 2 ? parts[0] : "";
        var user = parts[^1];

        // Shu foydalanuvchining %APPDATA% (Roaming) papkasi — uning tokeni bilan so'raymiz,
        // shunda "C:\Users\<user>\AppData\Roaming" (yoki redirect qilingan joy) to'g'ri chiqadi.
        var appData = GetRoamingAppData(token);
        return new LoggedOnUser(sessionId.Value, user, domain, id.User?.Value, appData);
    }

    // Qaysi sessiyada foydalanuvchi ishlayapti:
    //  1) konsol (monitor/klaviatura ulangan) sessiyasi — unda kimdir kirgan bo'lsa shu;
    //  2) aks holda explorer.exe ishlayotgan birinchi foydalanuvchi sessiyasi (masalan Windows Server'ga RDP orqali kirilgan).
    private static int? FindUserSessionId()
    {
        uint console = WTSGetActiveConsoleSessionId();
        if (console != 0xFFFFFFFF && HasUser((int)console)) return (int)console;

        foreach (var p in Process.GetProcessesByName("explorer"))
        {
            using (p)
            {
                // Session 0 — servislar sessiyasi, u yerda foydalanuvchi yo'q.
                if (p.SessionId != 0 && HasUser(p.SessionId)) return p.SessionId;
            }
        }
        return null;
    }

    // Sessiyada kirgan foydalanuvchi bormi (token olinadimi). Login ekranida token yo'q — false.
    private static bool HasUser(int sessionId)
    {
        using var t = QueryUserToken(sessionId);
        return t != null;
    }

    // Sessiya egasining PRIMARY tokeni. Faqat SYSTEM chaqira oladi (SeTcbPrivilege kerak). Xato bo'lsa null.
    public static SafeAccessTokenHandle QueryUserToken(int sessionId) =>
        WTSQueryUserToken((uint)sessionId, out var h) ? new SafeAccessTokenHandle(h) : null;

    // FOLDERID_RoamingAppData — %APPDATA% ning "known folder" identifikatori.
    private static readonly Guid FolderIdRoamingAppData = new("3EB685DB-65F9-4CF6-A03A-E3EF65729F3D");

    // Berilgan foydalanuvchi tokeni bo'yicha uning %APPDATA% yo'li.
    private static string GetRoamingAppData(SafeAccessTokenHandle token)
    {
        int hr = SHGetKnownFolderPath(FolderIdRoamingAppData, 0, token.DangerousGetHandle(), out var p);
        try { return hr == 0 ? Marshal.PtrToStringUni(p) : null; }
        finally { Marshal.FreeCoTaskMem(p); } // shell ajratgan xotirani qaytarish shart
    }

    // ------------------------------------------------------------------ Win32

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSQueryUserToken(uint sessionId, out IntPtr phToken);

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);

}
