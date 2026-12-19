using System.Diagnostics;
using System.IO.Pipes;
using System.ServiceProcess;
using CommonUtils;
using CommonUtils.SharedServices;

namespace ProFlowSvc;

/// <summary>
/// Real: ProFlowSvc/Service1.cs — supervisor.
///  * explorer.exe paydo bo'lgach (user sessiyasi bor) agentni -ip &lt;arg&gt; -isLogon start|LOGON|UNLOCK bilan ishga tushiradi
///  * agent chiqsa 1 s dan keyin qayta ishga tushiradi
///  * har 30 daqiqada xotira watchdog: agent &gt; 2048 MB -&gt; restart (realda helper ham; mockda helper yo'q)
///  * servis buyruqlari 128..136 (HostService.Commands)
///  * per-org exe nomlari (AgentProcessName/MonitorProcessName) — mockda yo'q
/// Loglari: %ProgramData%\Temp\Datagaze\&lt;Y&gt;\&lt;M&gt;\&lt;D&gt;\log.log / error.log (10 kundan keyin o'chiriladi).
/// Mock: ikki rejim, bitta yadro (StartSupervisor/StopSupervisor/Execute):
///  * servis (sc create / installer, LocalSystem) — SupervisorService : ServiceBase; buyruqlar OnCustomCommand, sessiya
///    hodisalari OnSessionChange; loglar %ProgramData%\ProFlowMock\Temp\Datagaze\...
///  * konsol (o'zingiz ishga tushirsangiz yoki --console) — Ctrl+C; buyruqlar named pipe; loglar %APPDATA%\ProFlowMock\Temp\...
/// </summary>
internal static class Program
{
    // Agentni ikki marta parallel ishga tushirib yubormaslik uchun qulf.
    private static readonly object Gate = new();
    // Hozir ishlayotgan agent jarayoni.
    private static Process _agent;
    // true bo'lsa agent chiqqanda qayta ishga tushirilmaydi (ataylab to'xtatilgan).
    private static volatile bool _stopRequested;
    // true — supervisor butunlay to'xtayapti (servis Stop/Shutdown yoki Ctrl+C): fonda kutib turgan
    // "keyin ishga tushir" vazifalari (sessiya hodisalari) ham agentni qayta tushirmasligi kerak.
    private static volatile bool _shuttingDown;
    // -ip argumenti agentga uzatiladi.
    private static string _ipArg;

    // Mock: 30 daqiqa o'rniga 1 daqiqa — watchdog ishini ko'rish uchun.
    private static readonly TimeSpan WatchdogPeriod = TimeSpan.FromMinutes(1);

    // Kirish nuqtasi: servis sifatida (SCM ishga tushirgan) yoki konsol sifatida ishlaydi.
    private static void Main(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++) if (args[i] == "-ip") _ipArg = args[i + 1];

        // Foydalanuvchi o'zi ishga tushirgan (UserInteractive) yoki --console berilgan — konsol rejimi.
        // Servis ichida (session 0, ko'rinadigan ish stoli yo'q) UserInteractive = false.
        bool consoleMode = Environment.UserInteractive || args.Contains("--console");

        // Tuzatish diagnostikasi: servis jim yiqilmasligi uchun yakuniy xatolarni error.log ga yozamiz.
        // Servis rejimida konsol yo'q — sabab faqat shu faylda ko'rinadi.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            LogError("Tutilmagan xato: " + e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) =>
            LogError("Tutilmagan Task xatosi: " + e.Exception);

        if (consoleMode) RunConsole();
        else
        {
            try { ServiceBase.Run(new SupervisorService()); } // SCM'ga ulanadi va servis to'xtaguncha shu yerda bloklanadi
            catch (Exception ex) { LogError("ServiceBase.Run xatosi: " + ex); throw; }
        }
    }

    // Konsol rejimi: yadroni ishga tushiradi va Ctrl+C gacha kutadi.
    private static void RunConsole()
    {
        // Console.Title faqat shu yerda — servisda konsol yo'q, exception tashlashi mumkin.
        Console.Title = "ProFlowSvc — supervisor (mock)";
        StartSupervisor(withCommandPipe: true); // konsolda SCM yo'q — buyruqlar named pipe orqali keladi
        Console.WriteLine("Supervisor ishlayapti. Chiqish: Ctrl+C (agent ham to'xtatiladi).");
        var exit = new ManualResetEventSlim();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; exit.Set(); };
        exit.Wait();
        StopSupervisor();
    }

    // Yadro (ikkala rejim uchun umumiy): pipe, watchdog va "foydalanuvchini kutib agentni boshlash" — hammasi fonda,
    // chunki servisda OnStart ~30 s ichida qaytishi shart (aks holda SCM 1053 xatosini beradi).
    internal static void StartSupervisor(bool withCommandPipe)
    {
        Log($"ProFlowSvc ishga tushdi ({(UserSession.IsSystem ? "servis rejimi, SYSTEM" : "konsol rejimi")}). Agent yo'li: " + AgentPath);
        // Real: buyruqlar SCM -> OnCustomCommand orqali. Mock: konsol rejimida SCM yo'q — named pipe orqali.
        // Servis rejimida pipe ochilmaydi: ortiqcha "kirish eshigi" kerak emas.
        if (withCommandPipe) _ = Task.Run(CommandPipeLoop);
        _ = Task.Run(WatchdogLoop);
        _ = Task.Run(() => WaitForUserThenLaunch("start"));
    }

    // Real: user sessiyasi bo'lmaguncha (explorer.exe yo'q) kutadi, keyin agentni ishga tushiradi.
    // await Task.Delay — kutish paytida thread pool thread'ini band qilmaydi (Thread.Sleep'dan farqi).
    private static async Task WaitForUserThenLaunch(string isLogon)
    {
        while (!HasUserSession())
        {
            Log("Foydalanuvchi sessiyasi yo'q (explorer.exe / token) — kutilmoqda...");
            await Task.Delay(3000);
        }
        LaunchAgent(isLogon);
    }

    // Foydalanuvchi kirganmi: explorer.exe bor VA (servis rejimida) uning sessiyasidan token olinadi.
    // Faqat explorer'ga qarash yetmaydi: logoff paytida explorer bir necha soniya "osilib" qoladi.
    private static bool HasUserSession() =>
        Process.GetProcessesByName("explorer").Length > 0 && UserSession.Resolve() != null;

    // ------------------------------------------------------------------ sessiya hodisalari

    /// <summary>
    /// Real: servis sessiya hodisalarini (logon/unlock/logoff) agentga uzatadi — agent -isLogon LOGON|UNLOCK bilan qayta ishga tushadi.
    /// Mock: xuddi shunday. Qayta ishga tushgan agent foydalanuvchini (DB papkasi) qaytadan aniqlaydi.
    /// </summary>
    // SupervisorService.OnSessionChange'dan (fon thread'da) chaqiriladi.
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
                // Foydalanuvchi chiqdi — uning sessiyasi yopilishini biroz kutib, keyingi foydalanuvchini kutamiz.
                RestartAgentFor("start", delayMs: 5000);
                break;
            default:
                // Lock, RemoteConnect/Disconnect, ConsoleConnect... — mockda faqat log.
                break;
        }
    }

    // Agentni to'xtatib, foydalanuvchi sessiyasi bo'lganda berilgan sabab (-isLogon) bilan qayta ishga tushiradi.
    private static void RestartAgentFor(string isLogon, int delayMs)
    {
        _stopRequested = true;   // exit handler o'zi "start" bilan qayta tushirib yubormasin
        KillAgent();
        _ = Task.Run(async () =>
        {
            await Task.Delay(delayMs);
            await WaitForUserThenLaunch(isLogon);
        });
    }

    // Agent exe yo'li — supervisor bilan bitta papkada (dist-debug).
    private static string AgentPath => Path.Combine(AppContext.BaseDirectory, AgentInfo.AgentExe + ".exe");

    // Agentni ishga tushiradi (allaqachon ishlayotgan bo'lsa — hech narsa qilmaydi) va chiqishini kuzatadi.
    private static void LaunchAgent(string isLogon)
    {
        lock (Gate)
        {
            if (_shuttingDown) return;                    // servis to'xtayapti — hech narsa ishga tushirmaymiz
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

    // Agent chiqsa (yiqilsa yoki o'ldirilsa) — 1 s kutib qayta ishga tushiradi. Agentni 'o'chmas' qiluvchi mexanizm shu.
    private static void OnAgentExited(object sender, EventArgs e)
    {
        Log($"Agent chiqdi (exit code {SafeExitCode(sender as Process)}).");
        if (_stopRequested) return;
        Thread.Sleep(1000); // real: 1 s
        LaunchAgent("start");
    }

    // Agentning barcha nusxalarini o'ldiradi (AgentInfo.KillList).
    private static void KillAgent()
    {
        foreach (var name in AgentInfo.KillList)
            foreach (var p in Process.GetProcessesByName(name))
            {
                try { p.Kill(); p.WaitForExit(3000); Log($"O'ldirildi: {name} (pid {p.Id})"); }
                catch (Exception ex) { LogError($"{name} o'ldirilmadi: {ex.Message}"); }
            }
    }

    // Supervisor yopilganda (Ctrl+C yoki servis Stop): qayta ishga tushirishni o'chirib, hammasini to'xtatadi.
    internal static void StopSupervisor()
    {
        _shuttingDown = true;   // fondagi kutishlar ham endi agentni tushirmaydi
        _stopRequested = true;
        KillAgent();
        Log("Supervisor to'xtadi.");
    }

    // ------------------------------------------------------------------ 128..136

    // Agentdan keladigan raqamli buyruqlarni (128..136) named pipe orqali tinglaydi.
    private static async Task CommandPipeLoop()
    {
        while (true)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(AgentInfo.ServiceCommandPipe, PipeDirection.In, 1);
                await pipe.WaitForConnectionAsync();
                using var r = new StreamReader(pipe);
                var line = await r.ReadLineAsync();
                if (int.TryParse(line, out var code)) _ = Task.Run(() => Execute((HostService.Commands)code));
            }
            catch (Exception ex)
            {
                LogError("CommandPipe: " + ex.Message);
                await Task.Delay(1000);
            }
        }
    }

    // Buyruq kodini bajaradi. Xavfli amallar (shutdown, msiexec) mockda faqat loglanadi.
    // internal — servis rejimida SupervisorService.OnCustomCommand ham shu metodni chaqiradi.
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
                // o'ldiramiz — exit handler 1 s dan keyin qayta ishga tushiradi
                KillAgent();
                break;

            case HostService.Commands.CleanAllData:
                _stopRequested = true;
                KillAgent();
                // Real: HAR BIR profilning AppData\Roaming\Public Cache. Mock: servis rejimida har bir profilning
                // ...\ProFlowMock\Public Cache, konsol rejimida faqat o'zimizniki (DataPaths.AllProfileBaseRoots).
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

    // ------------------------------------------------------------------ memory watchdog

    // Davriy xotira nazorati: xotira oqishi (memory leak) bo'lsa jarayonni qayta ishga tushirish uchun.
    private static async Task WatchdogLoop()
    {
        while (true)
        {
            await Task.Delay(WatchdogPeriod);
            // Real: helper ham (> 300 MB -> kill) o'lchanadi; mockda helper yo'q.
            Check(AgentInfo.AgentExe, 2048, restart: true);
        }
    }

    // Jarayon xotirasi chegaradan oshsa o'ldiradi (agentni supervisor qayta tushiradi).
    private static void Check(string name, long limitMb, bool restart)
    {
        foreach (var p in Process.GetProcessesByName(name))
        {
            try
            {
                long mb = p.PrivateMemorySize64 / (1024 * 1024);
                if (mb > limitMb)
                {
                    Log($"Watchdog: {name} {mb} MB > {limitMb} MB -> {(restart ? "restart" : "kill")}");
                    p.Kill(); // exit handler agentni qayta tushiradi
                }
                else Console.WriteLine($"{DateTime.Now:HH:mm:ss} [svc] watchdog: {name} {mb} MB (chegara {limitMb} MB) — ok");
            }
            catch { }
        }
    }

    // ------------------------------------------------------------------ logs

    // Konsol + matnli log fayli (servisda DB yo'q).
    private static void Log(string s)
    {
        Console.WriteLine($"{DateTime.Now:HH:mm:ss} [svc] {s}");
        DataPaths.AppendTextLog("log.log", s);
    }

    // Qizil rangda xato + error.log.
    private static void LogError(string s)
    {
        // Servis rejimida konsol yo'q: Console.ForegroundColor IOException tashlaydi va error.log umuman yozilmay qolardi
        // (xato logi yozilmaydigan joy — eng yomoni). Shuning uchun avval faylga, rang esa faqat imkon bo'lsa.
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

    // Jarayon exit kodini xavfsiz oladi (ma'lumot yo'q bo'lsa '?').
    private static string SafeExitCode(Process p)
    {
        try { return p?.ExitCode.ToString() ?? "?"; } catch { return "?"; }
    }
}
