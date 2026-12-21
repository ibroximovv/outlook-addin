using System.Globalization;

namespace ProFlow;

/// <summary>
/// Lokal jadval qatori -> real server (/api/client/data/&lt;kanal&gt;) kutadigan JSON shakli. Lokal jadvallar o'zgarmaydi.
/// Qoidalar server javobidagi errors[] dan o'rganilgan; ba'zi turlar TAXMIN — server boshqasini kutsa, errors[] da ko'rinadi.
/// </summary>
public static class ServerContract
{
    public static void Apply(string channel, Dictionary<string, object> d)
    {
        switch (channel)
        {
            case "email":
                // {"DateTime":"15-03-2024 10:30:00","Host","Protocol","From","To","Subject","Message","Files":[{"OrginalName","Id"}]}
                // Majburiy: DateTime, Host, Protocol, From, To.

                // InvariantCulture: ba'zi madaniyatlarda vaqt ajratgichi ":" emas.
                var time = Str(d, "Time");
                d["DateTime"] = DateTime.TryParseExact(time, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
                    ? parsed.ToString("dd-MM-yyyy HH:mm:ss", CultureInfo.InvariantCulture)
                    : time;

                d["From"] = Str(d, "Sender");
                d["To"] = Str(d, "Recipients");
                d["Message"] = Str(d, "Body");
                d["Subject"] = Str(d, "Subject");

                // Add-in pochta serverini bermaydi. TAXMIN: yuboruvchi domeni va "smtp".
                var from = Str(d, "From");
                var at = from.LastIndexOf('@');
                d["Host"] = at >= 0 ? from[(at + 1)..] : "";
                d["Protocol"] = "smtp";

                // Eski nomlar olib tashlanadi. Source, Reason, IsBlocked kontraktda yo'q, lekin dashboard uchun qoldiriladi.
                d.Remove("Time");
                d.Remove("Sender");
                d.Remove("Recipients");
                d.Remove("Body");
                d.Remove("AttachmentNames");
                break;
        }
    }

    private static string Str(Dictionary<string, object> d, string key) =>
        d.TryGetValue(key, out var v) && v is string s ? s : "";
}
