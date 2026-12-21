using CommonUtils.Db;
using Newtonsoft.Json.Linq;

namespace ClientUtils.Auth;

/// <summary>
/// POST /api/client/create (tokensiz) -> JWT (data.token) -> Configurations.authKey.
/// Har REST so'rovda: Authorization: &lt;token&gt;. Socket.IO'da o'sha token CONNECT paketida: 40{"token":"&lt;token&gt;"}.
/// 401 (yoki socket'da 44 Unauthorized) yoki uzoq offline -> token tozalanadi, qayta ro'yxatdan o'tish.
/// Token (JWT, HS256) 24 soat yashaydi — agent har startda qayta ro'yxatdan o'tib yangisini oladi.
/// </summary>
public static class AgentAuth
{
    // null — token olinmadi.
    public static async Task<string> RegisterAsync(DlpApiClient api, RegisterRequest request)
    {
        var resp = await api.RegisterAsync(request);
        if (resp == null)
        {
            DB.WriteLog("register: server bo'sh javob qaytardi.");
            return null;
        }

        // success:true bo'lsa ham errors[] kelishi mumkin — qaysi maydon yetmagani shunda ko'rinadi.
        if (resp.Errors is { } e && e.Type != JTokenType.Null && (e is not JContainer c || c.Count > 0))
            DB.WriteLog($"register: server ogohlantirishlari (errors): {resp.Errors.ToString(Newtonsoft.Json.Formatting.None)}");

        // Real agent bunda o'zini o'chirishi mumkin — mockda faqat ogohlantiramiz.
        if (resp.Data is { IsDelete: true })
            DB.WriteLog("register: server isDelete=true qaytardi — admin bu kompyuterni o'chirishga qo'ygan.");

        var token = resp.Data?.Token;
        if (resp.Success && !string.IsNullOrEmpty(token))
            return token;

        // Litsenziyada o'rin yo'q, lekin token bor — olamiz, aks holda agent har siklda /create ga urinardi.
        if (!string.IsNullOrEmpty(token))
        {
            DB.WriteLog($"register: success=false, lekin token berildi (isLicensed={resp.Data.IsLicensed}) — {resp.Message}. Token olindi.");
            return token;
        }

        if (resp.Retryable)
            DB.WriteLog($"register: vaqtinchalik rad (retryable) — {resp.Message}. Keyingi siklda qayta urinamiz.");
        else if (resp.Success)
            DB.WriteLog("register: so'rov validatsiyadan o'tmadi, token berilmadi — yuqoridagi errors[] ni qarang (odatda yetishmagan maydon).");
        else
            DB.WriteLog($"register: rad etildi — {resp.Message}");
        return null;
    }

    // Socket.IO CONNECT paketining tanasi ("40" dan keyingi qism): {"token":"<JWT>"}. DlpSocketClient ishlatadi.
    public static string SocketConnectPayload(string token) =>
        Newtonsoft.Json.JsonConvert.SerializeObject(new SocketConnectAuth { Token = token });
}
