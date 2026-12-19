using CommonUtils.Db;
using Microsoft.Win32;

namespace CommonUtils;

/// <summary>
/// Real: AgentConfiguration (Configurations.cs) — ish vaqtidagi holat + Configurations jadvalidagi kesh.
/// </summary>
// Agentning ish vaqtidagi holati. Ba'zi xossalar faqat xotirada (ServerAddress, IsServerHealthy), ba'zilari Configurations jadvalida — restartdan keyin ham saqlanib qoladi.
public static class AgentConfiguration
{
    /// <summary>Tanlangan server manzili (ServerControl.GetServerAddress).</summary>
    // Qaysi serverga ulanayotganimiz — DlpApiClient shu manzilni ishlatadi.
    public static string ServerAddress { get; set; }

    /// <summary>Oxirgi health check natijasi. Har bir modulning blockIfOffline qarori shunga qaraydi.</summary>
    public static volatile bool IsServerHealthy;

    // Qurilma identifikatori (InstallationId.Load to'ldiradi) — server agentni shu bilan taniydi.
    // OldPcId — eski usuldagi ID: server eski yozuvlarni yangi ID ga bog'lashi uchun.
    public static string PcId { get; set; }
    public static string OldPcId { get; set; }

    // Server bergan kalit. DB'da saqlanadi, chunki har restartda qayta ro'yxatdan o'tmaslik kerak.
    public static string AuthKey
    {
        get => Get("authKey");
        set => Set("authKey", value);
    }

    // Server bilan oxirgi muvaffaqiyatli aloqa vaqti — autonomy muddatini hisoblash uchun (MainSender.CheckAutonomy).
    public static DateTime? LastSuccessfulConnect
    {
        get => DateTime.TryParse(Get("lastSuccessfulConnect"), out var d) ? d : null;
        set => Set("lastSuccessfulConnect", value?.ToString("yyyy-MM-dd HH:mm:ss"));
    }

    // ----------------------------------------------------------- Configurations jadvali (raw SQL)

    // Configurations jadvalidan bitta kalit qiymatini o'qiydi (yo'q bo'lsa null).
    public static string Get(string key) =>
        DB.Scalar("SELECT Value FROM Configurations WHERE Key = @k", ("@k", key)) as string;

    // Kalitni yozadi (UPSERT). Oq ro'yxatda bo'lmagan kalitni rad etadi — aks holda Cleanup uni startda o'chirib yuboradi va xato jim yo'qoladi.
    public static void Set(string key, string value)
    {
        if (!DbSchema.ConfigurationKeys.Contains(key))
            throw new InvalidOperationException($"'{key}' Configurations oq ro'yxatida yo'q (DbSchema.ConfigurationKeys).");
        DB.Execute(@"INSERT INTO Configurations (Key, Value, UpdatedAt) VALUES (@k, @v, @t)
                     ON CONFLICT(Key) DO UPDATE SET Value = excluded.Value, UpdatedAt = excluded.UpdatedAt",
            ("@k", key), ("@v", value), ("@t", DB.Now()));
    }

    /// <summary>Start paytida keshdagi policy'ni yuklash (server o'chiq bo'lsa ham agent ishlay olishi uchun).</summary>
    // Start paytida chaqiriladi: server o'chiq bo'lsa ham oxirgi ma'lum policy bilan ishlay olish uchun.
    public static void LoadCached()
    {
        var json = Get("dlpPolicy");
        if (!string.IsNullOrEmpty(json))
        {
            DlpRule.Load(json);
            DB.WriteLog("Keshdagi policy yuklandi (Configurations.dlpPolicy).");
        }
        else
        {
            DB.WriteLog("Keshda policy yo'q — server javobini kutamiz. Modul kalitlarisiz agent deyarli hech narsa yozmaydi.");
        }
    }
}

/// <summary>
/// Real: registry HKLM\SOFTWARE\Datagaze\DLP (DlpRegistry orqali).
/// Mock: servis rejimida (jarayon SYSTEM) HKLM\Software\ProFlowMock\DLP — installer serverList'ni ham shu yerga yozadi;
///   konsol rejimida HKCU\Software\ProFlowMock\DLP — admin huquqisiz ishlash uchun (HKLM'ga oddiy foydalanuvchi yoza olmaydi).
/// </summary>
// Registry'da kichik sozlamalarni (InstallationId, serverList, SelfHardening) saqlash uchun yordamchi.
public static class DlpRegistry
{
    // Qaysi "hive": SYSTEM nomidan HKCU — bu SYSTEM'ning o'z kaliti (HKU\S-1-5-18), hech kim ko'rmaydi; shuning uchun HKLM.
    private static RegistryKey Hive => UserSession.IsSystem ? Registry.LocalMachine : Registry.CurrentUser;

    // Registry qiymatini o'qiydi; kalit yoki qiymat yo'q bo'lsa null.
    public static string Read(string name)
    {
        using var k = Hive.OpenSubKey(AgentInfo.RegistryPath);
        return k?.GetValue(name) as string;
    }

    // Kalit bo'lmasa yaratadi va qiymatni yozadi.
    public static void Write(string name, string value)
    {
        using var k = Hive.CreateSubKey(AgentInfo.RegistryPath);
        k.SetValue(name, value);
    }
}
