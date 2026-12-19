using CommonUtils.Db;
using Newtonsoft.Json.Linq;

namespace ClientUtils.Auth;

/// <summary>
/// Agent tomonidagi autentifikatsiya (agent-auth.md):
///   1. POST /api/client/create (v1, tokensiz)  -> server JWT qaytaradi (data.token)
///   2. Token Configurations.authKey da saqlanadi
///   3. Har bir REST so'rovda:  Authorization: &lt;token&gt;   (xom, "Bearer" so'zisiz)
///   4. Realda Socket.IO ham token bilan ulanadi (CONNECT 40{"token":...}); mockda socket yo'q.
///   5. 401 -> token tozalanadi -> keyingi siklda qayta ro'yxatdan o'tish (refresh yo'q)
///   6. Server autonomyPeriodInDays dan uzoq yetib bo'lmasa — token tozalanadi.
/// Agent.Register() shu klassni chaqiradi, DlpApiClient esa ApplyAuthHeader ni.
/// </summary>
public static class AgentAuth
{
    /// <summary>Ro'yxatdan o'tadi va token qaytaradi (null = token olinmadi).</summary>
    // O'zgarish sababi: v1 deyarli har doim HTTP 200 qaytaradi, natija esa success / data.token / retryable maydonlarida.
    // Oldingi "faqat Success == true bo'lsa token" mantig'i litsenziyasiz holatda server bergan tokenni tashlab yuborardi.
    // v3 da edi: litsenziya yo'q -> 422, purge -> 409, validatsiya -> 400; ular DlpApiClient'da exception bo'lib, bu yerga yetmasdi.
    public static async Task<string> RegisterAsync(DlpApiClient api, RegisterRequest request)
    {
        var resp = await api.RegisterAsync(request);
        if (resp == null)
        {
            DB.WriteLog("register: server bo'sh javob qaytardi.");
            return null;
        }

        // success:true bo'lsa ham errors[] kelishi mumkin (v1 ignoreError) — qaysi maydon serverga yetmaganini bilish uchun logga yozamiz.
        // v3 da buning o'rniga HTTP 400 kelardi va token berilmasdi.
        // (errors massiv ham, satr ham bo'lishi mumkin: null va bo'sh massiv/obyekt — "ogohlantirish yo'q".)
        if (resp.Errors is { } e && e.Type != JTokenType.Null && (e is not JContainer c || c.Count > 0))
            DB.WriteLog($"register: server ogohlantirishlari (errors): {resp.Errors.ToString(Newtonsoft.Json.Formatting.None)}");

        // Admin kompyuterni o'chirish navbatiga qo'ygan. Real agent bunda o'zini o'chirishi mumkin — mockda faqat ogohlantiramiz.
        if (resp.Data is { IsDelete: true })
            DB.WriteLog("register: server isDelete=true qaytardi — admin bu kompyuterni o'chirishga qo'ygan.");

        var token = resp.Data?.Token;

        // 1) Odatiy muvaffaqiyat.
        if (resp.Success && !string.IsNullOrEmpty(token))
            return token;

        // 2) success:false, lekin token bor — litsenziyada bo'sh o'rin yo'q (isLicensed:false).
        //    Qaror: tokenni olamiz. Aloqa (policy, send cycle) ishlayveradi, monitoringni server o'zi o'chiradi.
        //    Olmasak, agent har siklda /create ga urinib, serverni behuda yuklardi. v3 da: HTTP 422 + data.token.
        if (!string.IsNullOrEmpty(token))
        {
            DB.WriteLog($"register: success=false, lekin token berildi (isLicensed={resp.Data.IsLicensed}) — {resp.Message}. Token olindi.");
            return token;
        }

        // 3) Token yo'q. retryable:true — xodim purge qilinmoqda, keyingi siklda qayta urinamiz (v3 da: HTTP 409).
        if (resp.Retryable)
            DB.WriteLog($"register: vaqtinchalik rad (retryable) — {resp.Message}. Keyingi siklda qayta urinamiz.");
        // success:true, token yo'q, errors bor — so'rov tanasi validatsiyadan o'tmadi (real serverda kuzatilgan holat:
        // majburiy maydon yetishmasa token berilmaydi). v3 da bu HTTP 400 bo'lardi. Sababi yuqoridagi "errors" qatorida.
        else if (resp.Success)
            DB.WriteLog("register: so'rov validatsiyadan o'tmadi, token berilmadi — yuqoridagi errors[] ni qarang (odatda yetishmagan maydon).");
        else
            DB.WriteLog($"register: rad etildi — {resp.Message}");
        return null;
    }

    /// <summary>Har bir REST so'roviga tokenni qo'shadi.</summary>
    // DlpApiClient har bir so'rovdan oldin chaqiradi — sarlavha formati bir joyda belgilanadi.
    // v1 va v3 da bir xil: check-jwt Authorization'ni to'g'ridan-to'g'ri jwtVerify ga beradi.
    public static void ApplyAuthHeader(HttpRequestMessage request, string authKey)
    {
        // Real: xom token, "Bearer" yo'q.
        request.Headers.TryAddWithoutValidation("Authorization", authKey);
    }
}
