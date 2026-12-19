using System.Net.Sockets;
using CommonUtils;
using CommonUtils.Db;

namespace ProFlow.controllers;

/// <summary>Real: ServerControl.GetServerAddress() — ro'yxatdan birinchi javob berganini tanlaydi.</summary>
public static class ServerControl
{
    /// <summary>Ustuvorlik: -ip argumenti -> srvad.tc fayli -> registry serverList -> AgentInfo.ServerAddressList.</summary>
    // Qaysi serverlarga ulanish mumkinligini aniqlaydi (ustuvorlik bo'yicha birinchi topilgan manba).
    public static List<string> LoadServerList(string ipArg)
    {
        string raw = null;
        var srvad = Path.Combine(AppContext.BaseDirectory, "srvad.tc");

        if (!string.IsNullOrWhiteSpace(ipArg)) raw = ipArg;
        else if (File.Exists(srvad)) raw = File.ReadAllText(srvad);
        else raw = DlpRegistry.Read("serverList");

        if (string.IsNullOrWhiteSpace(raw)) raw = AgentInfo.ServerAddressList;
        return raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    }

    // Ro'yxatdagi serverlarni :3501 ga TCP ulanib tekshiradi, birinchi javob berganini tanlaydi va eslab qoladi.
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
        // Hech biri javob bermasa — oxirgi ma'lum yoki birinchisi
        return AgentConfiguration.Get("serverAddress") ?? servers.First();
    }

    // Port ochiqmi — berilgan vaqt ichida TCP ulanish o'rnatila oladimi.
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
