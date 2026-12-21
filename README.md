# ProFlow Mock — Outlook DLP yo'lini o'rganish uchun

Bu **Datagaze ProFlow DLP agentining o'quv nusxasi (mock)**, faqat **Outlook (classic)** xatlarini nazorat qilish
yo'li qoldirilgan: Outlook add-in → agent (`localhost:3555/outlook`) → backend (alpha) → `block` / ruxsat.

USB, fayl nusxalash, web, print, clipboard, helper va simulyator **olib tashlangan**.
Ular qanday ishlashi kod izohlarida ("Real: ...") qisqa eslatib o'tilgan. Socket.IO faqat ulanish sifatida bor:
dashboard'dagi "online" belgisi shunga bog'liq. Socket buyruqlari mockda yo'q.

> Server — **alpha** (`AgentInfo.ServerAddressList` = `87.192.248.251`), v1 API (`/api/client/...`), HTTPS,
> SPKI pinning, JWT. Boshqa server uchun agentga `-ip <ip>` bering.

Batafsil hujjatlar: **[docs/README.md](docs/README.md)**.

---

## 1. Ishga tushirish

Talablar: Windows, .NET 10 SDK. Outlook add-in uchun — Visual Studio + Office/SharePoint workload.

```powershell
powershell -File C:\Dev\ProFlowMock\build.ps1
```

```powershell
C:\Dev\ProFlowMock\dist-debug\ProFlowSvc.exe
```

1. **ProFlowSvc** (supervisor) — `ProFlow.exe` ni alohida oynada ishga tushiradi va u yiqilsa qayta tushiradi.
   Servissiz ham bo'ladi: `dist-debug\ProFlow.exe`.
2. **Outlook add-in** — `ProFlowMock\ProFlowMock.slnx` ni Visual Studio'da oching, `ProFlowOutlookAddIn` ni F5 bilan
   ishga tushiring (Outlook add-in bilan ochiladi). Xat yuboring — agent konsolida `outlook: "<mavzu>" -> ...` qatori chiqadi.

Servis sifatida o'rnatish: [docs/09-servis-rejimi.md](docs/09-servis-rejimi.md).

---

## 2. Arxitektura

```
 ProFlowSvc.exe  (real: Windows servis, LocalSystem | mock: konsol yoki servis)
   │  explorer.exe ni kutadi -> ProFlow -isLogon start [-ip X]; chiqsa 1 s da qayta; watchdog; buyruqlar 128..136
   ▼
 ProFlow.exe  (agent)
   │  DB -> server tanlash -> register -> policy -> InjectorListener -> send cycle
   └──◄ http://localhost:3555/outlook  (Bearer c3RhdGljX3Rva2VuX2Zvcl93ZWJzZXJ2ZXI)  ◄── Outlook add-in (ThisAddIn.ItemSend)

 Server (alpha): REST :3501 (HTTPS) · health :3504 (HTTP)
```

| Qism | Real agentda | Mockda |
|---|---|---|
| Servis | Windows service, `ServiceController.ExecuteCommand(int)` | Konsol yoki servis (buyruqlar faqat servisda: `sc.exe control`) |
| Agent | WinExe, LocalSystem | Konsol oyna (loglar ko'rinsin) yoki servis ostida SYSTEM |
| Server aloqasi | HTTPS :3501 + wss :3503, SPKI pin | HTTPS :3501 + wss :3503, SPKI pin; socket **faqat "online" uchun** (buyruqlarsiz) |
| Outlook | VSTO add-in (net48) | VSTO add-in (net462) — **haqiqiy**, `ProFlowOutlookAddIn` |
| Boshqa modullar, helper | bor | **yo'q** |
| Registry | `HKLM\SOFTWARE\Datagaze\DLP` | `HKCU\Software\ProFlowMock\DLP` (servisda `HKLM\Software\ProFlowMock\DLP`) |
| DB | `<profil>\AppData\Roaming\Public Cache\6CE6…\MainFolder\core.dll` | `%APPDATA%\ProFlowMock\Public Cache\6CE6…\MainFolder\core.dll` |

Batafsil: [docs/01-arxitektura.md](docs/01-arxitektura.md).

---

## 3. Kodni qaysi tartibda o'qish kerak

| # | Fayl | Nimani o'rganasiz |
|---|---|---|
| 1 | [ProFlowOutlookAddIn/ProFlowOutlookAddIn/ThisAddIn.cs](ProFlowOutlookAddIn/ProFlowOutlookAddIn/ThisAddIn.cs) | `ItemSend`, manzillarni aniqlash, ilovalar, agentdan qaror so'rash, fail-open |
| 2 | [ProFlow/ProFlow/Modules/InjectorListener.cs](ProFlow/ProFlow/Modules/InjectorListener.cs) | :3555/outlook, token, xat → backend realtime → `block` |
| 3 | [ProFlow/ProFlow/ServerContract.cs](ProFlow/ProFlow/ServerContract.cs) | Lokal `Email` qatori → real server `email` shakli |
| 4 | [ProFlow/ProFlow/MainSender.cs](ProFlow/ProFlow/MainSender.cs) | Send cycle: `Log`, `Error`, `Email`; `ServerRejected`, autonomy |
| 5 | [ProFlow/ProFlow/Program.cs](ProFlow/ProFlow/Program.cs) + [Agent.cs](ProFlow/ProFlow/Agent.cs) | Start tartibi, register, policy |
| 6 | [ClientUtils/ClientUtils/DlpApiClient.cs](ClientUtils/ClientUtils/DlpApiClient.cs) + [CertificatePinning.cs](ClientUtils/ClientUtils/CertificatePinning.cs) | HTTPS, SPKI pin, multipart, realtime |
| 7 | [ClientUtils/ClientUtils/Auth/AgentAuth.cs](ClientUtils/ClientUtils/Auth/AgentAuth.cs) | `POST /api/client/create` → JWT, `Authorization` sarlavhasi |
| 8 | [CommonUtils/CommonUtils/Db/DB.cs](CommonUtils/CommonUtils/Db/DB.cs) + [DbSchema.cs](CommonUtils/CommonUtils/Db/DbSchema.cs) | Raw SQL, jadvallar, `AddedColumns` |
| 9 | [CommonUtils/CommonUtils/DlpRule.cs](CommonUtils/CommonUtils/DlpRule.cs) | Policy: `data[]` normallashtirish, `sender`, `outlook` |
| 10 | [ProFlowSvc/ProFlowSvc/Program.cs](ProFlowSvc/ProFlowSvc/Program.cs) | Supervisor, 128–136, watchdog |

---

## 4. Outlook add-in ↔ agent kontrakti

```
POST http://localhost:3555/outlook
Authorization: Bearer c3RhdGljX3Rva2VuX2Zvcl93ZWJzZXJ2ZXI      (AgentInfo.InjectorToken = ThisAddIn.AgentToken)
Content-Type: application/json

{ "sender": "...", "recipients": "to(a@x.uz; b@y.uz); cc(); bcc()", "subject": "...", "body": "...",
  "attachments": [ { "name": "fayl.pdf", "contentBase64": "..." } ] }

Javob: { "block": true|false, "reason": "..." }
```

- `block=true` → add-in `Cancel = true` qiladi va `/system` dagi `blockMessage` ni ko'rsatadi.
  `/system` da `outlook=false` → xat tekshirilmaydi; ilovalardan faqat `extensions` dagilari tekshiriladi.
- Agent timeout (10 s) yoki 401/500 — add-in **fail-open** (xat ketadi).
- Agent umuman yo'q (3555 yopiq) — keshdagi `isBlockIfOffline` hal qiladi: `true` → blok va xat
  `%LOCALAPPDATA%\ProFlowOutlook\queue\` ga (agent qaytgach fonda `POST /outlook`, `"queued": true`), `false` → xat ketadi.
  Policy'ni add-in `GET /system` dan oladi. Faqat real agentdagi marshrut nomlari ishlatiladi (KNOWLEDGEBASE §4.7).
- Qarorni **backend** beradi: agent xatni darhol `POST /api/client/data/email` ga (realtime) yuboradi va javobdagi
  `block` ni qaytaradi. Backend yetib bo'lmasa (yoki oxirgi health check uni o'lik degan bo'lsa — 8 s kutilmaydi) —
  xat lokal `Email` jadvaliga yoziladi (send cycle keyin yuboradi), qaror esa `outlook.blockIfOffline` bo'yicha.
- `ServerRejected`: server maydonni tanimasa HTTP 200 + `errors[]` — qatorlar baribir o'chiriladi (real agent kabi);
  tuzatish — `ServerContract.cs`.

Batafsil: [docs/07-outlook.md](docs/07-outlook.md).

---

## 5. Lokal DB'ni ko'rish

`%APPDATA%\ProFlowMock\Public Cache\6CE6C512EA433A7FC5C8841628E7696CD0FF7F2B\MainFolder\core.dll` — SQLite (WAL).

```sql
SELECT Time, Process, Message FROM Log ORDER BY Id DESC LIMIT 50;
SELECT Time, Sender, Subject, IsBlocked, Reason FROM Email;   -- backend yetmaganda navbatdagi xatlar
SELECT Key, substr(Value,1,80) FROM Configurations;
```

Hammasini noldan boshlash: `%APPDATA%\ProFlowMock` papkasini va `HKCU\Software\ProFlowMock` ni o'chiring.

Batafsil: [docs/04-lokal-db.md](docs/04-lokal-db.md).
