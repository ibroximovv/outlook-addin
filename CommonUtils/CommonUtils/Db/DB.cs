using Microsoft.Data.Sqlite;

namespace CommonUtils.Db;

/// <summary>
/// Real: CommonUtils/DbConnection.cs.
///  * BITTA ulanish, qayta kiriladigan (reentrant) lock(_gate) bilan ketma-ketlashtiriladi.
///    Hech qachon ikkinchi ulanish ochmang.
///  * Barcha loglar shu yerdan: WriteLog -> Log, WriteError -> Error.
///  * ORM yo'q: hamma narsa parametrli SQL.
///
/// Mock: DB faylini faqat agent ochadi.
/// Shuning uchun WAL rejimi + busy_timeout yoqilgan.
/// </summary>
public static class DB
{
    // Bitta qulf: barcha SQL chaqiruvlari navbat bilan bajariladi (bitta SQLite ulanishini bir vaqtda bir nechta oqim ishlata olmaydi).
    private static readonly object _gate = new();
    // Jarayon bo'yi yagona ulanish (Open'da ochiladi, Close'da yopiladi).
    private static SqliteConnection _conn;

    /// <summary>Log yozuvlarida qaysi jarayon yozganini ko'rsatadi ("agent").</summary>
    public static string ProcessTag { get; set; } = "agent";

    /// <summary>Mock uchun: loglarni konsolga ham chiqarish (real agent oynasiz ishlaydi).</summary>
    public static bool EchoToConsole { get; set; } = true;

    // Boshqa klasslar log yozishdan oldin DB ochiqligini tekshirishi uchun (masalan, HostService).
    public static bool IsOpen => _conn != null;

    // DB'ni ochadi: papka yaratadi, WAL rejimini yoqadi (o'qish va yozish bir-birini to'smasligi uchun), jadvallarni yaratadi/yangilaydi va eski yozuvlarni tozalaydi.
    public static void Open(string path = null, bool runCleanup = true)
    {
        lock (_gate)
        {
            if (_conn != null) return;
            path ??= DataPaths.DbFile;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            bool existed = File.Exists(path);

            var csb = new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadWriteCreate,
                DefaultTimeout = 10,
            };
            _conn = new SqliteConnection(csb.ToString());
            _conn.Open();
            Execute("PRAGMA journal_mode=WAL;");
            Execute("PRAGMA busy_timeout=5000;");

            DbSchema.EnsureTables();
            DbSchema.ApplyAddedColumns();

            // Real: tozalash faqat MAVJUD DB ochilganda, start paytida (keyin VACUUM).
            if (existed && runCleanup) DbSchema.Cleanup();
        }
    }

    // Ulanishni yopadi va pool'ni tozalaydi — fayl boshqa jarayon tomonidan o'chirilishi mumkin bo'lishi uchun.
    public static void Close()
    {
        lock (_gate)
        {
            _conn?.Dispose();
            _conn = null;
            SqliteConnection.ClearAllPools();
        }
    }

    // ---------------------------------------------------------------- raw SQL helpers

    // Natija qaytarmaydigan SQL (INSERT/UPDATE/DELETE/PRAGMA); ta'sirlangan qatorlar sonini qaytaradi.
    public static int Execute(string sql, params (string Name, object Value)[] p)
    {
        lock (_gate)
        {
            using var cmd = Prepare(sql, p);
            return cmd.ExecuteNonQuery();
        }
    }

    // Bitta qiymat qaytaradigan SQL uchun (bitta ustun yoki COUNT). DBNull ni null ga aylantiradi.
    public static object Scalar(string sql, params (string Name, object Value)[] p)
    {
        lock (_gate)
        {
            using var cmd = Prepare(sql, p);
            var v = cmd.ExecuteScalar();
            return v is DBNull ? null : v;
        }
    }

    // SELECT natijasini 'ustun -> qiymat' lug'atlari ro'yxatiga aylantiradi — ORM'siz, lekin qulay o'qish uchun.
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

    /// <summary>
    /// Ustun->qiymat lug'atidan INSERT yasaydi. Bu ORM emas: jadval/ustun nomlari kod ichida qat'iy,
    /// qiymatlar esa doim parametr sifatida beriladi (SQL injection yo'q).
    /// </summary>
    // Modullar hodisani jadvalga yozishi uchun universal yordamchi; yangi qator Id sini qaytaradi.
    public static long Insert(string table, IDictionary<string, object> values)
    {
        var cols = values.Keys.ToList();
        var sql = $"INSERT INTO {table} ({string.Join(",", cols)}) VALUES ({string.Join(",", cols.Select(c => "@" + c))}); SELECT last_insert_rowid();";
        var p = cols.Select(c => ("@" + c, values[c])).ToArray();
        return Convert.ToInt64(Scalar(sql, p));
    }

    // Bir nechta SQL'ni atomik bajarish: hammasi muvaffaqiyatli bo'lsa Commit, xato bo'lsa Rollback.
    public static T InTransaction<T>(Func<T> work)
    {
        lock (_gate)
        {
            using var tx = _conn.BeginTransaction();
            try
            {
                var result = work();
                tx.Commit();
                return result;
            }
            catch
            {
                tx.Rollback();
                throw;
            }
        }
    }

    // Buyruq yasaydi va parametrlarni bog'laydi (null -> DBNull). Qiymatlar doim parametr — SQL injection'dan himoya shu yerda.
    private static SqliteCommand Prepare(string sql, (string Name, object Value)[] p)
    {
        if (_conn == null) throw new InvalidOperationException("DB ochilmagan (DB.Open chaqirilmagan).");
        var cmd = _conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in p)
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    // Barcha jadvallarda bir xil vaqt formati — SQLite datetime() bilan solishtirsa bo'ladi.
    public static string Now() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

    // ---------------------------------------------------------------- logging (real: DB.WriteLog / WriteError)

    // Oddiy log: konsolga chiqaradi va Log jadvaliga yozadi (keyin serverga 'log' kanali bilan ketadi). DB ishlamasa — matnli faylga.
    public static void WriteLog(string message)
    {
        Echo(ConsoleColor.Gray, message);
        // Mock qulayligi: server bilan aloqa qatorlari Event Viewer'da ham ko'rinsin (EventLogSink.Rules bo'yicha filtrlanadi).
        EventLogSink.FromLog(ProcessTag, message);
        try
        {
            Execute("INSERT INTO Log (Time, Process, Message) VALUES (@t, @p, @m)",
                ("@t", Now()), ("@p", ProcessTag), ("@m", message));
        }
        catch
        {
            // Real: DB ishlamasa agent.log ga yoziladi.
            DataPaths.AppendTextLog("agent.log", $"[{ProcessTag}] {message}");
        }
    }

    // Exception'dan qulay overload: xabar + to'liq stack trace.
    public static void WriteError(string source, Exception ex) => WriteError(source, ex.Message, ex.ToString());

    // Xato logi: qizil rangda konsolga va Error jadvaliga, manba nomi bilan — xato qayerda bo'lganini topish uchun.
    public static void WriteError(string source, string message, string stack = null)
    {
        Echo(ConsoleColor.Red, $"ERROR {source}: {message}");
        // Xatolar Event Log'ga har doim (Error darajasida) yoziladi.
        EventLogSink.FromError(ProcessTag, source, message, stack);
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


    // Backend bilan bitta REST almashinuvi (HttpLoggingHandler): HttpLog jadvaliga + Event Viewer'ga (ID 4000).
    // status = 0 — javob kelmadi (tarmoq xatosi / timeout). Log jadvaliga YOZILMAYDI: u serverga 'log' kanali bilan
    // ketadi va o'sha so'rov yana shu yerga tushib, cheksiz aylanish bo'lardi.
    public static void WriteHttpLog(string method, string url, int status, long durationMs, string request, string response)
    {
        EventLogSink.FromHttp(ProcessTag, method, url, status, durationMs, request, response);
        try
        {
            Execute("INSERT INTO HttpLog (Time, Method, Url, Status, DurationMs, Request, Response) VALUES (@t, @m, @u, @s, @d, @rq, @rs)",
                ("@t", Now()), ("@m", method), ("@u", url), ("@s", status), ("@d", durationMs), ("@rq", request), ("@rs", response));
        }
        catch
        {
            DataPaths.AppendTextLog("http.log", $"{method} {url} -> {status} ({durationMs} ms)\n{request}\n<<<\n{response}\n");
        }
    }

    /// <summary>Muhim qaror/hodisalar uchun rangli konsol chiqishi (faqat mock).</summary>
    // Muhim qaror (ruxsat/blok) uchun: yashil yoki sariq rangda ko'rinadi va Log jadvaliga ham tushadi.
    public static void Event(string message, bool blocked = false)
    {
        Echo(blocked ? ConsoleColor.Yellow : ConsoleColor.Green, message);
        // "Serverda ro'yxatdan o'tildi", "Server holati o'zgardi" kabi qatorlar shu metod orqali keladi.
        EventLogSink.FromLog(ProcessTag, message);
        try
        {
            Execute("INSERT INTO Log (Time, Process, Message) VALUES (@t, @p, @m)",
                ("@t", Now()), ("@p", ProcessTag), ("@m", message));
        }
        catch { }
    }

    // Bir nechta oqim konsolga bir vaqtda yozganda ranglar aralashib ketmasligi uchun.
    private static readonly object _consoleGate = new();

    // Konsolga rangli qator chiqaradi (faqat mock — real agent oynasiz ishlaydi).
    private static void Echo(ConsoleColor color, string message)
    {
        if (!EchoToConsole) return;
        lock (_consoleGate)
        {
            // Konsol yo'qolishi mumkin: servis (konsolsiz), RDP/sessiya almashganda konsol yopilishi.
            // Shunda Console.ForegroundColor IOException ("No process is on the other end of the pipe") tashlaydi —
            // uni ushlamasak, log yozayotgan oqim (taymer) jarayonni yiqitadi.
            // Log yozish dasturni hech qachon yiqitmasligi kerak: xatoda konsolga yozishni o'chiramiz, DB'ga yozish davom etadi.
            try
            {
                var old = Console.ForegroundColor;
                Console.ForegroundColor = color;
                Console.WriteLine($"{DateTime.Now:HH:mm:ss} [{ProcessTag}] {message}");
                Console.ForegroundColor = old;
            }
            catch (IOException)
            {
                EchoToConsole = false;
            }
        }
    }

    // Uzun matnni loglar uchun qisqartiradi (oxiriga ... qo'yadi).
    public static string Trim(string s, int max) => s == null ? "" : (s.Length <= max ? s : s.Substring(0, max) + "…");
}
