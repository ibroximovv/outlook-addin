namespace CommonUtils;

/// <summary>
/// Real: CommonUtils/AgentInfo.cs — versiya, portlar, exe nomlari, server ro'yxati, pinlar bir joyda.
/// </summary>
// Butun yechimning 'konstantalar markazi': versiya, portlar, exe va pipe nomlari. Agent va servis shu qiymatlarni o'qiydi — bir joyda o'zgartirsangiz hammasiga ta'sir qiladi.
public static class AgentInfo
{
    // Kompaniya nomi va agent versiyasi: ro'yxatdan o'tishda serverga yuboriladi, yangilanish tekshiruvida solishtiriladi.
    public const string CompanyName = "Datagaze (mock)";
    public const string Version = "3.1.6.1";

    /// <summary>Real: har bir tashkilot uchun build paytida yoziladi (Build-MultiOrgMSI.ps1). Vergul bilan ajratilgan.</summary>
    // alpha (real Datagaze test serveri). Boshqa serverga: ProFlow.exe -ip <ip> (ustuvorlik: -ip -> srvad.tc -> registry -> shu qiymat).
    public const string ServerAddressList = "87.192.248.251";

    // Portlar (real bilan bir xil)
    public const int ApiPort = 3501;          // REST — HTTPS + SPKI pinning
    public const int HealthCheckPort = 3504;  // GET /health (oddiy HTTP; real server HTTPS da ham javob beradi)

    /// <summary>
    /// Ishonchli server sertifikatlari: SHA-256(SubjectPublicKeyInfo), base64. CertificatePinning shu ro'yxatga qaraydi.
    /// Yangi server qo'shilsa yoki kalit almashtirilsa — pin shu yerga qo'shiladi (eski pin bir muddat qoldiriladi,
    /// shunda eski va yangi sertifikatli serverlar bilan agent ulanishda davom etadi).
    /// </summary>
    public static readonly string[] ServerSpkiSha256 =
    {
        // real: CN=Datagaze, self-signed, RSA 4096, 2031-04-11 gacha (alpha ham shu kalitni beradi).
        "iZ7uIQE47mPZx4nZ09HegEJdehKk4z/aKiBFIhYI2ds=",
    };
    public const int InjectorPort = 3555;     // InjectorListener (localhost)

    // Exe nomlari
    public const string AgentExe = "ProFlow";
    public const string ServiceExe = "ProFlowSvc";

    /// <summary>Real: SCM'dagi servis nomi "ProFlowSvc" (LocalSystem). sc create / WiX ServiceInstall Name shu bilan bir xil bo'lishi shart.</summary>
    public const string ServiceName = "ProFlowSvc";

    // Agent tarkibidagi barcha exe'lar ro'yxati (inventar va tekshiruvlar uchun).
    public static readonly string[] ExeList = { AgentExe, ServiceExe };

    /// <summary>Uninstaller/updater o'ldirishi kerak bo'lgan jarayonlar (real: UpdateMaker bilan sinxron saqlanadi).</summary>
    public static readonly string[] KillList = { AgentExe };

    /// <summary>
    /// Real: agent -> servis buyruqlari ServiceController.ExecuteCommand(int) orqali.
    /// Mock: oddiy named pipe (admin huquqi kerak emas).
    /// </summary>
    public const string ServiceCommandPipe = "ProFlowMock.SvcCommands";

    /// <summary>InjectorListener uchun statik bearer token (real: "interlock, sir emas").</summary>
    public const string InjectorToken = "proflow-mock-injector-token";

    /// <summary>Real: HKLM\SOFTWARE\Datagaze\DLP. Mock: servis rejimida (SYSTEM) HKLM\Software\ProFlowMock\DLP, konsolda HKCU (admin kerak emas).</summary>
    public const string RegistryPath = @"Software\ProFlowMock\DLP";
}
