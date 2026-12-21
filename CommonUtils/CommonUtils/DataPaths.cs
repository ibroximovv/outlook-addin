namespace CommonUtils;

/// <summary>
/// Real DB: %APPDATA%\Public Cache\&lt;SHA-1("Files")&gt;\MainFolder\core.dll (".dll" — kamuflyaj).
/// Mock: xuddi shu tuzilma %APPDATA%\ProFlowMock\ ichida. %APPDATA% doim KIRGAN foydalanuvchiniki (servis rejimida ham).
/// </summary>
public static class DataPaths
{
    private const string FolderHash = "6CE6C512EA433A7FC5C8841628E7696CD0FF7F2B";

    private static readonly object TextLogGate = new();
    private static string _baseRoot;

    public static string BaseRoot
    {
        get
        {
            if (_baseRoot != null) return _baseRoot;
            var appData = UserSession.Current?.RoamingAppData;
            // Servis rejimida foydalanuvchi hali kirmagan — vaqtincha ProgramData (keshlanmaydi).
            if (appData == null) return ProgramDataRoot;
            return _baseRoot = Path.Combine(appData, "ProFlowMock");
        }
    }

    private static string ProgramDataRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ProFlowMock");

    // CleanAllData (131): konsolda o'zimizniki, servis rejimida ProfileList'dagi har bir haqiqiy foydalanuvchi.
    public static IEnumerable<string> AllProfileBaseRoots()
    {
        if (!UserSession.IsSystem) { yield return BaseRoot; yield break; }

        using var list = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
        foreach (var sid in list?.GetSubKeyNames() ?? Array.Empty<string>())
        {
            // S-1-5-21-... — haqiqiy foydalanuvchilar (SYSTEM, LocalService... emas).
            if (!sid.StartsWith("S-1-5-21-")) continue;
            using var k = list.OpenSubKey(sid);
            if (k?.GetValue("ProfileImagePath") is string profile)
                yield return Path.Combine(Environment.ExpandEnvironmentVariables(profile), "AppData", "Roaming", "ProFlowMock");
        }
    }

    public static string DataRoot => Path.Combine(BaseRoot, "Public Cache", FolderHash, "MainFolder");

    public static string DbFile => Path.Combine(DataRoot, "core.dll");

    // Outlook xat ilovalari; server qabul qilgach o'chiriladi.
    public static string Attachments => Path.Combine(DataRoot, "att");

    // ...\Temp\Datagaze\<Y>\<M>\<D>\ — SYSTEM bo'lsa %ProgramData%, konsolda foydalanuvchi papkasi.
    // DB ishlamaganda va DB'siz ProFlowSvc uchun. Xato jim — log dasturni yiqitmasin.
    public static void AppendTextLog(string file, string line)
    {
        var now = DateTime.Now;
        var dir = Path.Combine(UserSession.IsSystem ? ProgramDataRoot : BaseRoot,
            "Temp", "Datagaze", now.Year.ToString(), now.Month.ToString(), now.Day.ToString());

        lock (TextLogGate)
        {
            try
            {
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, file), $"{now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}");
            }
            catch { }
        }
    }
}
