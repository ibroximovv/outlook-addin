using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace CommonUtils;

/// <summary>
/// Real: agent LocalSystem nomidan ishlaydi, ma'lumotlari esa KIRGAN foydalanuvchi profilida.
/// Mock: jarayon SYSTEM bo'lsa faol sessiya topilib, WTSQueryUserToken bilan uning tokeni olinadi;
/// konsol rejimida "kirgan foydalanuvchi" = joriy jarayon egasi.
/// </summary>
public static class UserSession
{
    // Servis rejimi belgisi: ProFlowSvc servis bo'lsa SYSTEM, u ishga tushirgan agent ham.
    public static bool IsSystem { get; } = WindowsIdentity.GetCurrent().IsSystem;

    public sealed record LoggedOnUser(string UserName, string Domain, string Sid, string RoamingAppData);

    private static LoggedOnUser _cached;

    // null keshlanmaydi — foydalanuvchi kirgach qayta qidiriladi.
    public static LoggedOnUser Current => _cached ??= Resolve();

    public static LoggedOnUser Resolve()
    {
        if (!IsSystem)
        {
            return new LoggedOnUser(Environment.UserName, Environment.UserDomainName,
                WindowsIdentity.GetCurrent().User?.Value, Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        }

        var sessionId = FindUserSessionId();
        if (sessionId == null) return null;

        using var token = QueryUserToken(sessionId.Value);
        if (token == null) return null;

        using var id = new WindowsIdentity(token.DangerousGetHandle());
        var parts = id.Name.Split('\\', 2);
        var domain = parts.Length == 2 ? parts[0] : "";

        // %APPDATA% foydalanuvchi tokeni bilan so'raladi — redirect qilingan papka ham to'g'ri chiqadi.
        return new LoggedOnUser(parts[^1], domain, id.User?.Value, GetRoamingAppData(token));
    }

    // Avval konsol sessiyasi, bo'lmasa explorer.exe ishlayotgan birinchi sessiya (masalan RDP). 0 — servislar sessiyasi.
    private static int? FindUserSessionId()
    {
        uint console = WTSGetActiveConsoleSessionId();
        if (console != 0xFFFFFFFF && HasUser((int)console)) return (int)console;

        foreach (var p in Process.GetProcessesByName("explorer"))
        {
            using (p)
            {
                if (p.SessionId != 0 && HasUser(p.SessionId)) return p.SessionId;
            }
        }
        return null;
    }

    // Login ekranida token yo'q.
    private static bool HasUser(int sessionId)
    {
        using var t = QueryUserToken(sessionId);
        return t != null;
    }

    // Faqat SYSTEM chaqira oladi (SeTcbPrivilege).
    private static SafeAccessTokenHandle QueryUserToken(int sessionId) =>
        WTSQueryUserToken((uint)sessionId, out var h) ? new SafeAccessTokenHandle(h) : null;

    // FOLDERID_RoamingAppData
    private static readonly Guid FolderIdRoamingAppData = new("3EB685DB-65F9-4CF6-A03A-E3EF65729F3D");

    private static string GetRoamingAppData(SafeAccessTokenHandle token)
    {
        int hr = SHGetKnownFolderPath(FolderIdRoamingAppData, 0, token.DangerousGetHandle(), out var p);
        try { return hr == 0 ? Marshal.PtrToStringUni(p) : null; }
        finally { Marshal.FreeCoTaskMem(p); }
    }

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSQueryUserToken(uint sessionId, out IntPtr phToken);

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);
}
