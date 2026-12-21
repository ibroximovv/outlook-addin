using System.Security.Cryptography;
using System.Text;
using CommonUtils;
using CommonUtils.Db;

namespace ProFlow.services;

/// <summary>
/// Real: HKLM\SOFTWARE\Datagaze\DLP\InstallationId — birinchi startda yaratilgan GUID (= pcId).
/// oldPcId — eski hardware MD5, server eski yozuvlarni bog'lashi uchun.
/// </summary>
public static class InstallationId
{
    public static void Load()
    {
        var id = DlpRegistry.Read("InstallationId");
        if (string.IsNullOrEmpty(id))
        {
            id = Guid.NewGuid().ToString();
            DlpRegistry.Write("InstallationId", id);
            DB.WriteLog($"Yangi InstallationId yaratildi: {id}");
        }
        AgentConfiguration.PcId = id;

        // Mockda "hardware": mashina nomi + protsessorlar soni + OS versiyasi.
        var hw = $"{Environment.MachineName}|{Environment.ProcessorCount}|{Environment.OSVersion}";
        AgentConfiguration.OldPcId = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(hw)));
        DB.WriteLog($"pcId = {id}, oldPcId = {AgentConfiguration.OldPcId}");
    }
}
