namespace CommonUtils.SharedServices;

/// <summary>
/// Real: agent servisga ServiceController.ExecuteCommand(int) yuboradi, SCM uni ProFlowSvc.OnCustomCommand ga yetkazadi.
/// Mock: buyruqlar faqat SCM orqali (sc.exe control ProFlowSvc &lt;kod&gt;).
/// </summary>
public static class HostService
{
    // Windows servis custom command'lari 128..255.
    public enum Commands
    {
        StopAgent = 128,        // agentni o'ldir, qayta ishga tushirma
        StartAgent = 129,       // o'ldir, keyin ishga tushir
        RestartAgent = 130,     // o'ldir; exit handler qayta ishga tushiradi
        CleanAllData = 131,     // har profilning "Public Cache" papkasini o'chir, qayta ishga tushir
        RemoveAgent = 132,      // real: msiexec /x ... /qn PASS=<parol>
        TurnOfComputer = 133,   // real: shutdown /s (mockda faqat log)
        RestartComputer = 134,  // real: shutdown /r (mockda faqat log)
        PoliticsChanged = 135,  // agentni qayta ishga tushir -> policy qayta olinadi
        HasNewUpdates = 136,    // to'xtat, update pack'ni qo'lla, qayta ishga tushir
    }
}
