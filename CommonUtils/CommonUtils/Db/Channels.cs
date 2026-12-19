namespace CommonUtils.Db;

/// <summary>
/// Lokal jadval -> server kanali xaritasi. MainSender shu ro'yxat bo'yicha aylanadi.
/// </summary>
/// <param name="Table">Lokal SQLite jadvali</param>
/// <param name="ServerChannel">POST /api/client/data/&lt;channel&gt;</param>
/// <param name="Multipart">true = fayl bilan (userData + isBlocked + files), false = JSON {"Data":[...]}</param>
/// <param name="MarkReadOnly">true = yuborilgach o'chirilmaydi, IsRead=1 qilinadi (Log/Error)</param>
// Bitta kanal tavsifi: qaysi lokal jadval qaysi server endpoint'iga va qanday formatda (JSON yoki multipart) ketadi.
public record ChannelDef(string Table, string ServerChannel, bool Multipart, bool MarkReadOnly = false);

// MainSender har siklda shu ro'yxatni aylanib chiqadi. Yangi kanal = DbSchema'da jadval + shu yerda bitta qator (+ kerak bo'lsa ServerContract.Apply da server shakliga tarjima).
public static class Channels
{
    public static readonly ChannelDef[] All =
    {
        // JSON kanallar (batch = 1000 qator)
        new("Log",          "log",           false, MarkReadOnly: true),
        new("Error",        "log",           false, MarkReadOnly: true),

        // Multipart kanallar (batch = sender.uploadItemsCount, default 50)
        new("Email",        "email",         true),
    };
}
