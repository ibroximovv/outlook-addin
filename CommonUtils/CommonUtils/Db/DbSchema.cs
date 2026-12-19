namespace CommonUtils.Db;

/// <summary>
/// Real: DBUpdates / AddedColumns. Sxema o'zgarishlari faqat shu yerdan o'tadi:
///  1) yangi jadval -> Tables ga CREATE TABLE IF NOT EXISTS
///  2) mavjud jadvalga yangi ustun -> AddedColumns ga (eski DB'larda ALTER TABLE bilan qo'shiladi)
///  3) Configurations kalitlari oq ro'yxati — noma'lum kalitlar startda o'chiriladi.
/// </summary>
public static class DbSchema
{
    // Barcha lokal jadvallar DDL'i. IF NOT EXISTS — har startda xavfsiz qayta bajariladi.
    private static readonly string[] Tables =
    {
        // --- tizim jadvallari
        @"CREATE TABLE IF NOT EXISTS Configurations (
            Key       TEXT PRIMARY KEY,
            Value     TEXT,
            UpdatedAt TEXT)",
        @"CREATE TABLE IF NOT EXISTS Log (
            Id INTEGER PRIMARY KEY AUTOINCREMENT, Time TEXT, Process TEXT, Message TEXT, IsRead INTEGER NOT NULL DEFAULT 0)",
        @"CREATE TABLE IF NOT EXISTS Error (
            Id INTEGER PRIMARY KEY AUTOINCREMENT, Time TEXT, Process TEXT, Source TEXT, Message TEXT, StackTrace TEXT, IsRead INTEGER NOT NULL DEFAULT 0)",
        // Agent <-> backend REST trafigi (HttpLoggingHandler). Diagnostika uchun — serverga YUBORILMAYDI (Channels'da yo'q).
        @"CREATE TABLE IF NOT EXISTS HttpLog (
            Id INTEGER PRIMARY KEY AUTOINCREMENT, Time TEXT, Method TEXT, Url TEXT, Status INTEGER, DurationMs INTEGER,
            Request TEXT, Response TEXT)",

        // --- kanal jadvallari (har biri serverdagi bitta channel ga mos, qarang: Channels.cs)
        @"CREATE TABLE IF NOT EXISTS Email (
            Id INTEGER PRIMARY KEY AUTOINCREMENT, Time TEXT, Source TEXT, Sender TEXT, Recipients TEXT, Subject TEXT, Body TEXT,
            AttachmentNames TEXT, IsBlocked INTEGER, Reason TEXT, AttachmentPath TEXT)",
    };

    /// <summary>
    /// Real: AddedColumns. Jadval yaratilgandan KEYIN qo'shilgan ustunlar.
    /// CREATE TABLE ga yozilsa yangi DB'da bo'ladi, lekin eski mijoz DB'larida bo'lmaydi — shuning uchun bu ro'yxat.
    /// </summary>
    private static readonly (string Table, string Column, string Type)[] AddedColumns =
    {
        // Xat ilovalari ro'yxati, JSON: [{"OrginalName":"shartnoma.pdf","Id":"<guid>","Path":"<att\<guid>>"}].
        // Real server email'da Files[{OrginalName,Id}] kutadi va multipart fayl nomini Id bilan bog'laydi.
        // Oldin hamma ilova bitta zip'ga yig'ilardi (AttachmentPath) — u hech qaysi Id ga mos kelmasdi.
        // CREATE TABLE ga emas, shu yerga: mijozlarning eski DB'larida Email jadvali allaqachon bor,
        // "CREATE TABLE IF NOT EXISTS" uni qayta yaratmaydi, demak ustun faqat ALTER TABLE bilan qo'shiladi.
        ("Email", "Files", "TEXT"),
    };

    /// <summary>Real: noma'lum Configurations kalitlari startda o'chiriladi. Yangi kalit qo'shsangiz — shu yerga ham.</summary>
    public static readonly HashSet<string> ConfigurationKeys = new(StringComparer.Ordinal)
    {
        "dlpPolicy", "authKey", "pcId", "serverAddress", "lastSuccessfulConnect",
    };

    // Har bir CREATE TABLE ni bajaradi: yangi DB'da jadvallar paydo bo'ladi, eskisida hech narsa o'zgarmaydi.
    public static void EnsureTables()
    {
        foreach (var ddl in Tables) DB.Execute(ddl);
    }

    // PRAGMA table_info bilan mavjud ustunlarni oladi va yetishmaganlarini ALTER TABLE bilan qo'shadi — eski DB'larni migratsiya qilish uchun.
    public static void ApplyAddedColumns()
    {
        foreach (var (table, column, type) in AddedColumns)
        {
            var cols = DB.Query($"PRAGMA table_info({table})").Select(r => (string)r["name"]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!cols.Contains(column))
                DB.Execute($"ALTER TABLE {table} ADD COLUMN {column} {type}");
        }
    }

    /// <summary>Real retention: Log/Error o'qilgan + 10 kun; so'ng VACUUM.</summary>
    // Startda bir marta: noma'lum config kalitlarini va eski loglarni o'chiradi, so'ng VACUUM bilan fayl hajmini kichraytiradi.
    public static void Cleanup()
    {
        var keys = DB.Query("SELECT Key FROM Configurations").Select(r => (string)r["Key"]).ToList();
        foreach (var k in keys.Where(k => !ConfigurationKeys.Contains(k)))
            DB.Execute("DELETE FROM Configurations WHERE Key = @k", ("@k", k));

        DB.Execute("DELETE FROM Log WHERE IsRead = 1 AND Time < datetime('now','localtime','-10 days')");
        DB.Execute("DELETE FROM Error WHERE IsRead = 1 AND Time < datetime('now','localtime','-10 days')");
        DB.Execute("VACUUM");
    }
}
