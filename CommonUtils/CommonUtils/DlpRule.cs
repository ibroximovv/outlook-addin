using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CommonUtils;

/// <summary>
/// Real: CommonUtils/DlpRule.cs — serverdan GET /api/client/config (v1; v3 da /api/v3/client/config) bilan keladigan policy.
/// MUHIM (real loyihada): serverga/serverdan boradigan HAR BIR maydonda [JsonProperty("nom")] bo'lishi shart,
/// aks holda Release build'dagi obfuskatsiya nomni o'zgartiradi va server maydonni jimgina tashlab yuboradi.
/// Mockda obfuskatsiya yo'q, lekin odat bo'lsin deb atributlar qo'yilgan.
/// </summary>
public class DlpRule
{
    // Hozir amaldagi policy — barcha modullar qaror qilishda shunga qaraydi.
    public static DlpRule Current { get; private set; } = new();
    // Xom JSON nusxasi (keshlash va diagnostika uchun).
    public static string CurrentJson { get; private set; } = "{}";

    // JSON'ni DlpRule obyektiga aylantiradi va Current ni almashtiradi (server javobi yoki keshdan).
    public static void Load(string json)
    {
        Current = Normalize(json).ToObject<DlpRule>() ?? new DlpRule();
        // Xom matn o'zgarishsiz saqlanadi — keshga va diagnostikaga server aynan nima yuborgani kerak.
        CurrentJson = json;
    }

    /// <summary>
    /// Server policy'sini (ro'yxat shakli) DlpRule o'qiy oladigan tekis obyektga keltiradi.
    ///
    /// Server: {"data":[{"name":"webcontrol","settings":[{"name":"blockMode","value":true}, ...]}]}
    /// data[] har bir elementi tekis obyektga aylantiriladi:
    ///   {"name":"webcontrol","settings":[{"name":"X","value":V}]}  ->  "webcontrol": {"X": V}
    /// Maydon nomlarining harf farqi (WhiteProcessList / whiteProcessList) muammo emas: Newtonsoft
    /// aniq moslik topmasa, katta-kichik harfga qaramasdan qidiradi.
    /// </summary>
    private static JObject Normalize(string json)
    {
        var root = string.IsNullOrWhiteSpace(json) ? new JObject() : JObject.Parse(json);

        if (root["data"] is JArray data)
        {
            foreach (var module in data.OfType<JObject>())
            {
                var name = module.Value<string>("name");
                if (string.IsNullOrEmpty(name) || module["settings"] is not JArray settings) continue;

                var flat = new JObject();
                foreach (var s in settings.OfType<JObject>())
                {
                    var key = s.Value<string>("name");
                    // value null bo'lsa o'tkazib yuboramiz: null'ni bool maydonga deserialize qilib bo'lmaydi, default qolsin.
                    if (!string.IsNullOrEmpty(key) && s["value"] is { Type: not JTokenType.Null } v) flat[key] = v;
                }
                root[name] = flat;
            }
        }

        // Outlook: real serverda alohida "outlook" moduli yo'q — pochta nazorati webcontrol ichida (SMTP kaliti).
        // TAXMIN: SMTP=true bo'lsa, Outlook xatlari webcontrol'ning blockMode / blockIfOffline
        // qoidalari bilan tekshiriladi. Server alohida "outlook" yuborsa — o'sha ishlatiladi.
        if (root["outlook"] == null && root["webcontrol"] is JObject web && web.Value<bool?>("SMTP") == true)
        {
            var outlook = new JObject();
            foreach (var key in new[] { "blockMode", "blockIfOffline" })
                if (web[key] is { Type: not JTokenType.Null } v) outlook[key] = v.DeepClone();
            root["outlook"] = outlook;
        }

        return root;
    }

    // Mock (faqat Outlook): policy'dan faqat ikki qism o'qiladi. Qolgan modullar (usbcontrol, printcontrol...) e'tiborsiz qoladi.
    [JsonProperty("sender")] public SenderRule Sender { get; set; } = new();
    [JsonProperty("outlook")] public BlockRule Outlook { get; set; } = new();
}

// MainSender sozlamalari: qanchada bir yuborish, bitta batch hajmi, offline'da necha kun avtonom ishlash.
public class SenderRule
{
    [JsonProperty("uploadPeriodInMinutes")] public int UploadPeriodInMinutes { get; set; } = 2;
    /// <summary>Faqat MOCK: demoda 2 daqiqa kutmaslik uchun. 0 bo'lsa daqiqalik qiymat ishlatiladi.</summary>
    [JsonProperty("debugUploadPeriodInSeconds")] public int DebugUploadPeriodInSeconds { get; set; }
    [JsonProperty("uploadItemsCount")] public int UploadItemsCount { get; set; } = 50;
    [JsonProperty("autonomyPeriodInDays")] public int AutonomyPeriodInDays { get; set; } = 7;
}

// Outlook qoidasi: bloklash rejimi va backend yetib bo'lmaganda bloklash kerakmi (InjectorListener faqat blockIfOffline'ni o'qiydi).
public class BlockRule
{
    [JsonProperty("blockMode")] public bool BlockMode { get; set; }
    [JsonProperty("blockIfOffline")] public bool BlockIfOffline { get; set; }
}
