# 2. Agent: start tartibi va hayot sikli

## Supervisor (`ProFlowSvc`)

1. Argument: `-ip <server>` (ixtiyoriy) — agentga uzatiladi.
2. Fonda: xotira watchdog'i (`WatchdogLoop`).
3. `explorer.exe` paydo bo'lguncha kutadi (real: foydalanuvchi sessiyasi bo'lishi kerak).
4. `ProFlow.exe -isLogon start [-ip X]` ni ishga tushiradi. Agent chiqsa — **1 s dan keyin qayta** ishga tushiradi
   (agentni "o'chmas" qiladigan mexanizm). `_stopRequested=true` bo'lsa qayta ishga tushirmaydi.
5. Watchdog (mockda har 1 daqiqa, real 30 daqiqa): agent > 2048 MB → restart (realda helper ham; mockda yo'q).
6. Buyruqlar (`HostService.Commands`, faqat servis rejimida: `sc.exe control ProFlowSvc <kod>`):

| Kod | Nomi | Servis nima qiladi (mock) |
|---|---|---|
| 128 | StopAgent | agentni o'ldiradi, qayta ishga tushirmaydi |
| 129 | StartAgent | o'ldiradi va qayta ishga tushiradi |
| 130 | RestartAgent | o'ldiradi → exit handler qayta tushiradi |
| 131 | CleanAllData | `Public Cache` papkasini o'chiradi, qayta ishga tushiradi |
| 132 | RemoveAgent | to'xtatadi (real: CA'larni o'chirib `msiexec /x`) |
| 133 | TurnOfComputer | faqat log (real: `shutdown /s`) |
| 134 | RestartComputer | faqat log (real: `shutdown /r`) |
| 135 | PoliticsChanged | agentni restart → policy qayta olinadi |
| 136 | HasNewUpdates | real: update pack'ni tekshirib qo'llaydi |

Servis DB ishlatmaydi — loglari konsol + matnli fayl (`DataPaths.AppendTextLog`).

## Agent: `Program.Main` (`ProFlow/ProFlow/Program.cs`)

Qadamlar tartibi muhim — har biri keyingisiga zamin:

| # | Qadam | Kod |
|---|---|---|
| 1 | Single-instance mutex (`Local\ProFlowMock.Agent.{GUID}`) — ikkinchi nusxa chiqadi | `Mutex` |
| 3 | DB ochish (+ jadvallar, migratsiya, tozalash), keshdagi policy | `DB.Open()`, `AgentConfiguration.LoadCached()` |
| 2 | Server ro'yxati: `-ip` → `srvad.tc` → registry `serverList` → `AgentInfo.ServerAddressList` | `ServerControl.LoadServerList` |
| 7 | Qurilma ID: registry `InstallationId` (GUID), `OldPcId` = hardware MD5 | `InstallationId.Load` |
| 8 | Server tanlash: TCP probe :3501 (2 s), birinchi javob bergani | `ServerControl.GetServerAddress` |
| 8a | **Server almashgan bo'lsa** — eski `authKey` va `dlpPolicy` keshi tozalanadi (yuborilmagan qatorlar qoladi) | `Program.Main` |
| 8b | Health check → `IsServerHealthy` | `DlpApiClient.HealthCheckAsync` |
| 10 | `Agent.Start()` | `Agent.cs` |
| 11 | `Application.Run(new ApplicationContext())` — Windows xabar sikli; Ctrl+C → `Shutdown()` | |

(Real tartibda 2-qadam DB'dan oldin; mockda log DB'ga tushishi uchun DB avval ochiladi.)

## `Agent.Start()`

```
Api = new DlpApiClient(server); Api.Unauthorized += OnUnauthorized   // 401 -> authKey = null
Socket.Unauthorized += OnUnauthorized                                // socket 44 Unauthorized -> authKey = null
Register()                         // POST /api/client/create -> token -> Configurations.authKey
FetchPolicy()                      // GET /api/client/config -> DlpRule.Load + kesh (sender, outlook)
InjectorListener.Start()           // :3555/outlook — Outlook add-in shu yerga yuboradi
MainSender.Start()                 // send cycle: Socket.IO ulash ("online"), Log, Error, Email
```

- Server offline bo'lsa `Register`/`FetchPolicy` hech narsa qilmaydi; keshdagi policy ishlatiladi, register esa send
  cycle'da qayta uriniladi. **Policy faqat agent startida** olinadi (servisga 135 yuborilsa agent restart bo'ladi va
  policy qayta olinadi).
- Realda bu yerda yana: update check, USB reconcile, `RunModules` (modul kalitlari), helper, process watcher —
  mockda olib tashlangan. Socket.IO mockda faqat ulanish sifatida bor (buyruqlarsiz). Uni `MainSender` sikli ulaydi:
  [05-server-aloqa.md](05-server-aloqa.md#socketio--dashboarddagi-online).

## To'xtash (`Agent.Stop`)

`MainSender.Stop` → `Socket.Disconnect` (`41` + WS close, dashboard darhol offline) → `InjectorListener.Stop`.
