using CommonUtils.Db;
using Microsoft.Win32;

namespace CommonUtils;

/// <summary>
/// Real: AgentConfiguration — ish vaqtidagi holat (xotirada) + Configurations jadvalidagi kesh.
/// </summary>
public static class AgentConfiguration
{
    public static string ServerAddress { get; set; }

    // MainSender har siklda yangilaydi. false bo'lsa InjectorListener backend'ga urinmaydi.
    public static volatile bool IsServerHealthy;

    public static string PcId { get; set; }
    public static string OldPcId { get; set; }

    public static string AuthKey
    {
        get => Get("authKey");
        set => Set("authKey", value);
    }

    public static DateTime? LastSuccessfulConnect
    {
        get => DateTime.TryParse(Get("lastSuccessfulConnect"), out var d) ? d : null;
        set => Set("lastSuccessfulConnect", value?.ToString("yyyy-MM-dd HH:mm:ss"));
    }

    public static string Get(string key) =>
        DB.Scalar("SELECT Value FROM Configurations WHERE Key = @k", ("@k", key)) as string;

    // Oq ro'yxatda yo'q kalit rad etiladi — aks holda Cleanup uni startda o'chirib yuborardi.
    public static void Set(string key, string value)
    {
        if (!DbSchema.ConfigurationKeys.Contains(key))
            throw new InvalidOperationException($"'{key}' Configurations oq ro'yxatida yo'q (DbSchema.ConfigurationKeys).");
        DB.Execute(@"INSERT INTO Configurations (Key, Value, UpdatedAt) VALUES (@k, @v, @t)
                     ON CONFLICT(Key) DO UPDATE SET Value = excluded.Value, UpdatedAt = excluded.UpdatedAt",
            ("@k", key), ("@v", value), ("@t", DB.Now()));
    }

    // Server o'chiq bo'lsa ham oxirgi ma'lum policy bilan ishlash uchun.
    public static void LoadCached()
    {
        var json = Get("dlpPolicy");
        if (string.IsNullOrEmpty(json))
        {
            DB.WriteLog("Keshda policy yo'q — server javobini kutamiz. Modul kalitlarisiz agent deyarli hech narsa yozmaydi.");
            return;
        }
        DlpRule.Load(json);
        DB.WriteLog("Keshdagi policy yuklandi (Configurations.dlpPolicy).");
    }
}

/// <summary>
/// Real: HKLM\SOFTWARE\Datagaze\DLP. Mock: servis rejimida HKLM\Software\ProFlowMock\DLP, konsolda HKCU.
/// </summary>
public static class DlpRegistry
{
    // SYSTEM'ning HKCU'sini (HKU\S-1-5-18) hech kim ko'rmaydi — servis rejimida HKLM.
    private static RegistryKey Hive => UserSession.IsSystem ? Registry.LocalMachine : Registry.CurrentUser;

    public static string Read(string name)
    {
        using var k = Hive.OpenSubKey(AgentInfo.RegistryPath);
        return k?.GetValue(name) as string;
    }

    public static void Write(string name, string value)
    {
        using var k = Hive.CreateSubKey(AgentInfo.RegistryPath);
        k.SetValue(name, value);
    }
}
