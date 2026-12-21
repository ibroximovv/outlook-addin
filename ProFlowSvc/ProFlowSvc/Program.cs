using System.Diagnostics;
using System.ServiceProcess;
using CommonUtils;
using CommonUtils.SharedServices;

namespace ProFlowSvc;

/// <summary>
/// Real: ProFlowSvc/Service1.cs — supervisor:
///  * foydalanuvchi kirgach agentni -ip &lt;arg&gt; -isLogon start|LOGON|UNLOCK bilan ishga tushiradi
///  * agent chiqsa 1 s dan keyin qayta ishga tushiradi
///  * xotira watchdog: agent &gt; 2048 MB -&gt; restart
///  * servis buyruqlari 128..136 (HostService.Commands)
/// Mock: servis (LocalSystem) yoki konsol rejimi, yadro bitta. Loglar: servisda %ProgramData%\ProFlowMock\Temp\...,
/// konsolda %APPDATA%\ProFlowMock\Temp\...
/// </summary>
internal static class Program
{
    private static readonly object Gate = new();
    private static Process _agent;
    // true — agent chiqqanda qayta ishga tushirilmaydi.
    private static volatile bool _stopRequested;
    // true — supervisor to'xtayapti: fonda kutayotgan "keyin ishga tushir" vazifalari ham agentni tushirmasin.
    private static volatile bool _shuttingDown;
    private static string _ipArg;

    // Real 30 daqiqa; mockda 1 daqiqa — watchdog ishini ko'rish uchun.
    private static readonly TimeSpan WatchdogPeriod = TimeSpan.FromMinutes(1);

    private static string AgentPath => Path.Combine(AppContext.BaseDirectory, AgentInfo.AgentExe + ".exe");

    private static void Main(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++) if (args[i] == "-ip") _ipArg = args[i + 1];

        // Servis rejimida konsol yo'q — yiqilish sababi faqat error.log da ko'rinadi.
        AppDomain.CurrentDomain.UnhandledException += (_, e) => LogError("Tutilmagan xato: " + e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) => LogError("Tutilmagan Task xatosi: " + e.Exception);

        // Servis ichida (session 0) UserInteractive = false.
        if (Environment.UserInteractive || args.Contains("--console"))
        {
            RunConsole();
            return;
        }

        try { ServiceBase.Run(new SupervisorService()); }
        catch (Exception ex) { LogError("ServiceBase.Run xatosi: " + ex); throw; }
    }

    private static void RunConsole()
    {
        Console.Title = "ProFlowSvc — supervisor (mock)";
        StartSupervisor();
        Console.WriteLine("Supervisor ishlayapti. Chiqish: Ctrl+C (agent ham to'xtatiladi).");
        var exit = new ManualResetEventSlim();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; exit.Set(); };
        exit.Wait();
        StopSupervisor();
    }

    // Hammasi fonda: servisda OnStart ~30 s ichida qaytishi shart (aks holda SCM 1053 xatosi).
    internal static void StartSupervisor()
    {
        Log($"ProFlowSvc ishga tushdi ({(UserSession.IsSystem ? "servis rejimi, SYSTEM" : "konsol rejimi")}). Agent yo'li: " + AgentPath);
        _ = Task.Run(WatchdogLoop);
        _ = Task.Run(() => WaitForUserThenLaunch("start"));
    }

    internal static void StopSupervisor()
    {
        _shuttingDown = true;
        _stopRequested = true;
        KillAgent();
        Log("Supervisor to'xtadi.");
    }

    private static async Task WaitForUserThenLaunch(string isLogon)
    {
        while (!HasUserSession())
        {
            Log("Foydalanuvchi sessiyasi yo'q (explorer.exe / token) — kutilmoqda...");
            await Task.Delay(3000);
        }
        LaunchAgent(isLogon);
    }

    // Logoff paytida explorer bir necha soniya "osilib" qoladi — token ham tekshiriladi.
    private static bool HasUserSession() =>
        Process.GetProcessesByName("explorer").Length > 0 && UserSession.Resolve() != null;

    // logon/unlock/logoff da agent qayta ishga tushadi va foydalanuvchini (DB papkasini) qaytadan aniqlaydi.
    internal static void OnSessionEvent(SessionChangeReason reason, int sessionId)
    {
        Log($"Sessiya hodisasi: {reason} (session {sessionId})");
        switch (reason)
        {
            case SessionChangeReason.SessionLogon:
                RestartAgentFor("LOGON", delayMs: 0);
                break;
            case SessionChangeReason.SessionUnlock:
                RestartAgentFor("UNLOCK", delayMs: 0);
                break;
            case SessionChangeReason.SessionLogoff:
                // Sessiya yopilishini kutib, keyingi foydalanuvchini kutamiz.
                RestartAgentFor("start", delayMs: 5000);
                break;
        }
    }

    private static void RestartAgentFor(string isLogon, int delayMs)
    {
        _stopRequested = true;   // exit handler o'zi "start" bilan qayta tushirmasin
        KillAgent();
        _ = Task.Run(async () =>
        {
            await Task.Delay(delayMs);
            await WaitForUserThenLaunch(isLogon);
        });
    }

    private static void LaunchAgent(string isLogon)
    {
        lock (Gate)
        {
            if (_shuttingDown) return;
            if (_agent is { HasExited: false }) return;
            _stopRequested = false;
            var args = $"-isLogon {isLogon}" + (_ipArg != null ? $" -ip {_ipArg}" : "");
            var psi = new ProcessStartInfo(AgentPath, args) { UseShellExecute = true, WorkingDirectory = AppContext.BaseDirectory };
            _agent = Process.Start(psi);
            _agent!.EnableRaisingEvents = true;
            _agent.Exited += OnAgentExited;
            Log($"Agent ishga tushirildi (pid {_agent.Id}) {args}");
        }
    }

    // Agent chiqsa (yiqilsa yoki o'ldirilsa) 1 s dan keyin qayta ishga tushadi.
    private static void OnAgentExited(object sender, EventArgs e)
    {
        Log($"Agent chiqdi (exit code {SafeExitCode(sender as Process)}).");
        if (_stopRequested) return;
        Thread.Sleep(1000);
        LaunchAgent("start");
    }

    // Faqat AgentInfo.KillList dagilar — mock boshqa jarayonlarga tegmaydi.
    private static void KillAgent()
    {
        foreach (var name in AgentInfo.KillList)
            foreach (var p in Process.GetProcessesByName(name))
            {
                try { p.Kill(); p.WaitForExit(3000); Log($"O'ldirildi: {name} (pid {p.Id})"); }
                catch (Exception ex) { LogError($"{name} o'ldirilmadi: {ex.Message}"); }
            }
    }

    // SupervisorService.OnCustomCommand dan (sc.exe control ProFlowSvc <kod>). Xavfli amallar mockda faqat loglanadi.
    internal static void Execute(HostService.Commands cmd)
    {
        Log($"Buyruq keldi: {(int)cmd} {cmd}");
        switch (cmd)
        {
            case HostService.Commands.StopAgent:
                _stopRequested = true;
                Log("dgzff/dgznf drayverlari to'xtatiladi (mock), agent o'ldiriladi, qayta ishga tushirilmaydi.");
                KillAgent();
                break;

            case HostService.Commands.StartAgent:
                _stopRequested = true;
                KillAgent();
                LaunchAgent("start");
                break;

            case HostService.Commands.RestartAgent:
            case HostService.Commands.PoliticsChanged:
                // Exit handler 1 s dan keyin qayta ishga tushiradi.
                KillAgent();
                break;

            case HostService.Commands.CleanAllData:
                _stopRequested = true;
                KillAgent();
                foreach (var root in DataPaths.AllProfileBaseRoots())
                {
                    try
                    {
                        var dir = Path.Combine(root, "Public Cache");
                        if (!Directory.Exists(dir)) continue;
                        Directory.Delete(dir, true);
                        Log($"O'chirildi: {dir}");
                    }
                    catch (Exception ex) { LogError($"CleanAllData ({root}): {ex.Message}"); }
                }
                LaunchAgent("start");
                break;

            case HostService.Commands.RemoveAgent:
                _stopRequested = true;
                KillAgent();
                Log("Real: interception CA'lar o'chiriladi, keyin 'msiexec /x {product} /qn PASS=<upass>'. Mock: faqat to'xtatildi.");
                break;

            case HostService.Commands.TurnOfComputer:
                Log("Real: shutdown /s /t 0. MOCK: kompyuter O'CHIRILMAYDI.");
                break;

            case HostService.Commands.RestartComputer:
                Log("Real: shutdown /r /t 0. MOCK: kompyuter QAYTA YUKLANMAYDI.");
                break;

            case HostService.Commands.HasNewUpdates:
                _stopRequested = true;
                KillAgent();
                Log("Real: updates\\ dagi HAR BIR fayl Datagaze Authenticode imzosi (CodeSigningSpkiSha256) bilan tekshiriladi " +
                    "yoki almashtiriladigan fayl bilan bayt-ma-bayt bir xil bo'lishi kerak; so'ng nusxalanadi. Mock: tekshiruv/nusxa yo'q.");
                LaunchAgent("start");
                break;

            default:
                LogError($"Noma'lum buyruq: {(int)cmd}");
                break;
        }
    }

    private static async Task WatchdogLoop()
    {
        while (true)
        {
            await Task.Delay(WatchdogPeriod);
            CheckMemory(AgentInfo.AgentExe, 2048);
        }
    }

    // Chegaradan oshsa o'ldiriladi — exit handler agentni qayta tushiradi.
    private static void CheckMemory(string name, long limitMb)
    {
        foreach (var p in Process.GetProcessesByName(name))
        {
            try
            {
                long mb = p.PrivateMemorySize64 / (1024 * 1024);
                if (mb > limitMb)
                {
                    Log($"Watchdog: {name} {mb} MB > {limitMb} MB -> restart");
                    p.Kill();
                }
            }
            catch { }
        }
    }

    // Servisda DB yo'q — konsol + matnli fayl.
    private static void Log(string s)
    {
        Console.WriteLine($"{DateTime.Now:HH:mm:ss} [svc] {s}");
        DataPaths.AppendTextLog("log.log", s);
    }

    private static void LogError(string s)
    {
        // Avval faylga: servisda konsol yo'q, Console.ForegroundColor IOException tashlaydi.
        DataPaths.AppendTextLog("error.log", s);
        try
        {
            var old = Console.ForegroundColor;
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"{DateTime.Now:HH:mm:ss} [svc] {s}");
            Console.ForegroundColor = old;
        }
        catch (IOException) { }
    }

    private static string SafeExitCode(Process p)
    {
        try { return p?.ExitCode.ToString() ?? "?"; } catch { return "?"; }
    }
}
