namespace CommonUtils;

/// <summary>
/// Real: CommonUtils/AgentInfo.cs — versiya, portlar, exe nomlari, server ro'yxati, pinlar bir joyda.
/// </summary>
public static class AgentInfo
{
    public const string Version = "3.1.6.1";

    // Ustuvorlik: -ip -> srvad.tc -> registry -> shu qiymat. Bir nechta server — vergul bilan.
    public const string ServerAddressList = "87.192.248.251";

    public const int ApiPort = 3501;          // REST, HTTPS + SPKI pinning
    public const int SocketPort = 3503;       // Socket.IO, wss:// + SPKI pinning (sertifikat 3501 dagi bilan bir xil)
    public const int HealthCheckPort = 3504;  // GET /health, oddiy HTTP
    public const int InjectorPort = 3555;     // Outlook add-in, faqat localhost

    // SHA-256(SubjectPublicKeyInfo), base64. Kalit almashsa yangisi qo'shiladi, eskisi bir muddat qoladi.
    public static readonly string[] ServerSpkiSha256 =
    {
        "iZ7uIQE47mPZx4nZ09HegEJdehKk4z/aKiBFIhYI2ds=", // CN=Datagaze, RSA 4096, 2031-04-11 gacha
    };

    public const string AgentExe = "ProFlow";

    // sc create va WiX ServiceInstall dagi nom bilan bir xil bo'lishi shart.
    public const string ServiceName = "ProFlowSvc";

    // Servis o'ldirishi mumkin bo'lgan yagona jarayonlar.
    public static readonly string[] KillList = { AgentExe };

    // ThisAddIn.AgentToken bilan bir xil bo'lishi shart.
    // Real agentdagi qiymat (base64("static_token_for_webserver"), padding'siz) — real add-in bilan mos bo'lsin.
    public const string InjectorToken = "c3RhdGljX3Rva2VuX2Zvcl93ZWJzZXJ2ZXI";

    // GET /system javobi uchun. Real: qiymatlar real agentning /system javobidan olingan.
    // Mock: server config'ida bu maydonlar yo'q — doimiy qiymat.
    public const string BlockMessage = "Операция заблокирована. Обратитесь к администратору.";
    public const string OutlookExtensions = "pdf,doc,docx,rtf,xls,xlsx,txt,djvu,ppt,pptx,rar,zip,png,jpg,jpeg,7z";

    // Real: HKLM\SOFTWARE\Datagaze\DLP. Mock: servis rejimida HKLM, konsolda HKCU.
    public const string RegistryPath = @"Software\ProFlowMock\DLP";
}
