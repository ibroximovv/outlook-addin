using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ClientUtils;

// POST /api/client/create (v1). Server Node.js — kalitlar harfga sezgir ("PCid", "pcId" emas).
public class RegisterRequest
{
    [JsonProperty("PCid")] public string PcId { get; set; }
    // Server eski yozuvni yangisiga bog'laydi.
    [JsonProperty("OldPCid")] public string OldPcId { get; set; }
    [JsonProperty("PCName")] public string PcName { get; set; }
    // Server xodimni "UserName@HostName" bo'yicha topadi. Bo'sh bo'lsa rad etiladi.
    [JsonProperty("UserName")] public string UserName { get; set; }
    [JsonProperty("HostName")] public string HostName { get; set; }
    [JsonProperty("sId")] public string SId { get; set; }
    [JsonProperty("Version")] public string Version { get; set; }

    // Quyidagi 4 maydon MAJBURIY: ularsiz server 200 + errors[] qaytaradi, lekin token BERMAYDI.
    [JsonProperty("Mac")] public string Mac { get; set; }
    [JsonProperty("IP")] public string Ip { get; set; }
    [JsonProperty("OS")] public string Os { get; set; }
    [JsonProperty("InDomain")] public bool InDomain { get; set; }
}

// v1 deyarli doim HTTP 200 qaytaradi, natija maydonlarda:
//   success:true  + data.token                   — muvaffaqiyat
//   success:false + data.token, isLicensed:false — litsenziyada o'rin yo'q (token baribir beriladi)
//   success:false + retryable:true               — xodim purge qilinmoqda, keyinroq qayta urinish
//   success:true  + errors[]                     — tana validatsiyadan to'liq o'tmadi
public class RegisterResponse
{
    [JsonProperty("success")] public bool Success { get; set; }
    [JsonProperty("data")] public RegisterData Data { get; set; }
    [JsonProperty("message")] public string Message { get; set; }
    // Turi (satr yoki obyektlar) aniq emas.
    [JsonProperty("errors")] public JToken Errors { get; set; }
    [JsonProperty("retryable")] public bool Retryable { get; set; }
}

public class RegisterData
{
    [JsonProperty("token")] public string Token { get; set; }
    // Admin kompyuterni o'chirish navbatiga qo'ygan.
    [JsonProperty("isDelete")] public bool IsDelete { get; set; }
    [JsonProperty("isLicensed")] public bool IsLicensed { get; set; }
}

// Socket.IO CONNECT paketining auth qismi: 40{"token":"<JWT>"}. Server buni handshake.auth.token deb o'qiydi.
// Token URL'da EMAS (real agentda 2026-09-18 dan beri). Tokensiz -> 44 "Please provide a valid token",
// eskirgan token -> 44 "Invalid token" (alpha'da tekshirilgan, 2026-12-21).
public class SocketConnectAuth
{
    [JsonProperty("token")] public string Token { get; set; }
}

public class HealthResponse
{
    [JsonProperty("status")] public bool Status { get; set; }
}

public class ApiResult
{
    public bool Success { get; set; }
    public int Status { get; set; }
    // 2xx bo'lsa ham server errors[] qaytarishi mumkin.
    public List<string> Errors { get; set; } = new();
    public string Raw { get; set; }
}
