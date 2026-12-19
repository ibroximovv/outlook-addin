namespace CommonUtils;

/// <summary>
/// Ma'lumotlar qayerda turadi.
/// Real DB: &lt;user profile&gt;\AppData\Roaming\Public Cache\6CE6C512EA433A7FC5C8841628E7696CD0FF7F2B\MainFolder\core.dll
/// (".dll" — kamuflyaj, papka nomi = SHA-1("Files")).
/// Mock: xuddi shu tuzilma, lekin &lt;kirgan foydalanuvchi&gt;\AppData\Roaming\ProFlowMock\ ichida — haqiqiy agent bilan to'qnashmasin.
///   Konsol rejimi: joriy foydalanuvchining %APPDATA%. Servis rejimi (jarayon SYSTEM): UserSession orqali topilgan
///   kirgan foydalanuvchining %APPDATA% — shunda agent (SYSTEM) foydalanuvchi papkasini ko'radi.
/// Matnli loglar: real %ProgramData%\Temp\Datagaze; mockda SYSTEM bo'lsa %ProgramData%\ProFlowMock\Temp\Datagaze.
/// </summary>
// Barcha fayl yo'llari bir joyda — agent va servis bir xil papkalarni ishlatishi uchun.
public static class DataPaths
{
    // SHA-1('Files') — real agentdagi papka nomi; tuzilma realdagidek bo'lishi uchun saqlangan.
    public const string FolderHash = "6CE6C512EA433A7FC5C8841628E7696CD0FF7F2B";

    // Keshlangan ildiz (foydalanuvchi topilgandan keyin o'zgarmaydi — agent har logon'da qayta ishga tushadi).
    private static string _baseRoot;

    // <kirgan foydalanuvchi %APPDATA%>/ProFlowMock — mockning barcha ma'lumotlari ildizi (o'chirsangiz hammasi noldan boshlanadi).
    public static string BaseRoot
    {
        get
        {
            if (_baseRoot != null) return _baseRoot;
            var appData = UserSession.Current?.RoamingAppData;
            // Servis rejimida foydalanuvchi hali kirmagan bo'lsa — vaqtincha ProgramData (keshlanmaydi, keyin yana qidiriladi).
            if (appData == null) return ProgramDataRoot;
            return _baseRoot = Path.Combine(appData, "ProFlowMock");
        }
    }

    // %ProgramData%/ProFlowMock — foydalanuvchidan mustaqil joy: servis (SYSTEM) loglari shu yerda.
    public static string ProgramDataRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ProFlowMock");

    /// <summary>Real: CleanAllData (131) HAR BIR profilning AppData\Roaming\Public Cache papkasini o'chiradi.</summary>
    // Konsol rejimida — faqat o'zimizniki. Servis rejimida — registry ProfileList'dagi har bir haqiqiy foydalanuvchi profili.
    public static IEnumerable<string> AllProfileBaseRoots()
    {
        if (!UserSession.IsSystem) { yield return BaseRoot; yield break; }

        using var list = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
        foreach (var sid in list?.GetSubKeyNames() ?? Array.Empty<string>())
        {
            // S-1-5-21-... — haqiqiy (lokal yoki domen) foydalanuvchilar; S-1-5-18/19/20 (SYSTEM, LocalService...) emas.
            if (!sid.StartsWith("S-1-5-21-")) continue;
            using var k = list.OpenSubKey(sid);
            if (k?.GetValue("ProfileImagePath") is string profile)
                yield return Path.Combine(Environment.ExpandEnvironmentVariables(profile), "AppData", "Roaming", "ProFlowMock");
        }
    }

    /// <summary>...\Public Cache\&lt;hash&gt;\MainFolder</summary>
    public static string DataRoot => Path.Combine(BaseRoot, "Public Cache", FolderHash, "MainFolder");

    // Lokal SQLite bazasi. Nomi '.dll' — real agentdagi kamuflyajni takrorlaydi.
    public static string DbFile => Path.Combine(DataRoot, "core.dll");

    /// <summary>Kanal yozuvlarining ilova fayllari (Outlook xat ilovalari). Server qabul qilgach o'chiriladi.</summary>
    public static string Attachments => Path.Combine(DataRoot, "att");

    /// <summary>Real: %ProgramData%\Temp\Datagaze\&lt;Y&gt;\&lt;M&gt;\&lt;D&gt;\ — DB ishlamasa zaxira matnli log.</summary>
    public static string TextLogDir
    {
        get
        {
            var now = DateTime.Now;
            // SYSTEM (servis va servis ishga tushirgan agent) — %ProgramData% (real kabi); konsolda — foydalanuvchi papkasi.
            var root = UserSession.IsSystem ? ProgramDataRoot : BaseRoot;
            return Path.Combine(root, "Temp", "Datagaze", now.Year.ToString(), now.Month.ToString(), now.Day.ToString());
        }
    }

    // Zaxira matnli log: DB ishlamay qolganda yoki DB'siz ishlaydigan ProFlowSvc uchun. Xato bo'lsa jim — log yozish dasturni yiqitmasligi kerak.
    public static void AppendTextLog(string file, string line)
    {
        // Qulf: ikki thread bir vaqtda bitta faylga yozsa (masalan servisda "O'ldirildi: ..." va exit handler'dagi
        // "Agent chiqdi" bir millisekundda), ikkinchisi "fayl band" xatosini olib, qatori jim yo'qolardi.
        lock (TextLogGate)
        {
            try
            {
                Directory.CreateDirectory(TextLogDir);
                File.AppendAllText(Path.Combine(TextLogDir, file), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}");
            }
            catch { /* oxirgi chora — jim */ }
        }
    }

    // AppendTextLog uchun jarayon ichidagi qulf.
    private static readonly object TextLogGate = new();
}
