using Microsoft.Data.Sqlite;

namespace CommonUtils.Db;

/// <summary>
/// Real: CommonUtils/DbConnection.cs — BITTA ulanish + lock(_gate), ORM yo'q (faqat parametrli SQL),
/// barcha loglar shu yerdan (WriteLog -> Log, WriteError -> Error).
/// </summary>
public static class DB
{
    private const string ProcessTag = "agent";

    // Bitta SQLite ulanishini bir vaqtda bir nechta oqim ishlata olmaydi — hamma SQL navbat bilan.
    private static readonly object _gate = new();
    private static readonly object _consoleGate = new();
    private static SqliteConnection _conn;
    private static bool _echoToConsole = true;

    // Jadvallar yaratiladi/yangilanadi, mavjud DB'da eski yozuvlar tozalanadi.
    public static void Open()
    {
        lock (_gate)
        {
            if (_conn != null) return;
            // Bir marta o'qiladi: servis rejimida BaseRoot foydalanuvchi kirgach o'zgarishi mumkin.
            var path = DataPaths.DbFile;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            bool existed = File.Exists(path);

            _conn = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadWriteCreate,
                DefaultTimeout = 10,
            }.ToString());
            _conn.Open();
            Execute("PRAGMA journal_mode=WAL;");
            Execute("PRAGMA busy_timeout=5000;");

            DbSchema.EnsureTables();
            DbSchema.ApplyAddedColumns();
            if (existed) DbSchema.Cleanup();
        }
    }

    public static int Execute(string sql, params (string Name, object Value)[] p)
    {
        lock (_gate)
        {
            using var cmd = Prepare(sql, p);
            return cmd.ExecuteNonQuery();
        }
    }

    public static object Scalar(string sql, params (string Name, object Value)[] p)
    {
        lock (_gate)
        {
            using var cmd = Prepare(sql, p);
            var v = cmd.ExecuteScalar();
            return v is DBNull ? null : v;
        }
    }

    // DBNull -> null.
    public static List<Dictionary<string, object>> Query(string sql, params (string Name, object Value)[] p)
    {
        lock (_gate)
        {
            using var cmd = Prepare(sql, p);
            using var r = cmd.ExecuteReader();
            var rows = new List<Dictionary<string, object>>();
            while (r.Read())
            {
                var row = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < r.FieldCount; i++)
                    row[r.GetName(i)] = r.IsDBNull(i) ? null : r.GetValue(i);
                rows.Add(row);
            }
            return rows;
        }
    }

    // Yangi Id ni qaytaradi. Jadval/ustun nomlari koddan, qiymatlar doim parametr.
    public static long Insert(string table, IDictionary<string, object> values)
    {
        var cols = values.Keys.ToList();
        var sql = $"INSERT INTO {table} ({string.Join(",", cols)}) VALUES ({string.Join(",", cols.Select(c => "@" + c))}); SELECT last_insert_rowid();";
        var p = cols.Select(c => ("@" + c, values[c])).ToArray();
        return Convert.ToInt64(Scalar(sql, p));
    }

    private static SqliteCommand Prepare(string sql, (string Name, object Value)[] p)
    {
        if (_conn == null) throw new InvalidOperationException("DB ochilmagan (DB.Open chaqirilmagan).");
        var cmd = _conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in p)
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    // Barcha jadvallarda bir xil format — SQLite datetime() bilan solishtirsa bo'ladi.
    public static string Now() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

    public static void WriteLog(string message) => AddLog(ConsoleColor.Gray, message);

    // Muhim hodisa (masalan Outlook xati): ruxsat — yashil, blok — sariq.
    public static void Event(string message, bool blocked = false) =>
        AddLog(blocked ? ConsoleColor.Yellow : ConsoleColor.Green, message);

    // Log jadvali serverga 'log' kanali bilan ketadi. DB ishlamasa — agent.log.
    private static void AddLog(ConsoleColor color, string message)
    {
        Echo(color, message);
        try
        {
            Execute("INSERT INTO Log (Time, Process, Message) VALUES (@t, @p, @m)",
                ("@t", Now()), ("@p", ProcessTag), ("@m", message));
        }
        catch
        {
            DataPaths.AppendTextLog("agent.log", $"[{ProcessTag}] {message}");
        }
    }

    public static void WriteError(string source, Exception ex) => WriteError(source, ex.Message, ex.ToString());

    public static void WriteError(string source, string message, string stack = null)
    {
        Echo(ConsoleColor.Red, $"ERROR {source}: {message}");
        try
        {
            Execute("INSERT INTO Error (Time, Process, Source, Message, StackTrace) VALUES (@t, @p, @s, @m, @st)",
                ("@t", Now()), ("@p", ProcessTag), ("@s", source), ("@m", message), ("@st", stack));
        }
        catch
        {
            DataPaths.AppendTextLog("agent.log", $"[{ProcessTag}] ERROR {source}: {message}");
        }
    }

    private static void Echo(ConsoleColor color, string message)
    {
        if (!_echoToConsole) return;
        lock (_consoleGate)
        {
            // Konsol yo'qolsa (servis, RDP sessiyasi almashganda) IOException — konsolga yozish o'chiriladi.
            try
            {
                var old = Console.ForegroundColor;
                Console.ForegroundColor = color;
                Console.WriteLine($"{DateTime.Now:HH:mm:ss} [{ProcessTag}] {message}");
                Console.ForegroundColor = old;
            }
            catch (IOException)
            {
                _echoToConsole = false;
            }
        }
    }

    public static string Trim(string s, int max) => s == null ? "" : (s.Length <= max ? s : s.Substring(0, max) + "…");
}
