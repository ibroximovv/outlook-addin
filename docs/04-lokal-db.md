# 4. Lokal DB (SQLite)

Fayl: `%APPDATA%\ProFlowMock\Public Cache\6CE6C512EA433A7FC5C8841628E7696CD0FF7F2B\MainFolder\core.dll`.
Paket: `Microsoft.Data.Sqlite`. **ORM yo'q** — hamma narsa parametrli raw SQL.

## `DB` klassi (`CommonUtils/CommonUtils/Db/DB.cs`)

- Jarayonda **bitta ulanish**, barcha chaqiruvlar bitta `lock` ostida (reentrant). Ikkinchi ulanish ochmang.
- **WAL** rejimi + `busy_timeout`.
- `Open(path, runCleanup)`: papka yaratadi → WAL → `DbSchema.EnsureTables()` → `ApplyAddedColumns()` → `Cleanup()`.

| Metod | Vazifa |
|---|---|
| `Execute(sql, params)` | INSERT/UPDATE/DELETE/PRAGMA, ta'sirlangan qatorlar soni |
| `Scalar(sql, params)` | bitta qiymat (`DBNull` → `null`) |
| `Query(sql, params)` | `List<Dictionary<string, object>>` |
| `Insert(table, dict)` | lug'atdan INSERT, yangi `Id` qaytaradi (qiymatlar doim parametr) |
| `InTransaction(func)` | Commit / Rollback |
| `Now()` | `yyyy-MM-dd HH:mm:ss` — barcha jadvallarda bir xil format |
| `WriteLog(msg)` | konsol + `Log` jadvali (DB ishlamasa matnli fayl) + kerak bo'lsa Event Log |
| `WriteError(src, ex)` | qizil konsol + `Error` jadvali + Event Log |
| `WriteHttpLog(...)` | `HttpLog` (serverga yuborilmaydi; aks holda cheksiz aylanish) |
| `Event(msg, blocked)` | muhim qaror: yashil/sariq konsol + `Log` |

Parametrlar kortej bilan: `DB.Query("SELECT * FROM T WHERE Id = @id", ("@id", 5))`.

## Sxema (`DbSchema.cs`)

Uch qoida — sxema o'zgarishi **faqat** shu yerdan:

1. **Yangi jadval** → `Tables` ga `CREATE TABLE IF NOT EXISTS` (har startda xavfsiz).
2. **Mavjud jadvalga yangi ustun** → `AddedColumns` ga `(Jadval, Ustun, Tur)`. Sabab: mijozlarning eski DB'larida
   jadval allaqachon bor, `CREATE TABLE IF NOT EXISTS` uni qayta yaratmaydi. `ApplyAddedColumns` `PRAGMA table_info`
   bilan tekshirib `ALTER TABLE ... ADD COLUMN` qiladi.
3. **Configurations kaliti** → `ConfigurationKeys` oq ro'yxatiga. Ro'yxatda yo'q kalitni `AgentConfiguration.Set`
   exception bilan rad etadi, `Cleanup` esa startda o'chiradi.

Hozirgi `AddedColumns`: `Email.Files`.

Hozirgi `ConfigurationKeys`: `dlpPolicy`, `authKey`, `pcId`, `serverAddress`, `lastSuccessfulConnect`.

### Retention (`Cleanup`, faqat agent startida)

- Noma'lum `Configurations` kalitlari o'chiriladi.
- `Log`/`Error`: o'qilgan (`IsRead=1`) va 10 kundan eski → o'chiriladi.
- So'ng `VACUUM`.

## Jadvallar

| Jadval | Kim yozadi | Server kanali | Format |
|---|---|---|---|
| `Configurations` | `AgentConfiguration` | — | Key/Value kesh |
| `Log`, `Error` | `DB.WriteLog/WriteError` | `log` | JSON, yuborilgach `IsRead=1` |
| `HttpLog` | `HttpLoggingHandler` | — (diagnostika) | |
| `Email` | InjectorListener (backend yetmaganda) | `email` | multipart |

Jadval ↔ kanal xaritasi: `CommonUtils/CommonUtils/Db/Channels.cs` (`ChannelDef(Table, ServerChannel, Multipart, MarkReadOnly)`).
`MainSender` har siklda shu ro'yxatni aylanadi.

## Yangi kanal qo'shish (cheklist)

1. `DbSchema.Tables` — `CREATE TABLE IF NOT EXISTS <Jadval> (Id INTEGER PRIMARY KEY AUTOINCREMENT, Time TEXT, ...)`.
2. `Channels.All` — `new("<Jadval>", "<kanal>", multipart)`.
3. Yozuvchi kod ichida `DB.Insert("<Jadval>", ...)`.
4. Real server boshqa maydon nomi/turini kutsa — `ProFlow/ServerContract.cs` ga `case "<kanal>"`.

## Foydali so'rovlar

```sql
SELECT Time, Process, Message FROM Log ORDER BY Id DESC LIMIT 50;
SELECT Time, Source, Message FROM Error ORDER BY Id DESC LIMIT 20;
SELECT Key, substr(Value,1,80), UpdatedAt FROM Configurations;
SELECT Time, Method, Url, Status, DurationMs FROM HttpLog ORDER BY Id DESC LIMIT 30;
SELECT Time, Sender, Subject, IsBlocked, Reason FROM Email;   -- yuborilmagan xatlar (yuborilgach o'chadi)
```
