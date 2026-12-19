# 7. Outlook add-in va InjectorListener

## InjectorListener (`ProFlow/ProFlow/Modules/InjectorListener.cs`)

Agent ichidagi `HttpListener` — `http://localhost:3555/`. Agent ishlab tursa **doim** ishlaydi.
Himoya: statik `Authorization: Bearer proflow-mock-injector-token` (`AgentInfo.InjectorToken`) — sir emas, "eshik kodi".
Har so'rov alohida `Task` da (bitta sekin xat boshqasini to'smasin). Har qanday xato → 500.

| Marshrut | Nima |
|---|---|
| `POST /outlook` | xat → backend → `{block, reason}` |
| `GET /outlook/policy` | `{blockMode, blockIfOffline}` — agent xotirasidan (backend'ga bormaydi) |
| `POST /outlook/queued` | add-in agent yo'qligida bloklab navbatga yozgan xat → `Email` jadvali (`IsBlocked=1`, asl `time`), `MainSender.TriggerNow()` → `{queued:true}`; buzuq JSON → 400 |
| boshqa | 404 |

Real agentda `/system`, `/telegram`, `/whatsapp` va WebSocket qismi ham bor — mockda yo'q.

### `/outlook` oqimi — qaror doim backend'dan

```
1. attachments[] -> har biri att\<guid> faylga (diskdagi nom GUID; asl nom OrginalName'da)
2. lokal qator: Time, Source="outlook", Sender, Recipients ("to(..); cc(..); bcc(..)"), Subject, Body, Files JSON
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
- `ThisAddIn_Startup` → `Application.ItemSend += Application_ItemSend`; fonda `FetchPolicy` (javob
  `%LOCALAPPDATA%\ProFlowOutlook\policy.json` ga keshlanadi); 30 s lik timer navbatni tekshiradi (`FlushQueue`).
- `ItemSend`:
  1. Policy: jonli `GET /outlook/policy` (2 s), bo'lmasa keshdan. `blockMode=false` yoki kesh yo'q → xat darhol ketadi.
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
  6. Agent yo'q (3555 yopiq: policy javob bermadi yoki `ConnectFailure`) + `blockMode=true` → **blok**: xat
     `%LOCALAPPDATA%\ProFlowOutlook\queue\<vaqt>_<guid>.json` ga yoziladi, `Cancel = true`.
- Navbat (`FlushQueue`): agent javob bergan zahoti (`FetchPolicy` muvaffaqiyatli) yoki timer'da fonda ishga tushadi,
  `ItemSend` kutmaydi. Fayllar eskisidan boshlab `POST /outlook/queued` ga o'zgarishsiz ketadi: 200 → o'chiriladi,
  400 → `.bad` ga o'giriladi, boshqa xato → to'xtaydi (keyingi safar shu fayldan davom). Bir vaqtda faqat bitta flush.
- Foydalanuvchining hisoblari SMTP (Exchange emas). Real add-in .NET Framework 4.8 da.

So'rov/javob kontrakti:

```
POST http://localhost:3555/outlook
Authorization: Bearer proflow-mock-injector-token
{ "sender", "recipients":"to(a; b); cc(c); bcc()", "subject", "body", "attachments":[{"name","contentBase64"}] }
-> { "block": bool, "reason": string }
```
