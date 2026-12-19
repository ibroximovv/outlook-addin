# 1. Arxitektura

Loyiha faqat **Outlook (classic) xatlarini DLP nazoratidan o'tkazish** yo'lini saqlaydi. USB, fayl nusxalash, web,
print, clipboard, helper, simulyator va Socket.IO olib tashlangan.

## Jarayonlar

```
┌──────────────────┐  named pipe "ProFlowMock.SvcCommands" (128..136)
│  ProFlowSvc.exe  │  (yoki servis rejimida: sc control ProFlowSvc <kod>)
│  supervisor      │
└────────┬─────────┘
         │ Process.Start  -isLogon start [-ip X]
         │ chiqsa -> 1 s dan keyin qayta
         ▼
┌──────────────────┐   HTTP localhost:3555/outlook (Bearer token)   ┌──────────────────────┐
│   ProFlow.exe    │◄───────────────────────────────────────────────│ Outlook add-in       │
│   asosiy agent   │──── { block, reason } ────────────────────────►│ ThisAddIn.ItemSend   │
└────────┬─────────┘                                                 └──────────────────────┘
         │ HTTPS :3501 (REST) / HTTP :3504 (health)
         ▼
   Server (alpha, 87.192.248.251)
```

| Jarayon | Loyiha | Real ekvivalent | Asosiy fayl |
|---|---|---|---|
| Supervisor | `ProFlowSvc` | Windows servis (LocalSystem) | `ProFlowSvc/ProFlowSvc/Program.cs` |
| Agent | `ProFlow` | WinExe (LocalSystem) | `ProFlow/ProFlow/Program.cs`, `Agent.cs` |
| Outlook add-in | `ProFlowOutlookAddIn` | Xuddi shunday VSTO add-in | `ThisAddIn.cs` |

## Umumiy kutubxonalar

- **CommonUtils** — `AgentInfo` (konstantalar, statik token), `DataPaths` (yo'llar), `DB` + `DbSchema` + `Channels`,
  `DlpRule` (policy: `sender`, `outlook`), `AgentConfiguration` / `DlpRegistry`, `UserSession`, `EventLogSink`,
  `SharedServices/HostService` (servis buyruqlari).
- **ClientUtils** — server bilan aloqa: `DlpApiClient`, `Auth/AgentAuth`, `CertificatePinning`, `HttpLoggingHandler`, `Models`.

## Aloqa nuqtalari

| Nom | Turi | Kim → kim | Qayerda belgilangan |
|---|---|---|---|
| `http://localhost:3555/outlook` | HTTP, `Bearer proflow-mock-injector-token` | add-in → agent | `InjectorListener`, `AgentInfo.InjectorToken` |
| `:3501` | HTTPS REST (SPKI pinning) | agent → server | `DlpApiClient` |
| `:3504` | HTTP `/health` | agent → server | `DlpApiClient.HealthCheckAsync` |
| `ProFlowMock.SvcCommands` | named pipe, bir qator = buyruq kodi | konsol → servis | `AgentInfo.ServiceCommandPipe`, `HostService` |

## Ma'lumot papkalari

| Yo'l | Nima |
|---|---|
| `%APPDATA%\ProFlowMock\Public Cache\6CE6C512…\MainFolder\core.dll` | Agent SQLite DB (`.dll` — realdagi kamuflyaj; papka = SHA-1("Files")) |
| `…\MainFolder\att\` | Xat ilovalari (`<guid>` nomi bilan) — server qabul qilgach o'chiriladi |
| `%APPDATA%\ProFlowMock\Temp\Datagaze\<Y>\<M>\<D>\` | Zaxira matnli loglar (DB ishlamasa; `http.log`) |
| `HKCU\Software\ProFlowMock\DLP` | `InstallationId`, `serverList` (servis rejimida `HKLM`) |
| `dist-debug\srvad.tc` | (ixtiyoriy) server ro'yxati fayli |

## Xatning to'liq yo'li

1. Foydalanuvchi Outlook'da "Yuborish" ni bosadi → `ThisAddIn.Application_ItemSend`.
2. Add-in yuboruvchi, To/Cc/Bcc, mavzu, matn va ilovalarni (base64) yig'adi → `POST localhost:3555/outlook`.
3. `InjectorListener.HandleOutlook`: ilovalar `att\<guid>` ga yoziladi, xat **darhol** backend'ga
   `POST /api/client/data/email` (multipart, realtime konvert) bilan yuboriladi.
4. Backend javobidagi `block` add-in'ga qaytadi; `block=true` → `Cancel = true` va ogohlantirish oynasi.
5. Backend yetib bo'lmasa: xat lokal `Email` jadvaliga yoziladi, qaror `outlook.blockIfOffline` bo'yicha;
   keyingi send cycle uni `POST /api/client/data/email` bilan yuboradi.
6. Agent javob bermasa (o'chiq, timeout, 500) — add-in **fail-open**: xat ketadi.
