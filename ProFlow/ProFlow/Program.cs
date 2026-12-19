using CommonUtils;
using CommonUtils.Db;
using ProFlow.controllers;
using ProFlow.services;

namespace ProFlow;

/// <summary>
/// Real: ProFlow/Program.cs. Start-up tartibi KNOWLEDGEBASE §2 dagidek (raqamlar shu yerdagi qadamlarga mos).
/// </summary>
internal static class Program
{
    // -ip argumenti: server manzilini qo'lda berish uchun (test va diagnostika).
    public static string IpArg;
    // -isLogon: agent nima sababdan ishga tushgani (start/LOGON/UNLOCK) — servis beradi, loglarda ko'rinadi.
    public static string IsLogon = "start";

    // Kirish nuqtasi. STAThread — WinForms xabar sikli va COM uchun shart.
    // Qadamlar tartibi muhim: har biri keyingisi uchun zamin tayyorlaydi (DB -> server -> policy -> modullar).
    [STAThread]
    private static int Main(string[] args)
    {
        // Servis rejimida agent konsolsiz (session 0) ishlashi mumkin — Console.Title IOException tashlasa ham agent ishlashi kerak.
        try { Console.Title = "ProFlow — agent (mock)"; } catch (IOException) { }
        ParseArgs(args);

        // 1. Single-instance mutex (real: assembly GUID)
        using var mutex = new Mutex(true, @"Local\ProFlowMock.Agent.{8D0B5C0B-2B1A-4C55-9E62-6A0C9D7F1E11}", out bool createdNew);
        if (!createdNew)
        {
            Console.WriteLine("ProFlow allaqachon ishlayapti (mutex band). Chiqilmoqda.");
            return 1;
        }

        // 3. DB ochish (+ eski yozuvlarni tozalash), keshdagi config
        //    (real tartibda 2-qadam server ro'yxati; mockda log DB'ga tushishi uchun avval DB ochamiz)
        DB.ProcessTag = "agent";
        DB.Open();
        DB.WriteLog($"===== ProFlow {AgentInfo.Version} start (isLogon={IsLogon}, pid={Environment.ProcessId}) =====");
        AgentConfiguration.LoadCached();

        // 2. Server ro'yxati: srvad.tc fayli -> registry serverList -> AgentInfo.ServerAddressList
        var servers = ServerControl.LoadServerList(IpArg);
        DB.WriteLog("Serverlar ro'yxati: " + string.Join(", ", servers));

        // 7. Qurilma identifikatori
        InstallationId.Load();

        // 8. Birinchi javob bergan serverni tanlash (TCP probe 2 s) + health check
        // Oldingi startda qaysi serverga ulanganmiz — GetServerAddress uni yangisi bilan almashtirishidan OLDIN o'qib olamiz.
        var previousServer = AgentConfiguration.Get("serverAddress");
        AgentConfiguration.ServerAddress = ServerControl.GetServerAddress(servers);

        // Server almashdi (masalan -ip bilan boshqa server berildi):
        // keshdagi token va policy ESKI serverniki. Yangi server tokenni tanimaydi (boshqa JWT kaliti) — 401 bo'lardi,
        // policy esa restartgacha eskisi qolardi. Shuning uchun ikkalasini tozalaymiz: Agent.Start() darhol
        // yangi serverda ro'yxatdan o'tadi va uning policy'sini oladi.
        // Lokal jadvallardagi hali yuborilmagan qatorlar O'CHIRILMAYDI — ular yangi serverga ketadi.
        if (previousServer != null && !string.Equals(previousServer, AgentConfiguration.ServerAddress, StringComparison.OrdinalIgnoreCase))
        {
            DB.WriteLog($"Server almashdi: {previousServer} -> {AgentConfiguration.ServerAddress}. Eski token va policy keshi tozalanadi.");
            AgentConfiguration.AuthKey = null;
            AgentConfiguration.Set("dlpPolicy", null);
            // LoadCached() eski policy'ni xotiraga allaqachon yuklagan — uni ham bo'sh policy bilan almashtiramiz,
            // aks holda yangi serverdan policy olinmasa, shu ishga tushishda eski serverning qoidalari ishlab qolardi.
            DlpRule.Load("{}");
        }
        AgentConfiguration.IsServerHealthy = ClientUtils.DlpApiClient.HealthCheckAsync(AgentConfiguration.ServerAddress).GetAwaiter().GetResult();
        DB.WriteLog($"Server: {AgentConfiguration.ServerAddress}, health = {(AgentConfiguration.IsServerHealthy ? "OK" : "YO'Q (offline)")}");

        // 10. Agent.Start(): register -> policy -> InjectorListener (:3555/outlook) -> sender
        Agent.Start();

        Console.CancelKeyPress += (_, e) => { e.Cancel = true; Shutdown(); };

        // 11. Windows xabar sikli
        // DB.WriteLog("Application.Run() — xabar sikli ishga tushdi. To'xtatish: Ctrl+C.");
        Application.Run(new ApplicationContext());

        DB.WriteLog("ProFlow to'xtadi.");
        return 0;
    }

    // Ctrl+C bosilganda: sender va Outlook tinglovchisini to'xtatadi, so'ng jarayondan chiqadi.
    public static void Shutdown()
    {
        try { Agent.Stop(); } catch (Exception ex) { DB.WriteError("Shutdown", ex); }
        Application.Exit();
        // ApplicationContext sikli boshqa oqimdan chaqirilganda chiqmasligi mumkin — kafolat:
        Task.Delay(1500).ContinueWith(_ => Environment.Exit(0));
    }

    // Buyruq qatori argumentlarini (-ip, -isLogon) o'qiydi.
    private static void ParseArgs(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "-ip") IpArg = args[i + 1];
            if (args[i] == "-isLogon") IsLogon = args[i + 1];
        }
    }
}
