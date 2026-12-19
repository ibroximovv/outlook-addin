using System.IO.Pipes;
using System.ServiceProcess;
using CommonUtils.Db;

namespace CommonUtils.SharedServices;

/// <summary>
/// Real: CommonUtils/SharedServices/HostService.cs — agent servisga ServiceController.ExecuteCommand(int) yuboradi,
///   SCM uni ProFlowSvc'ning OnCustomCommand(int) metodiga yetkazadi.
/// Mock: avval xuddi shu real yo'l (servis rejimi); servis o'rnatilmagan/ishlamayotgan bo'lsa —
///   AgentInfo.ServiceCommandPipe named pipe (konsol rejimidagi ProFlowSvc shu pipe'ni tinglaydi).
/// </summary>
public static class HostService
{
    // Agent -> servis buyruq kodlari (Windows servis custom command'lari 128..255 oralig'ida bo'ladi).
    public enum Commands
    {
        StopAgent = 128,        // agentni o'ldir, qayta ishga tushirma
        StartAgent = 129,       // xuddi shunday, keyin ishga tushir
        RestartAgent = 130,     // o'ldir; exit handler qayta ishga tushiradi
        CleanAllData = 131,     // har bir profilning "Public Cache" (DB) papkasini o'chir, qayta ishga tushir
        RemoveAgent = 132,      // CA'larni o'chir, msiexec /x ... /qn PASS=<parol>
        TurnOfComputer = 133,   // shutdown /s  (mockda faqat log!)
        RestartComputer = 134,  // shutdown /r  (mockda faqat log!)
        PoliticsChanged = 135,  // agentni qayta ishga tushir -> policy qayta olinadi
        HasNewUpdates = 136,    // hammasini to'xtat, update pack'ni tekshir+qo'lla, qayta ishga tushir
    }

    /// <returns>Servis buyruqni qabul qildimi (servis ishlamayotgan bo'lsa false).</returns>
    // Avval real yo'l (SCM), bo'lmasa mock zaxira (pipe). Ikkalasi ham bo'lmasa false — chaqiruvchi zaxira yo'lni tanlaydi.
    public static bool SendCommand(Commands cmd) => TrySendViaScm(cmd) || TrySendViaPipe(cmd);

    // Real: SCM orqali. Kim yubora oladi — servis ACL'i hal qiladi (SERVICE_USER_DEFINED_CONTROL; default: SYSTEM va Administrators).
    // ExecuteCommand "fire-and-forget": servis buyruqni qabul qilganini bildiradi, natijasini emas.
    private static bool TrySendViaScm(Commands cmd)
    {
        try
        {
            using var sc = new ServiceController(AgentInfo.ServiceName);
            // Status o'qilganda servis umuman yo'q bo'lsa InvalidOperationException tashlanadi.
            if (sc.Status != ServiceControllerStatus.Running) return false; // o'rnatilgan, lekin to'xtagan
            sc.ExecuteCommand((int)cmd);
            if (DB.IsOpen) DB.WriteLog($"Servisga (SCM) buyruq yuborildi: {(int)cmd} {cmd}");
            return true;
        }
        catch (InvalidOperationException)
        {
            // Servis o'rnatilmagan yoki huquq yetmaydi (agent oddiy foydalanuvchi nomidan) — konsol rejimi, pipe'ni sinaymiz.
            return false;
        }
    }

    // Mock: konsol rejimidagi ProFlowSvc'ning named pipe'iga bir qator (raqam) yozadi.
    private static bool TrySendViaPipe(Commands cmd)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", AgentInfo.ServiceCommandPipe, PipeDirection.Out);
            pipe.Connect(2000);
            using var w = new StreamWriter(pipe) { AutoFlush = true };
            w.WriteLine(((int)cmd).ToString());
            if (DB.IsOpen) DB.WriteLog($"Servisga (pipe) buyruq yuborildi: {(int)cmd} {cmd}");
            return true;
        }
        catch (Exception ex)
        {
            if (DB.IsOpen) DB.WriteError("HostService.SendCommand", $"{cmd}: servis javob bermadi ({ex.Message}). ProFlowSvc ishga tushirilganmi?");
            return false;
        }
    }
}
