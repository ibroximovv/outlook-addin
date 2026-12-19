using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ClientUtils;

/// <summary>POST /api/client/create (v1) tanasi. Real kontrakt: postman.json; maydonlar agent-auth.md §"Asosiy misol" dan.</summary>
// Ro'yxatdan o'tish so'rovi — server agentni shu ma'lumotlar bilan dashboard'da ko'rsatadi.
// O'zgarish sababi: serverda v3 o'chiq, v1 esa maydonlarni BOSH harf bilan kutadi (PCid, UserName, HostName...).
// Node.js'da JSON kalitlari katta-kichik harfga sezgir: "pcId" va "PCid" — ikki xil maydon.
// v3 da edi: { pcId, oldPcId, userName, machineName, domain, os, version, ip } (kichik harf bilan).
public class RegisterRequest
{
    // Apparat identifikatori (InstallationId). Server Computer'ni shu bo'yicha topadi/yaratadi va tokenga pcId qilib yozadi.
    [JsonProperty("PCid")] public string PcId { get; set; }
    // Eski identifikator (apparat MD5) — server eski Computer yozuvini yangisiga bog'lashi uchun. v3: "oldPcId".
    [JsonProperty("OldPCid")] public string OldPcId { get; set; }
    // Kompyuter nomi (dashboard'da ko'rinadi). v3 da "machineName" edi.
    [JsonProperty("PCName")] public string PcName { get; set; }
    // OS foydalanuvchisi. Server hostname = UserName@HostName ni hisoblaydi — bo'sh bo'lsa ro'yxatdan o'tish rad etiladi.
    [JsonProperty("UserName")] public string UserName { get; set; }
    // Xost nomi. Employee shu "UserName@HostName" bo'yicha topiladi (sid bo'yicha EMAS — u klon image'larda takrorlanadi).
    [JsonProperty("HostName")] public string HostName { get; set; }
    // Foydalanuvchining Windows SID'i (S-1-5-21-...). Server Employee'da saqlaydi, o'zgarsa "sid-conflict" diag yozadi. v3 da yo'q edi.
    [JsonProperty("sId")] public string SId { get; set; }
    // Agent versiyasi. Server uni PackVersion qilib tokenga agentVersion (3001005001) bo'lib yozadi. v3: "version".
    [JsonProperty("Version")] public string Version { get; set; }
    // --- Quyidagi 4 maydon MAJBURIY. Real server (192.168.100.21) ularsiz shunday javob berdi:
    //     200 {"success":true,"errors":[{"message":"must have required property 'Mac'",...}, 'IP', 'OS', 'InDomain'], ...}
    //     — e'tibor bering: success:true, lekin data.token YO'Q. Ya'ni v1 validatsiya xatosida ham 200 qaytaradi, token esa bermaydi.
    //     v3 da xuddi shu holat HTTP 400 bo'lardi. Maydon turlari hujjatda yo'q — server boshqa tur kutsa, errors[] da ko'rinadi.

    // Tarmoq kartasining MAC manzili (AA:BB:CC:DD:EE:FF). v3 da yuborilmasdi.
    [JsonProperty("Mac")] public string Mac { get; set; }
    // Agentning lokal IPv4 manzili — serverga ulanayotgan interfeysniki. v3 da: "ip".
    [JsonProperty("IP")] public string Ip { get; set; }
    // Operatsion tizim tavsifi ("Microsoft Windows 10.0.26300"). v3 da: "os".
    [JsonProperty("OS")] public string Os { get; set; }
    // Kompyuter Active Directory domeniga qo'shilganmi. v3 da buning o'rniga "domain" (domen nomi satri) bor edi.
    [JsonProperty("InDomain")] public bool InDomain { get; set; }
}

// Ro'yxatdan o'tish javobi (v1). v1 deyarli har doim HTTP 200 qaytaradi — natija status kodda EMAS, shu maydonlarda:
//   success:true  + data.token                — muvaffaqiyat
//   success:false + data.token, isLicensed:false — litsenziyada bo'sh o'rin yo'q (token BARIBIR beriladi)
//   success:false + retryable:true            — xodim purge qilinmoqda, keyinroq qayta urinish kerak
//   success:true  + errors[]                  — body validatsiyadan to'liq o'tmadi (ignoreError), token bor
// v3 da edi: muvaffaqiyat 200, litsenziya yo'q 422, purge 409, validatsiya 400 — ya'ni natija HTTP status kodida.
public class RegisterResponse
{
    [JsonProperty("success")] public bool Success { get; set; }
    [JsonProperty("data")] public RegisterData Data { get; set; }
    [JsonProperty("message")] public string Message { get; set; }
    // Validatsiya ogohlantirishlari. Turi (satrlar yoki obyektlar) hujjatda aniq emas — JToken qilib olamiz, keyin logga yozamiz.
    [JsonProperty("errors")] public JToken Errors { get; set; }
    // true — vaqtinchalik rad (purge). v3 da buning o'rniga HTTP 409 kelardi.
    [JsonProperty("retryable")] public bool Retryable { get; set; }
}

// Javobning data qismi (v1 va v3 da bir xil shakl).
public class RegisterData
{
    // JWT. Agent ichini o'qimaydi — har so'rovda Authorization ga xom holda qo'yadi.
    [JsonProperty("token")] public string Token { get; set; }
    // true — admin kompyuterni o'chirish navbatiga qo'ygan.
    [JsonProperty("isDelete")] public bool IsDelete { get; set; }
    // false — litsenziyada bo'sh o'rin yo'q: token bor, lekin server bu kompyuterni monitoring qilmaydi.
    [JsonProperty("isLicensed")] public bool IsLicensed { get; set; }
}

// /health javobi: {"status":true,"message":"OK",...} — status MANTIQIY qiymat.
public class HealthResponse
{
    [JsonProperty("status")] public bool Status { get; set; }
    [JsonProperty("message")] public string Message { get; set; }
}

/// <summary>Har qanday POST natijasi.</summary>
public class ApiResult
{
    public bool Success { get; set; }
    public int Status { get; set; }
    /// <summary>2xx bo'lsa ham server errors[] qaytarishi mumkin -> "ServerRejected" (qatorlar baribir o'chiriladi!).</summary>
    public List<string> Errors { get; set; } = new();
    public string Raw { get; set; }
}
