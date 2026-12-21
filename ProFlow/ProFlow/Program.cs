using CommonUtils;
using CommonUtils.Db;
using ProFlow.controllers;
using ProFlow.services;

namespace ProFlow;

/// <summary>
/// Real: ProFlow/Program.cs. Start tartibi: DB -> server -> policy -> Outlook tinglovchisi -> sender.
/// Argumentlar: -ip &lt;server&gt;, -isLogon start|LOGON|UNLOCK (servis beradi, faqat logda).
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Servis rejimida konsol bo'lmasligi mumkin.
        try { Console.Title = "ProFlow — agent (mock)"; } catch (IOException) { }

        string ipArg = null, isLogon = "start";
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "-ip") ipArg = args[i + 1];
            if (args[i] == "-isLogon") isLogon = args[i + 1];
        }

        using var mutex = new Mutex(true, @"Local\ProFlowMock.Agent.{8D0B5C0B-2B1A-4C55-9E62-6A0C9D7F1E11}", out bool createdNew);
        if (!createdNew)
        {
            Console.WriteLine("ProFlow allaqachon ishlayapti (mutex band). Chiqilmoqda.");
            return 1;
        }

        DB.Open();
        DB.WriteLog($"===== ProFlow {AgentInfo.Version} start (isLogon={isLogon}, pid={Environment.ProcessId}) =====");
        AgentConfiguration.LoadCached();

        var servers = ServerControl.LoadServerList(ipArg);
        DB.WriteLog("Serverlar ro'yxati: " + string.Join(", ", servers));

        InstallationId.Load();

        // GetServerAddress uni almashtirishidan OLDIN o'qiladi.
        var previousServer = AgentConfiguration.Get("serverAddress");
        AgentConfiguration.ServerAddress = ServerControl.GetServerAddress(servers);

        // Server almashdi: eski token va policy yangi serverda yaroqsiz. Yuborilmagan qatorlar yangi serverga ketadi.
        if (previousServer != null && !string.Equals(previousServer, AgentConfiguration.ServerAddress, StringComparison.OrdinalIgnoreCase))
        {
            DB.WriteLog($"Server almashdi: {previousServer} -> {AgentConfiguration.ServerAddress}. Eski token va policy keshi tozalanadi.");
            AgentConfiguration.AuthKey = null;
            AgentConfiguration.Set("dlpPolicy", null);
            DlpRule.Load("{}");
        }
        AgentConfiguration.IsServerHealthy = ClientUtils.DlpApiClient.HealthCheckAsync(AgentConfiguration.ServerAddress).GetAwaiter().GetResult();
        DB.WriteLog($"Server: {AgentConfiguration.ServerAddress}, health = {(AgentConfiguration.IsServerHealthy ? "OK" : "YO'Q (offline)")}");

        Agent.Start();

        Console.CancelKeyPress += (_, e) => { e.Cancel = true; Shutdown(); };

        Application.Run(new ApplicationContext());

        DB.WriteLog("ProFlow to'xtadi.");
        return 0;
    }

    private static void Shutdown()
    {
        try { Agent.Stop(); } catch (Exception ex) { DB.WriteError("Shutdown", ex); }
        Application.Exit();
        // Boshqa oqimdan chaqirilganda xabar sikli chiqmasligi mumkin — kafolat.
        Task.Delay(1500).ContinueWith(_ => Environment.Exit(0));
    }
}
