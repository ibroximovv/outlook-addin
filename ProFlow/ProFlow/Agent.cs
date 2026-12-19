using ClientUtils;
using ClientUtils.Auth;
using CommonUtils;
using CommonUtils.Db;
using ProFlow.Modules;

namespace ProFlow;

/// <summary>
/// Real: ProFlow/Agent.cs — Start(): register -> policy -> (isHideAgent hook) -> USB reconcile -> RunModules -> sender -> process watcher.
/// Mock (faqat Outlook): register -> policy -> InjectorListener (:3555/outlook) -> sender. Boshqa modullar, helper va socket yo'q.
/// </summary>
public static class Agent
{
    // Server REST klienti — InjectorListener xatni realtime yuborishi va sender ma'lumot yuborishi uchun umumiy.
    public static DlpApiClient Api { get; private set; }

    // Agentning asosiy ishga tushirish oqimi: server bilan tanishish -> policy -> Outlook tinglovchisi -> sender.
    public static bool Start()
    {
        Api = new DlpApiClient(AgentConfiguration.ServerAddress);
        Api.Unauthorized += OnUnauthorized;

        Register(force: true);
        FetchPolicy();

        // Outlook add-in shu yerga (http://localhost:3555/outlook) xat yuboradi.
        InjectorListener.Start();

        MainSender.Start();

        // Real Agent.Start har doim true qaytaradi (KNOWLEDGEBASE §12: Program.Main'dagi "agent not started" shoxi o'lik kod).
        return true;
    }

    // ------------------------------------------------------------------ register / policy

    // Auth key bo'lmasa serverda ro'yxatdan o'tadi. Kalit bor yoki server offline bo'lsa — hech narsa qilmaydi (sender keyin qayta urinadi).
    public static void Register(bool force = false)
    {
        if (!force && !string.IsNullOrEmpty(AgentConfiguration.AuthKey))
        {
            DB.WriteLog("Auth key keshda bor — qayta ro'yxatdan o'tilmaydi.");
            return;
        }
        if (!AgentConfiguration.IsServerHealthy)
        {
            DB.WriteLog("Server offline — ro'yxatdan o'tish keyinga qoldirildi (send cycle qayta urinadi).");
            return;
        }
        try
        {
            // v1 (/api/client/create) tanasi. O'zgarish sababi: serverda v3 o'chiq, v1 boshqa maydon nomlarini kutadi.
            // v3 da edi: { pcId, oldPcId, userName, machineName, domain, os, version, ip }.
            var req = new RegisterRequest
            {
                PcId = AgentConfiguration.PcId,
                OldPcId = AgentConfiguration.OldPcId,
                // PCName va HostName — ikkalasi ham kompyuter nomi. Server hostname = UserName@HostName bilan Employee'ni topadi,
                // shuning uchun bu qiymat har startda BIR XIL bo'lishi muhim (aks holda yangi xodim yaratilib qoladi).
                PcName = Environment.MachineName,
                // KIRGAN foydalanuvchi (UserSession): konsolda — joriy foydalanuvchi; servis rejimida agent SYSTEM,
                // Environment.UserName esa "SYSTEM" (yoki "KOMPYUTER$") bo'lardi — server boshqa xodim yaratib qo'yardi.
                UserName = UserSession.Current?.UserName ?? Environment.UserName,
                HostName = Environment.MachineName,
                // Kirgan foydalanuvchining Windows SID'i (servis rejimida ham — SYSTEM'niki S-1-5-18 emas). v3 da yuborilmasdi.
                SId = UserSession.Current?.Sid ?? System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value,
                Version = AgentInfo.Version,
                // Majburiy maydonlar (server ularsiz token bermaydi — Models.cs dagi izohga qarang).
                Os = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
                InDomain = IsDomainJoined(),
            };
            (req.Ip, req.Mac) = GetLocalAddress(AgentConfiguration.ServerAddress);
            var key = AgentAuth.RegisterAsync(Api, req).GetAwaiter().GetResult();
            if (key != null)
            {
                AgentConfiguration.AuthKey = key;
                DB.Event("Serverda ro'yxatdan o'tildi, auth key olindi.");
            }
            else DB.WriteError("Agent.Register", "server kalit bermadi");
        }
        catch (Exception ex)
        {
            DB.WriteError("Agent.Register", ex);
        }
    }

    // Serverga ulanadigan interfeysning lokal IPv4 manzili va MAC'i.
    // Nima uchun aynan shunday: kompyuterda bir nechta tarmoq kartasi bo'lishi mumkin (Wi-Fi, Ethernet, VPN, Hyper-V...).
    // UDP soketni serverga "connect" qilsak, Windows qaysi interfeys orqali chiqishini tanlaydi — hech qanday paket yuborilmaydi.
    // So'ng shu IP'ga ega interfeysni topib, uning MAC'ini olamiz. Natijada server ko'radigan IP bilan mos keladi.
    private static (string Ip, string Mac) GetLocalAddress(string server)
    {
        try
        {
            using var s = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork,
                System.Net.Sockets.SocketType.Dgram, System.Net.Sockets.ProtocolType.Udp);
            s.Connect(server, AgentInfo.ApiPort);
            var ip = ((System.Net.IPEndPoint)s.LocalEndPoint).Address;

            foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (!nic.GetIPProperties().UnicastAddresses.Any(a => a.Address.Equals(ip))) continue;
                // GetPhysicalAddress() baytlari -> "AA:BB:CC:DD:EE:FF".
                var mac = string.Join(":", nic.GetPhysicalAddress().GetAddressBytes().Select(b => b.ToString("X2")));
                return (ip.ToString(), mac);
            }
            return (ip.ToString(), "");
        }
        catch (Exception ex)
        {
            DB.WriteError("Agent.GetLocalAddress", ex);
            return ("", "");
        }
    }

    // Kompyuter AD domeniga qo'shilganmi. Domenda bo'lmasa Windows "domen" nomi o'rniga kompyuter nomini qaytaradi
    // (lokal hisob: USERDOMAIN == COMPUTERNAME). Domendagi foydalanuvchida esa bu domen nomi (masalan DATAGAZE).
    // Servis rejimida SYSTEM'ning "domeni" doim domen nomi/WORKGROUP bo'ladi — shuning uchun kirgan foydalanuvchinikini olamiz.
    private static bool IsDomainJoined() =>
        !string.Equals(UserSession.Current?.Domain ?? Environment.UserDomainName, Environment.MachineName, StringComparison.OrdinalIgnoreCase);

    // Serverdan policy'ni oladi, qo'llaydi va DB'ga keshlaydi — keyingi offline startda ham ishlatish uchun.
    // Outlook uchun undan faqat outlook.blockIfOffline (backend yetib bo'lmaganda) va sender sozlamalari kerak.
    public static void FetchPolicy()
    {
        if (!AgentConfiguration.IsServerHealthy || string.IsNullOrEmpty(AgentConfiguration.AuthKey))
        {
            DB.WriteLog("Policy serverdan olinmadi — keshdagisi ishlatiladi. (Policy faqat agent startida olinadi.)");
            return;
        }
        try
        {
            var json = Api.GetConfigAsync().GetAwaiter().GetResult();
            if (string.IsNullOrEmpty(json)) return;
            DlpRule.Load(json);
            AgentConfiguration.Set("dlpPolicy", json);
            DB.Event("Policy olindi va keshlandi.");
        }
        catch (Exception ex)
        {
            DB.WriteError("Agent.FetchPolicy", ex);
        }
    }

    // Server 401 qaytarganda: kalitni o'chiradi, shunda keyingi send cycle qayta ro'yxatdan o'tadi.
    private static void OnUnauthorized()
    {
        DB.WriteLog("401 — auth key yaroqsiz. Kalit tozalanadi, keyingi siklda qayta ro'yxatdan o'tiladi.");
        AgentConfiguration.AuthKey = null;
    }

    // Agent yopilayotganda: avval sender, keyin Outlook tinglovchisi.
    public static void Stop()
    {
        MainSender.Stop();
        InjectorListener.Stop();
    }
}
