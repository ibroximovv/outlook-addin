# 5. Server bilan aloqa

Kod: `ClientUtils/ClientUtils/` (`DlpApiClient`, `DlpSocketClient`, `Auth/AgentAuth`, `CertificatePinning`,
`Models`) va `ProFlow/ProFlow/` (`MainSender`, `ServerContract`, `controllers/ServerControl`). Socket.IO faqat ulanish
("online") sifatida bor, buyruqlari yo'q. Pastdagi [Socket.IO](#socketio--dashboarddagi-online) bo'limiga qarang.

## Server tanlash

`ServerControl.LoadServerList` ustuvorligi: **`-ip` argumenti → `dist-debug\srvad.tc` → registry `serverList` →
`AgentInfo.ServerAddressList`** (vergul bilan bir nechta). `GetServerAddress` har birini `:3501` ga TCP probe (2 s)
qiladi, birinchi javob bergani `Configurations.serverAddress` ga yoziladi. Hech biri javob bermasa — oxirgi ma'lum yoki birinchisi.

Server avvalgi startdagidan farq qilsa, `authKey` va `dlpPolicy` keshi tozalanadi (yangi server eski JWT'ni tanimaydi).

## Transport va xavfsizlik

| Port | Protokol | Nima |
|---|---|---|
| 3501 | **HTTPS** | REST API (`https://<host>:3501/api/client/...`) |
| 3503 | **wss** | Socket.IO (`wss://<host>:3503/socket.io/?EIO=4&transport=websocket`) |
| 3504 | HTTP | `GET /health` → `{"status":true,"message":"OK"}` |

**SPKI pinning** (`CertificatePinning.cs`, REST uchun `CreateHandler`, socket uchun `ValidateSocket`). 3501 va 3503
portlarida bitta sertifikat turadi, shuning uchun pin ham bitta. Server sertifikati self-signed (`CN=Datagaze`). CA zanjiri va nom
**tekshirilmaydi**; o'rniga `SHA-256(SubjectPublicKeyInfo)` base64 `AgentInfo.ServerSpkiSha256` ro'yxatida bo'lishi shart.
Ro'yxatda real server (alpha) pin'i. Pin mos kelmasa — ulanish rad etiladi va haqiqiy
pin `Error` jadvaliga yoziladi (sertifikat almashsa yangi pin shu yerdan olinadi).

Pin'ni qo'lda hisoblash:

```
openssl x509 -pubkey -noout -in cert.pem | openssl pkey -pubin -outform DER | openssl dgst -sha256 -binary | base64
```

## Autentifikatsiya (JWT)

```
1. POST /api/client/create   (tokensiz yagona route; v1)
   body: { PCid, OldPCid, PCName, UserName, HostName, sId, Version, Mac, IP, OS, InDomain }
2. javob (deyarli doim HTTP 200 — natija tanada):
   success:true  + data.token                 -> muvaffaqiyat
   success:false + data.token, isLicensed:false -> litsenziyada joy yo'q, token BARIBIR olinadi
   success:false + retryable:true             -> vaqtinchalik (purge), keyingi siklda qayta
   success:true  + errors[], token yo'q        -> validatsiya xatosi (majburiy maydon yetishmaydi)
3. token -> Configurations.authKey
4. Har so'rovda:  Authorization: <xom JWT>        ("Bearer" so'zisiz!)
   Socket.IO'da:  CONNECT paketi 40{"token":"<xom JWT>"}  (URL'da emas)
5. 401 (yoki socket 44 Unauthorized) -> authKey = null -> keyingi send cycle'da qayta register (refresh yo'q)
6. autonomyPeriodInDays (default 7) dan uzoq offline -> authKey tozalanadi
```

JWT (HS256) **24 soat** yashaydi (`exp` = `iat` + 24 soat; claim'lar: `clientId`, `computerId`, `rule`, `agentVersion`,
`pcId`). Agent har startda qayta ro'yxatdan o'tadi va yangi token oladi. Uzoq ishlasa, eskirgan token birinchi
401 dan keyin almashadi.

Muhim: v1 maydonlari **bosh harf bilan** (`PCid`, `UserName`, `HostName`...). Server xodimni `UserName@HostName`
bo'yicha topadi — bu qiymat har startda bir xil bo'lishi kerak. Eski v3 (`/api/v3/...`, kichik harfli maydonlar,
natija HTTP status'da) serverda o'chiq; kod izohlarida "v3 da edi: ..." deb tarixi saqlangan.

## REST endpoint'lar (agent tomonidan)

| Metod | Yo'l | Kim | Izoh |
|---|---|---|---|
| POST | `/api/client/create` | `Agent.Register` | token olish |
| GET | `/api/client/config` | `Agent.FetchPolicy` | policy JSON (xom holda keshlanadi) |
| POST | `/api/client/data/<kanal>` | `MainSender` | JSON: `{"Data":[...]}` yoki multipart |
| POST | `/api/client/data/email` | `InjectorListener` | realtime: `userData` = bitta obyekt |

**JSON kanal** (`PostJsonAsync`): `{"Data":[...]}`, ≤ 8 MiB, 3 urinish (1 s, 2 s; 5xx da 4 s), 401 → `Unauthorized`.
**Multipart kanal**: `userData` (JSON `{"Data":[...]}`), `isBlocked` (`true`/`false`), `files` (har fayl, filename = nom).
Multipart **qayta urinilmaydi** — qatorlar jadvalda qoladi, keyingi siklda yana ketadi.
**Realtime multipart**: `userData` = yozuvning o'zi (konvert farqi bilan server realtime/batch'ni ajratadi).

## Send cycle (`MainSender.cs`) — "avval saqla, keyin yubor"

```
Start: darhol birinchi sikl; keyingisi sikl TUGAGACH + sender.uploadPeriodInMinutes (min 1)
Sikl:
  1. health check -> IsServerHealthy (o'zgarsa log). Offline -> CheckAutonomy, return (hodisalar DB'da qoladi)
  2. authKey yo'q -> Register()
  2a. socket uzilgan -> Socket.ConnectAsync (44 Unauthorized bo'lsa authKey tozalanadi va sikl tugaydi)
  3. har kanal (Channels.All: Log, Error, Email): bitta batch
       JSON: 1000 qator; multipart: sender.uploadItemsCount (default 50)
       multipart'da qatorlar IsBlocked bo'yicha 2 guruhga bo'linadi (isBlocked butun so'rov uchun bitta qiymat)
       har qator: Id/IsRead olib tashlanadi, Files JSON -> fayllar (ExtractFiles),
                  ServerContract.Apply(kanal, qator)
  4. natija:
       200 + success, errors[] bo'sh -> DELETE (Log/Error: IsRead=1), ilova fayllari o'chiriladi
       200 + errors[]   -> "ServerRejected" logi, qatorlar baribir o'chiriladi (real agent kabi)
       boshqa           -> "Yuborilmadi", keyingi siklgacha qoladi
```

Bir vaqtda faqat bitta sikl (`Interlocked`). `TriggerNow()` — keyingi siklni darhol boshlash.

## Socket.IO — dashboard'dagi "online"

Dashboard'ning Controlled employees sahifasidagi online belgisi **Socket.IO ulanishiga** bog'liq. REST so'rovlar faqat
"Last connection" ni yangilaydi. Buni 2026-12-21 da alpha'da tekshirdik: REST ishlab turgan, lekin socket'i yo'q agent
kulrang (offline) ko'rindi. Faqat socket ulanishi ochilganda yashil (online) bo'ldi.

Kod: `ClientUtils/DlpSocketClient.cs` (o'zimiz yozgan minimal klient, NuGet paketsiz), ulash `MainSender` siklida,
uzish `Agent.Stop` da.

```
klient: wss://<host>:3503/socket.io/?EIO=4&transport=websocket   (SPKI pinning)
server -> 0{"sid":..,"pingInterval":25000,"pingTimeout":20000,..}   Engine.IO OPEN
klient -> 40{"token":"<JWT>"}                                       CONNECT + JWT
server -> 40{"sid":".."}                                            qabul -> dashboard'da ONLINE
        | 44{"message":"Unauthorized","data":"{\"content\":\"Invalid token\"}"}   token eskirgan
        | 44{"message":"Unauthorized","data":"{\"content\":\"Please provide a valid token\"}"}   token yo'q
server -> 2   klient -> 3                                           har 25 s ping/pong
server -> 42["event",data]                                          buyruq (mockda faqat logga yoziladi)
klient -> 41 + WS close                                             Agent.Stop -> dashboard'da OFFLINE
```

| Holat | Mock nima qiladi |
|---|---|
| Ulandi | `Socket.IO ulandi: ... — dashboard'da agent online.` (yashil) |
| `44 Unauthorized` | log, `authKey` tozalanadi. Keyingi sikl qayta register qiladi va ulanadi |
| Serverdan 45 s (`pingInterval + pingTimeout`) hech narsa kelmadi yoki server yopdi | `Socket.IO uzildi: ...` (sariq). Keyingi siklda qayta ulanadi, shungacha (default 2 daqiqa) dashboard'da offline |
| Agent to'xtatildi (Ctrl+C) | `41` + WS close, dashboard darhol offline |
| Agent o'ldirildi (servis `KillAgent`) | OS TCP'ni yopadi, server buni darhol sezadi |
| Buyruq (`42[...]`) | `Socket.IO: serverdan '<event>' buyrug'i keldi — mockda ishlanmaydi`. Javob (`cmd_response`) yuborilmaydi |

**Real agentdan farqi:** realda buyruqlar (`polytic`, `cleanAgent`, `cmd`, `getLog`, `remoteAgent`, `getWebcam`,
`UsbDeviceAdd`) `SocketController` da bajariladi va `cmd_response` bilan tasdiqlanadi, trafik `SocketLog` jadvaliga
yoziladi. Mockda bularning hech biri yo'q: ulanish/uzilish oddiy `Log` jadvaliga va konsolga chiqadi.

## `ServerContract.cs` — lokal qator → real server shakli

Lokal jadvallar o'zgarmaydi; real server (AJV JSON schema) kutadigan maydonlar shu yerda qo'shiladi. Qoidalar server
`errors[]` javoblaridan o'rganilgan (har biri yonida qaysi xatodan kelib chiqqani yozilgan):

| Kanal | Qo'shiladigan / o'zgaradigan maydonlar |
|---|---|
| `email` | `DateTime` (`dd-MM-yyyy HH:mm:ss`), `From`, `To` (`"to(..); cc(..); bcc(..)"` satri), `Subject`, `Message`, `Host` (yuboruvchi domeni — taxmin), `Protocol`="smtp", `Files[{OrginalName, Id}]`; eski nomlar o'chiriladi |

Email ilovalari: multipart fayl qismining filename'i = `Files[].Id` (GUID). Server ular orqali bog'laydi. Diskdagi `Path`
serverga **yuborilmaydi**.
