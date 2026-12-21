using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CommonUtils;

/// <summary>
/// Real: CommonUtils/DlpRule.cs — GET /api/client/config dan keladigan policy.
/// [JsonProperty] shart: real loyihada obfuskatsiya atributsiz maydon nomini o'zgartiradi.
/// </summary>
public class DlpRule
{
    public static DlpRule Current { get; private set; } = new();

    public static void Load(string json) => Current = Normalize(json).ToObject<DlpRule>() ?? new DlpRule();

    // {"data":[{"name":"webcontrol","settings":[{"name":"blockMode","value":true}]}]} -> {"webcontrol":{"blockMode":true}}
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
                    // null bool maydonga o'qilmaydi — default qoladi.
                    if (!string.IsNullOrEmpty(key) && s["value"] is { Type: not JTokenType.Null } v) flat[key] = v;
                }
                root[name] = flat;
            }
        }

        // Serverda "outlook" moduli yo'q. TAXMIN: webcontrol.SMTP=true bo'lsa uning blockIfOffline'i Outlook'niki.
        if (root["outlook"] == null && root["webcontrol"] is JObject web && web.Value<bool?>("SMTP") == true)
        {
            var outlook = new JObject();
            if (web["blockIfOffline"] is { Type: not JTokenType.Null } v) outlook["blockIfOffline"] = v.DeepClone();
            root["outlook"] = outlook;
        }

        // "outlook" bo'limi bor = Outlook nazorati yoqilgan (/system dagi "outlook": true).
        if (root["outlook"] is JObject o) o["enabled"] = true;

        return root;
    }

    [JsonProperty("sender")] public SenderRule Sender { get; set; } = new();
    [JsonProperty("outlook")] public BlockRule Outlook { get; set; } = new();
}

public class SenderRule
{
    [JsonProperty("uploadPeriodInMinutes")] public int UploadPeriodInMinutes { get; set; } = 2;
    [JsonProperty("uploadItemsCount")] public int UploadItemsCount { get; set; } = 50;
    [JsonProperty("autonomyPeriodInDays")] public int AutonomyPeriodInDays { get; set; } = 7;
}

// Real /system da bitta bayroq — "isBlockIfOffline". Ikkala aloqa uchun ham shu:
//   agent  — backend'ga yeta olmasa true — blok, false — ruxsat;
//   add-in — agent (3555) yo'q bo'lsa keshdagi shu qiymat bo'yicha.
// enabled — Normalize qo'yadi (server config'ida "outlook"/SMTP bor-yo'qligi).
public class BlockRule
{
    [JsonProperty("enabled")] public bool Enabled { get; set; }
    [JsonProperty("blockIfOffline")] public bool BlockIfOffline { get; set; }
}
