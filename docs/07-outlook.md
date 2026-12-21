# 7. Outlook add-in va InjectorListener

## InjectorListener (`ProFlow/ProFlow/Modules/InjectorListener.cs`)

Agent ichidagi `HttpListener` — `http://localhost:3555/`. Agent ishlab tursa **doim** ishlaydi.
Himoya: statik `Authorization: Bearer proflow-mock-injector-token` (`AgentInfo.InjectorToken`) — sir emas, "eshik kodi".
Har so'rov alohida `Task` da (bitta sekin xat boshqasini to'smasin). Har qanday xato → 500.

Faqat real agentdagi marshrut nomlari ishlatiladi (KNOWLEDGEBASE §4.7: `/system`, `/telegram`, `/whatsapp`, `/outlook`;
mockda Outlook uchun keraklilari):

| Marshrut | Nima |
|---|---|
| `GET /system` | agent sozlamalari: `{"outlook": {"blockMode", "blockIfOffline"}}` — agent xotirasidan (config'dan), backend'ga bormaydi |
| `POST /outlook` | xat → backend → `{block, reason}`. `"queued": true` bo'lsa — add-in agent yo'qligida bloklab navbatga yozgan xat: backend kutilmaydi, `Email` jadvaliga (`IsBlocked=1`, asl `time`), `MainSender.TriggerNow()` → `{queued:true}`. Buzuq JSON → 400 |
| boshqa | 404 |

TAXMIN (mentordan tekshiriladi): real `/system` javobining shakli (unda `outlook.blockMode` bormi), real `/outlook`
ortiqcha maydonlarni (`queued`, `time`, `reason`) e'tiborsiz qoldiradimi, real token qiymati.

### `/outlook` oqimi — qaror doim backend'dan

```
1. attachments[] -> har biri att\<guid> faylga (diskdagi nom GUID; asl nom OrginalName'da)
2. lokal qator: Time, Source="outlook", Sender, Recipients ("to(..); cc(..); bcc(..)"), Subject, Body, Files JSON
2a. IsServerHealthy=false (oxirgi health check) -> backend'ga urinilmaydi, darhol 4b (Outlook 8 s qotib turmasin);
     holat MainSender'ning har siklida qayta tekshiriladi
3. AskBackend (8 s timeout — add-in 10 s kutadi, backend qarori undan oldin yetib borishi kerak):
     MainSender.ExtractFiles + ServerContract.Apply("email")   // send cycle bilan AYNAN bir xil shakl
     POST /api/client/data/email  (REALTIME konvert: userData = bitta obyekt, isBlocked=false)
4a. backend qabul qildi (200, success, errors[] yo'q):
     javobdagi "block" (yoki "isBlocked"), "reason" -> add-in'ga; lokal navbatga YOZILMAYDI, fayllar o'chiriladi
4b. backend yetmadi / timeout / HTTP xato / errors[]:
     qator Email jadvaliga (send cycle keyin yuboradi)
     qaror = policy.outlook.blockIfOffline (default -> ruxsat, fail-open)
```

Real serverda alohida `outlook` moduli yo'q: `DlpRule.Normalize` `webcontrol.SMTP=true` bo'lsa `webcontrol`ning
`blockMode/blockIfOffline` qiymatlaridan `outlook` bo'limini yasaydi (taxmin).

## Outlook add-in (`ProFlowOutlookAddIn/`)

- VSTO, **.NET Framework 4.6.2**, Outlook classic. `dotnet build` / `build.ps1` build qilmaydi — Visual Studio
  (Office/SharePoint workload) kerak. Debug'da F5 Outlook'ni add-in bilan ochadi.
- `ThisAddIn_Startup` → `Application.ItemSend += Application_ItemSend`; heartbeat timer darhol va har 30 s da fonda
  `FetchPolicy` qiladi (`outlook.blockMode` `%LOCALAPPDATA%\ProFlowOutlook\policy.json` ga keshlanadi) —
  agent Outlook'dan keyin yonsa ham, 30 s ichida kesh yangilanadi va navbat yuboriladi.
- Ikki bayroq, ikki aloqa: `blockMode` — add-in ↔ agent (agent yo'q bo'lsa keshdagi shu qiymat bo'yicha blok);
  `blockIfOffline` — agent ↔ backend (faqat agent o'qiydi, add-in e'tiborsiz qoldiradi).
- Windows yopiq localhost portini darhol rad etmaydi (~2 s qayta urinadi, `localhost` da ~4 s: avval `::1`), shuning
  uchun 2 s lik `FetchPolicy` uchun 3555 yopiqligi `Timeout` bo'lib ko'rinadi — javob kelmaganning har qanday turi "agent yo'q".
  Agent HTTP xato status bilan javob bersa (masalan noto'g'ri token → 401) — "agent tirik".
  `/system` javobida `outlook.blockMode` (bool) bo'lmasa — keshga yozilmaydi (eski to'g'ri kesh saqlanadi).
- `ItemSend`:
  1. Agent tirikmi: `FetchPolicy()` (2 s, `true` — tirik). Tirik bo'lsa — **har xat** `/outlook` ga (2–5-qadamlar),
     `blockMode=false` bo'lsa ham (qarorni agent/server beradi, server xatni yozib boradi — real add-in kabi).
  2. Yuboruvchi: `GetSender` — SMTP manzil → hisob nomi → MAPI → bor narsa (ichki `outlook_...@outlook.com` qabul qilinmaydi).
  3. Qabul qiluvchilar **tekshirilmaydi**: `recipient.Address` (bo'lmasa `Name`) olinadi, `recipient.Type` bo'yicha
     ajratiladi va bitta satrga yig'iladi: `to(a; b); cc(c); bcc()`. Haqiqiy hisob tekshiruvi faqat From uchun.
     Email tekshiruvi (`IsEmail`): bitta `@`, bo'shliq yo'q; local qism 1..64, `.` bilan boshlanmaydi/tugamaydi, `..` yo'q;
     domen kamida 2 bo'lak, har bo'lak 1..63 harf/raqam/`-`; TLD ≥ 2 belgi va faqat raqam emas.
  4. Ilovalar: `SaveAsFile` → vaqtinchalik fayl → baytlar → base64 → fayl darhol o'chiriladi. `olOLE` tashlanadi,
     bitta ilova o'qilmasa qolganlari bilan davom etiladi.
  5. `AskAgent`: sinxron `HttpWebRequest` (`HttpClient` + `.Result` UI oqimida **deadlock** beradi), 10 s timeout.
     `block=true` → `Cancel = true` + inglizcha oyna ("Your message was not sent. Reason: ..."). Timeout yoki HTTP xato →
     **fail-open** (agent xatni olgan bo'lishi mumkin; shuningdek `ItemSend` dan exception chiqsa Outlook add-in'ni o'chiradi).
  6. Agent yo'q (3555 javob bermadi yoki `ConnectFailure`): keshdagi `blockMode=true` → **blok**: xat
     `%LOCALAPPDATA%\ProFlowOutlook\queue\<vaqt>_<guid>.json` ga yoziladi (`queued: true`, asl `time`, `reason`),
     `Cancel = true`. `false` yoki kesh yo'q → xat ketadi.
- Navbat (`FlushQueue`): agent har qanday HTTP javob bergan zahoti (startup, heartbeat yoki ItemSend) fonda ishga tushadi,
  `ItemSend` kutmaydi. Fayllar eskisidan boshlab `POST /outlook` ga o'zgarishsiz ketadi, agentning qarori e'tiborsiz:
  200 → o'chiriladi, 400 → `.bad` ga o'giriladi, boshqa xato → to'xtaydi (keyingi safar shu fayldan davom).
  Bir vaqtda faqat bitta flush.
- Foydalanuvchining hisoblari SMTP (Exchange emas). Real add-in .NET Framework 4.8 da.

So'rov/javob kontrakti:

```
POST http://localhost:3555/outlook
Authorization: Bearer proflow-mock-injector-token
{ "sender", "recipients":"to(a; b); cc(c); bcc()", "subject", "body", "attachments":[{"name","contentBase64"}] }
-> { "block": bool, "reason": string }

navbatdagi xat: yuqoridagi + "queued": true, "time": "yyyy-MM-dd HH:mm:ss", "reason"  -> { "queued": true }

GET http://localhost:3555/system
-> { "outlook": { "blockMode": bool, "blockIfOffline": bool } }
```
