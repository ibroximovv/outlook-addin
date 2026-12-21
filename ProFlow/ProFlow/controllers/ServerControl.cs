using System.Net.Sockets;
using CommonUtils;
using CommonUtils.Db;

namespace ProFlow.controllers;

/// <summary>Real: ServerControl.GetServerAddress() — ro'yxatdan birinchi javob berganini tanlaydi.</summary>
public static class ServerControl
{
    // Ustuvorlik: -ip argumenti -> srvad.tc fayli -> registry serverList -> AgentInfo.ServerAddressList.
    public static List<string> LoadServerList(string ipArg)
    {
        var srvad = Path.Combine(AppContext.BaseDirectory, "srvad.tc");

        string raw;
        if (!string.IsNullOrWhiteSpace(ipArg)) raw = ipArg;
        else if (File.Exists(srvad)) raw = File.ReadAllText(srvad);
        else raw = DlpRegistry.Read("serverList");

        if (string.IsNullOrWhiteSpace(raw)) raw = AgentInfo.ServerAddressList;
        return raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    }

    // :3501 ga TCP ulanib ko'radi. Hech biri javob bermasa — oxirgi ma'lum yoki birinchisi.
    public static string GetServerAddress(List<string> servers)
    {
        foreach (var s in servers)
        {
            if (TcpProbe(s, AgentInfo.ApiPort, 2000))
            {
                AgentConfiguration.Set("serverAddress", s);
                return s;
            }
            DB.WriteLog($"Server {s}:{AgentInfo.ApiPort} javob bermadi.");
        }
        return AgentConfiguration.Get("serverAddress") ?? servers.First();
    }

    private static bool TcpProbe(string host, int port, int timeoutMs)
    {
        try
        {
            using var c = new TcpClient();
            return c.ConnectAsync(host, port).Wait(timeoutMs) && c.Connected;
        }
        catch
        {
            return false;
        }
    }
}
