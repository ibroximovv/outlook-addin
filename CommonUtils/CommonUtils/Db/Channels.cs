namespace CommonUtils.Db;

// Lokal jadval -> POST /api/client/data/<ServerChannel>.
//   Multipart    — true: userData + isBlocked + files; false: JSON {"Data":[...]}
//   MarkReadOnly — true: yuborilgach o'chirilmaydi, IsRead=1 qilinadi
public record ChannelDef(string Table, string ServerChannel, bool Multipart, bool MarkReadOnly = false);

// Yangi kanal = DbSchema'da jadval + shu yerda qator (+ kerak bo'lsa ServerContract.Apply).
public static class Channels
{
    public static readonly ChannelDef[] All =
    {
        new("Log",   "log",   false, MarkReadOnly: true),
        new("Error", "log",   false, MarkReadOnly: true),
        new("Email", "email", true),
    };
}
