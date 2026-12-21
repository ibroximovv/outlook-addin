namespace CommonUtils.Db;

/// <summary>
/// Real: DBUpdates / AddedColumns. Sxema o'zgarishlari faqat shu yerda:
///  1) yangi jadval -> Tables
///  2) mavjud jadvalga yangi ustun -> AddedColumns (eski DB'larda ALTER TABLE bilan qo'shiladi)
///  3) Configurations kalitlari oq ro'yxati — noma'lum kalitlar startda o'chiriladi.
/// </summary>
public static class DbSchema
{
    private static readonly string[] Tables =
    {
        @"CREATE TABLE IF NOT EXISTS Configurations (
            Key       TEXT PRIMARY KEY,
            Value     TEXT,
            UpdatedAt TEXT)",
        @"CREATE TABLE IF NOT EXISTS Log (
            Id INTEGER PRIMARY KEY AUTOINCREMENT, Time TEXT, Process TEXT, Message TEXT, IsRead INTEGER NOT NULL DEFAULT 0)",
        @"CREATE TABLE IF NOT EXISTS Error (
            Id INTEGER PRIMARY KEY AUTOINCREMENT, Time TEXT, Process TEXT, Source TEXT, Message TEXT, StackTrace TEXT, IsRead INTEGER NOT NULL DEFAULT 0)",
        @"CREATE TABLE IF NOT EXISTS Email (
            Id INTEGER PRIMARY KEY AUTOINCREMENT, Time TEXT, Source TEXT, Sender TEXT, Recipients TEXT, Subject TEXT, Body TEXT,
            AttachmentNames TEXT, IsBlocked INTEGER, Reason TEXT, AttachmentPath TEXT)",
    };

    private static readonly (string Table, string Column, string Type)[] AddedColumns =
    {
        // [{"OrginalName":"shartnoma.pdf","Id":"<guid>","Path":"att\<guid>"}]
        ("Email", "Files", "TEXT"),
    };

    public static readonly HashSet<string> ConfigurationKeys = new(StringComparer.Ordinal)
    {
        "dlpPolicy", "authKey", "serverAddress", "lastSuccessfulConnect",
    };

    public static void EnsureTables()
    {
        foreach (var ddl in Tables) DB.Execute(ddl);
    }

    public static void ApplyAddedColumns()
    {
        foreach (var (table, column, type) in AddedColumns)
        {
            var cols = DB.Query($"PRAGMA table_info({table})").Select(r => (string)r["name"]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!cols.Contains(column))
                DB.Execute($"ALTER TABLE {table} ADD COLUMN {column} {type}");
        }
    }

    // Noma'lum config kalitlari va o'qilganiga 10 kundan oshgan loglar o'chiriladi, so'ng VACUUM.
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
