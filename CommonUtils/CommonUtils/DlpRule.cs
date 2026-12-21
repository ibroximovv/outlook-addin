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

        // Serverda "outlook" moduli yo'q. TAXMIN: webcontrol.SMTP=true bo'lsa uning blockMode/blockIfOffline'i Outlook'niki.
        if (root["outlook"] == null && root["webcontrol"] is JObject web && web.Value<bool?>("SMTP") == true)
        {
            var outlook = new JObject();
            foreach (var key in new[] { "blockMode", "blockIfOffline" })
                if (web[key] is { Type: not JTokenType.Null } v) outlook[key] = v.DeepClone();
            root["outlook"] = outlook;
        }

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

// blockMode      — add-in uchun: agent (3555) yo'q bo'lsa xat bloklanadi.
// blockIfOffline — agent uchun: backend'ga yeta olmasa true — blok, false — ruxsat.
public class BlockRule
{
    [JsonProperty("blockMode")] public bool BlockMode { get; set; }
    [JsonProperty("blockIfOffline")] public bool BlockIfOffline { get; set; }
}
