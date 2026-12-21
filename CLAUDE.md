# CLAUDE.md

Bu fayl Claude Code (va boshqa yordamchilar) uchun ProFlowMock loyihasida ishlash qoidalari.
To'liq tavsif: [README.md](README.md), chuqur hujjatlar: [docs/](docs/README.md).

## Loyiha nima

**ProFlowMock** — Datagaze **ProFlow DLP agentining o'quv nusxasi (mock)**, faqat **Outlook (classic)** yo'li qoldirilgan:
`ProFlowOutlookAddIn/ThisAddIn.cs` (`ItemSend`) → agent `InjectorListener` `http://localhost:3555/outlook` (statik token)
→ backend `POST /api/client/data/email` (realtime) → `{block, reason}` → add-in `Cancel`.

Qolganlari (USB, minifilter, web, print, clipboard, app, fs modullari, `ProFlowHelper`, `ProFlowSim`, Socket.IO,
update checker) **olib tashlangan**. Asosiy e'tibor — `ThisAddIn.cs`.

Server: **alpha**, `AgentInfo.ServerAddressList` = `87.192.248.251` (v1 API, HTTPS + SPKI pinning, JWT).
Lokal mock server yo'q. Boshqa server uchun agentga `-ip <ip>`.

Zaxira (o'chirishdan oldingi to'liq nusxa): `C:\Dev\ProFlowMock-backup-2026-12-18.zip`.

## Tuzilma

| Papka | Loyiha | TFM | Vazifa |
|---|---|---|---|
| `CommonUtils/` | kutubxona | net10.0 | DB (raw SQL), sxema, policy modeli (`DlpRule`), konstantalar (`AgentInfo`), yo'llar, `UserSession`, `HostService` |
| `ClientUtils/` | kutubxona | net10.0 | REST klient (`DlpApiClient`), auth, SPKI pinning, HTTP log |
| `ProFlow/` | exe | net10.0-windows (WinForms) | Agent: start, register, policy, InjectorListener :3555/outlook, sender |
| `ProFlowSvc/` | exe | net10.0 | Supervisor (konsol yoki Windows servis), buyruqlar 128..136, watchdog |
| `ProFlowOutlookAddIn/` | VSTO | .NET Framework 4.6.2 | Outlook (classic) `ItemSend` → agent `/outlook` |
| `ProFlowSetup/` | WiX | — | MSI: agent + servis |
| `ProFlowMock/ProFlowMock.slnx` | yechim | — | Visual Studio uchun |
| `docs/` | hujjatlar | — | Arxitektura va qismlar bo'yicha MD hujjatlar |

## Build va ishga tushirish

```powershell
powershell -File C:\Dev\ProFlowMock\build.ps1          # ProFlowSvc + ProFlow, Debug, -> dist-debug\
```

- `build.ps1` Outlook add-in'ni **build qilmaydi** (VSTO, `dotnet build` qila olmaydi) — uni Visual Studio'da build qiling.
- `Directory.Build.props`: ProFlow, ProFlowSvc → `dist-debug\` (bitta papka; servis agentni shu papkadan topadi).
  CA1416 va nullable ogohlantirishlari o'chirilgan.
- Testlar yo'q. Tekshirish — ishga tushirib, Outlook'dan xat yuborib, konsol/DB/alpha dashboard'ga qarash.
- Agent ishlab turganda `dist-debug\*.exe` qulflanadi — build'dan oldin agent/servisni to'xtating.

Ishga tushirish (konsol rejimi, alpha serverga ulanadi):

```powershell
C:\Dev\ProFlowMock\dist-debug\ProFlowSvc.exe
```

Servis sifatida (admin PowerShell; to'liq qo'llanma: `docs/09-servis-rejimi.md`):

```powershell
sc.exe create ProFlowSvc binPath= "C:\ProFlowMock\ProFlowSvc.exe -ip 87.192.248.251" start= demand obj= LocalSystem DisplayName= "ProFlow DLP Service (mock)"
sc.exe start ProFlowSvc;  sc.exe control ProFlowSvc 130;  sc.exe stop ProFlowSvc;  sc.exe delete ProFlowSvc
```

## Muhim konvensiyalar (buzmang)

- **Til:** kod izohlari, loglar va hujjatlar **o'zbek tilida** (lotin). Yangi kod ham shunday bo'lsin.
- **"Real: ... / Mock: ..."** — deyarli har klass boshida real agent qanday ishlashi va mock nimasi bilan farq qilishi
  yozilgan. Yangi kod qo'shsangiz shu uslubni saqlang. `KNOWLEDGEBASE.md §N` havolalari real agent hujjatiga ishora
  (u bu repoda **yo'q**).
- **Statik token:** `AgentInfo.InjectorToken` va `ThisAddIn.AgentToken` **bir xil** bo'lishi shart (aks holda 401).
- **DB:** faqat raw SQL (`DB.Execute/Query/Scalar/Insert`), ORM yo'q. Bitta ulanish + `lock`. Qiymatlar doim parametr.
- **Sxema o'zgarishi:** yangi jadval → `DbSchema.Tables`; mavjud jadvalga ustun → `DbSchema.AddedColumns`
  (CREATE TABLE ni o'zgartirish eski DB'larga ta'sir qilmaydi). Yangi `Configurations` kaliti →
  `DbSchema.ConfigurationKeys` (aks holda `Set` exception tashlaydi, `Cleanup` o'chiradi).
- **Kanallar:** `Channels.All` = `Log`, `Error`, `Email`. Yangi kanal = `DbSchema` jadvali + `Channels.All` qatori
  + kerak bo'lsa `ServerContract.Apply` da server shakliga tarjima.
- **Lokal ustun ≠ server maydoni.** Lokal jadvallar o'zgarmaydi; real server kutadigan nomlar/turlar faqat
  `ProFlow/ServerContract.cs` da (server `errors[]` javoblaridan o'rganilgan) qo'yiladi.
- **JSON:** serverga boradigan har maydonda `[JsonProperty("nom")]` (real loyihada obfuskatsiya sababli shart).
  `"OrginalName"` imlosi real kontraktdan — **tuzatmang**.
- **Fail-open / offline blok:** add-in agent tirik bo'lsa (har qanday HTTP javob) har xatni `/outlook` ga yuboradi.
  Agent porti yopiq (3555) + keshdagi `isBlockIfOffline=true` → **blok** va xat `%LOCALAPPDATA%\ProFlowOutlook\queue\` ga,
  agent qaytgach fonda `POST /outlook` ga (`"queued": true` bilan, javobi kutilmaydi) ketadi. Agent timeout/xato →
  **ruxsat**. Agent backend'ga yeta olmasa — `outlook.blockIfOffline` (`/system` da `isBlockIfOffline` — real agentdagi kabi bitta bayroq).
- **Faqat real marshrut nomlari:** real agentda `/system`, `/telegram`, `/whatsapp`, `/outlook` bor (KNOWLEDGEBASE §4.7).
  Add-in faqat `GET /system` (policy: `isBlockIfOffline`) va `POST /outlook` ishlatadi. Yangi marshrut o'ylab topmang.
  `/system` shakli va token real agentdan olingan (`InjectorListener.SystemInfo`) — nomlarni o'zgartirmang.
  TAXMIN: real `/outlook` ortiqcha maydonlarni qabul qilishi — mentordan aniqlanadi.
- **Xavfsizlik chegaralari:** mock o'z jarayonidan (`AgentInfo.KillList`: ProFlow) boshqa hech narsani o'ldirmaydi,
  kompyuterni o'chirmaydi. HKLM'ga faqat o'z kaliti `HKLM\Software\ProFlowMock\DLP` ga (servis rejimida) yozadi;
  fayl/papka/servis ACL'lariga tegmaydi. Bu chegaralarni buzadigan kod qo'shmang.
- **Ikki rejim:** `ProFlowSvc` servis (LocalSystem) yoki konsol. Servis rejimini `UserSession.IsSystem` (jarayon SYSTEM)
  bilan aniqlang; "kirgan foydalanuvchi" (DB papkasi, register'dagi user/SID) — faqat `UserSession.Current`
  orqali, `Environment.UserName`/`%APPDATA%` orqali emas. Batafsil: `docs/09-servis-rejimi.md`.
- Server `200 + errors[]` qaytarsa qatorlar real agent kabi **o'chiriladi** (`ServerRejected` logi qoladi).
  Kontrakt xatosini o'sha log qatoridan ko'rib, `ServerContract.cs` ni tuzating.

## Foydalanuvchi bilan ishlash

- Foydalanuvchi o'rganish uchun yozadi. O'rganish qismlari (Outlook add-in, agent tomonidagi DB yozuvlari, auth) ni
  **foydalanuvchi o'zi yozadi**: kodni chatda bosqichma-bosqich ko'rsating, ular yozadi, siz tekshirasiz.
  Foydalanuvchi "o'zing to'g'irla / yozib ber" desagina faylni o'zingiz tahrirlang va o'zbekcha `//` izohlar qo'shing.
- Javoblar o'zbek tilida.

## Ma'lumotlar qayerda

- Agent DB: `%APPDATA%\ProFlowMock\Public Cache\6CE6C512EA433A7FC5C8841628E7696CD0FF7F2B\MainFolder\core.dll` (SQLite, WAL).
  Servis rejimida ham — **kirgan foydalanuvchining** `%APPDATA%` i (agent SYSTEM bo'lsa ham).
- Xat ilovalari: `...\MainFolder\att\` (server qabul qilgach o'chiriladi).
- Zaxira matnli loglar: konsolda `%APPDATA%\ProFlowMock\Temp\Datagaze\<Y>\<M>\<D>\`; servis rejimida (svc + agent)
  `%ProgramData%\ProFlowMock\Temp\Datagaze\<Y>\<M>\<D>\` (`log.log`/`error.log` — servis, `agent.log` — agent).
- Registry: konsolda `HKCU\Software\ProFlowMock\DLP`, servis rejimida `HKLM\Software\ProFlowMock\DLP`.
- Noldan boshlash: yuqoridagi papkalar + `HKCU\Software\ProFlowMock` (+ servis rejimida `HKLM\Software\ProFlowMock`) ni o'chirish.
