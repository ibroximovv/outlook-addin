using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Principal;
using ClientUtils;
using ClientUtils.Auth;
using CommonUtils;
using CommonUtils.Db;
using ProFlow.Modules;

namespace ProFlow;

/// <summary>
/// Real: Start(): register -> policy -> USB reconcile -> modullar -> sender -> process watcher.
/// Mock (faqat Outlook): register -> policy -> InjectorListener (:3555) -> sender (Socket.IO'ni sender ulaydi).
/// </summary>
public static class Agent
{
    public static DlpApiClient Api { get; private set; }

    // Real: buyruqlar kanali + dashboard'dagi "online". Mock: faqat "online" uchun (buyruqlar ishlanmaydi).
    // Ulanish/qayta ulanish — MainSender siklida.
    public static DlpSocketClient Socket { get; } = new();

    public static void Start()
    {
        Api = new DlpApiClient(AgentConfiguration.ServerAddress);
        Api.Unauthorized += OnUnauthorized;
        Socket.Unauthorized += OnUnauthorized;

        Register();
        FetchPolicy();
        // Real: RunModules() faqat IsMonitored bo'lsa chaqiriladi. IsMonitored manbasi noma'lum (mentordan so'raladi),
        // shuning uchun mock'da doim chaqiriladi.
        RunModules();
        MainSender.Start();
    }

    // Real: policy'dagi modul kalitlari (usbcontrol, webcontrol...) bo'yicha modullar + kalitdan qat'i nazar doim
    // InjectorListener, SessionControl, helper. Mock: faqat Outlook — InjectorListener (:3555).
    // Shu chaqiruvgacha 3555 yopiq: add-in agentni "yo'q" deb biladi va keshdagi blockMode bo'yicha ishlaydi.
    private static void RunModules()
    {
        InjectorListener.Start();
    }

    // Server offline bo'lsa hech narsa qilmaydi — MainSender keyingi siklda qayta urinadi.
    public static void Register()
    {
        if (!AgentConfiguration.IsServerHealthy)
        {
            DB.WriteLog("Server offline — ro'yxatdan o'tish keyinga qoldirildi (send cycle qayta urinadi).");
            return;
        }
        try
        {
            var req = new RegisterRequest
            {
                PcId = AgentConfiguration.PcId,
                OldPcId = AgentConfiguration.OldPcId,
                PcName = Environment.MachineName,
                // KIRGAN foydalanuvchi: servis rejimida Environment.UserName "SYSTEM" bo'lardi.
                UserName = UserSession.Current?.UserName ?? Environment.UserName,
                HostName = Environment.MachineName,
                SId = UserSession.Current?.Sid ?? WindowsIdentity.GetCurrent().User?.Value,
                Version = AgentInfo.Version,
                Os = RuntimeInformation.OSDescription,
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

    // Serverga ulanadigan interfeysning IPv4 va MAC'i. UDP soketni "connect" qilsak Windows chiqish
    // interfeysini tanlaydi — paket yuborilmaydi.
    private static (string Ip, string Mac) GetLocalAddress(string server)
    {
        try
        {
            // To'liq nom: Agent.Socket (Socket.IO klienti) xossasi bilan adashmasin.
            using var s = new System.Net.Sockets.Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            s.Connect(server, AgentInfo.ApiPort);
            var ip = ((IPEndPoint)s.LocalEndPoint).Address;

            var nic = NetworkInterface.GetAllNetworkInterfaces()
                .FirstOrDefault(n => n.GetIPProperties().UnicastAddresses.Any(a => a.Address.Equals(ip)));
            var mac = nic == null ? "" : string.Join(":", nic.GetPhysicalAddress().GetAddressBytes().Select(b => b.ToString("X2")));
            return (ip.ToString(), mac);
        }
        catch (Exception ex)
        {
            DB.WriteError("Agent.GetLocalAddress", ex);
            return ("", "");
        }
    }

    // Domenda bo'lmasa Windows "domen" o'rniga kompyuter nomini qaytaradi.
    private static bool IsDomainJoined() =>
        !string.Equals(UserSession.Current?.Domain ?? Environment.UserDomainName, Environment.MachineName, StringComparison.OrdinalIgnoreCase);

    // Policy DB'ga keshlanadi — keyingi offline startda ham ishlatiladi.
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

    private static void OnUnauthorized()
    {
        DB.WriteLog("Auth key yaroqsiz (REST 401 yoki socket 44 Unauthorized). Kalit tozalanadi, keyingi siklda qayta ro'yxatdan o'tiladi.");
        AgentConfiguration.AuthKey = null;
    }

    public static void Stop()
    {
        MainSender.Stop();
        // 41 + WS close — dashboard ping timeout'ni (~45 s) kutmasdan offline ko'rsatadi.
        Socket.Disconnect();
        InjectorListener.Stop();
    }
}
