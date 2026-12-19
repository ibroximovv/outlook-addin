using System.Globalization;

namespace ProFlow;

/// <summary>
/// Lokal jadval qatori -> real server (/api/client/data/&lt;kanal&gt;) kutadigan JSON shakli.
///
/// Nima uchun alohida qatlam: mock agentning lokal jadvallari (DbSchema) o'zimiz o'ylab topgan ustunlar bilan yaratilgan,
/// real server esa har kanal uchun o'z JSON schema'si bilan tekshiradi (agentDataValidate, AJV). Kontrakt hujjati
/// (postman.json / agent-ingest-contract.md) qo'lda yo'q — shuning uchun qoidalar server javobidagi errors[] dan o'rganiladi:
///   200 {"success":true,"errors":[{"field":"/Data/0","message":"must have required property 'X'"}]}
/// Har bir qoida yonida — qaysi xatodan kelib chiqqani. Lokal sxema o'zgarmaydi, faqat yuborish payti moslashtiriladi.
///
/// Turlar qisman TAXMIN: server boshqa tur kutsa, keyingi siklda "must be string/integer/..." xatosi chiqadi va shu yer tuzatiladi.
/// Eski maydonlar (Time, DurationSec...) olib tashlanmaydi — server ortiqcha maydonga hozircha e'tiroz bildirmagan;
/// "must NOT have additional properties" chiqsa, ularni shu yerda Remove qilish kerak.
/// </summary>
public static class ServerContract
{
    // MainSender har bir qator uchun chaqiradi (d — katta-kichik harfga sezgir bo'lmagan lug'at, localId — lokal jadvaldagi Id).
    public static void Apply(string channel, Dictionary<string, object> d, long localId)
    {
        switch (channel)
        {
            case "email":
                // Manba: Postman collection "DLP Agent API — v1" → Email (realtime va batch misollari):
                //   {"DateTime":"15-03-2024 10:30:00","Host","Protocol","From","To","Subject","Message",
                //    "Files":[{"OrginalName","Id"}]}
                // Batch misolida ikkala yozuvda ham DateTime, Host, Protocol, From, To bor — ular majburiy deb
                // hisoblanadi; Subject/Message/Files ixtiyoriy.
                //
                // Lokal "Email" jadvali o'z nomlari bilan qoladi (eski mijoz DB'lari buzilmasin) — tarjima faqat shu yerda.

                // DateTime: lokal "Time" = "yyyy-MM-dd HH:mm:ss" (DB.Now), server esa "dd-MM-yyyy HH:mm:ss" kutadi.
                // Satrni qirqib joyini almashtirish mo'rt — avval aniq format bilan DateTime'ga o'qiymiz (parse),
                // keyin yangi formatda yozamiz (format). InvariantCulture: format satridagi ":" har qanday
                // kompyuterda aynan ":" bo'lib chiqsin (ba'zi madaniyatlarda vaqt ajratgichi "." bo'ladi).
                var time = Str(d, "Time");
                d["DateTime"] = DateTime.TryParseExact(time, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
                    ? parsed.ToString("dd-MM-yyyy HH:mm:ss", CultureInfo.InvariantCulture)
                    // O'qib bo'lmadi — asl satrni yuboramiz. DateTime.Now qo'ysak, hodisa vaqti jimgina
                    // yolg'on bo'lib qolardi; asl qiymat esa server errors[] da ko'rinadi va xatoni topish oson.
                    : time;

                // From / To / Message — shunchaki nom almashinuvi.
                d["From"] = Str(d, "Sender");
                // Recipients = add-in yig'gan satr "to(a; b); cc(c); bcc()" (InjectorListener). Serverga To sifatida
                // o'zgarishsiz ketadi. Server boshqa shakl kutsa (masalan faqat emaillar ro'yxati), errors[] da ko'rinadi.
                d["To"] = Str(d, "Recipients");
                d["Message"] = Str(d, "Body");
                d["Subject"] = Str(d, "Subject");

                // Host / Protocol: Outlook add-in xat qaysi pochta serveri orqali ketishini bermaydi.
                // Taxminiy qiymat: yuboruvchi domeni va "smtp" (collection misolidagi qiymat).
                // TAXMIN — real server boshqa qiymat (masalan enum) kutsa, shu yer tuzatiladi.
                var from = Str(d, "From");
                var at = from.LastIndexOf('@');
                d["Host"] = at >= 0 ? from[(at + 1)..] : "";
                d["Protocol"] = "smtp";

                // Files: MainSender.ExtractFiles allaqachon [{OrginalName, Id}] ko'rinishiga keltirgan (Path olib tashlangan).
                // Ilovasiz xatda "Files" kaliti umuman yo'q — server uni ixtiyoriy deb qabul qiladi.

                // Nomi o'zgargan eski maydonlar olib tashlanadi: aks holda bir qiymat ikki nom bilan ketadi
                // (Sender va From) va server "must NOT have additional properties" deyishi mumkin.
                // AttachmentNames — Files[].OrginalName bilan takror.
                d.Remove("Time");
                d.Remove("Sender");
                d.Remove("Recipients");
                d.Remove("Body");
                d.Remove("AttachmentNames");
                // Source, Reason, IsBlocked — kontraktda yo'q, lekin dashboard uchun foydali. Hozircha qoldiriladi;
                // real server ularni rad etsa (errors[]), shu yerga d.Remove(...) qo'shing.
                break;
        }
    }

    // Qiymat satr bo'lsa o'zi, aks holda (null / DBNull / yo'q) — bo'sh satr.
    private static string Str(Dictionary<string, object> d, string key) =>
        d.TryGetValue(key, out var v) && v is string s ? s : "";
}
