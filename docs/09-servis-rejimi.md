# 9. Servis rejimi: ProFlowSvc — haqiqiy Windows servis

Bu hujjatda uch narsa bor:
1. **Nima o'zgardi va nega** — kod bo'yicha tushuntirish (§1–§3).
2. **Qayerda nima chiqadi** — loglar, DB, registry, Event Viewer, ikki rejim uchun (§4).
3. **Sinov qo'llanmasi** — Windows Server'da qaysi buyruqni bersangiz nima chiqishi kerak, noto'g'ri bo'lsa nima qilish (§5–§6).

Real agent qanday ishlashi: KNOWLEDGEBASE §2 (servis, agent; mockda helper yo'q), §6 (DB foydalanuvchi profilida).

---

## 1. Katta rasm

### Oldin (faqat konsol)

```
Siz (session 1)
 └─ ProFlowSvc.exe (konsol, Ctrl+C)
     └─ ProFlow.exe (siz nomingizdan)
 Hammasi: %APPDATA% (sizniki), HKCU (sizniki)
```

### Endi (servis rejimi — real agent kabi)

```
Session 0 (servislar, ko'rinmas)                    Session N (kirgan foydalanuvchi, masalan RDP)
──────────────────────────────────                  ────────────────────────────────────────────
ProFlowSvc.exe  (servis, LocalSystem)
 │  SCM: Start/Stop/Shutdown, 128..136, logon/unlock
 └─ ProFlow.exe (agent, LocalSystem) ◄── HTTP localhost:3555/outlook ── Outlook add-in (foydalanuvchi)
     │

Ma'lumotlar: KIRGAN FOYDALANUVCHINING %APPDATA%\ProFlowMock\...   (agent SYSTEM bo'lsa ham)
Registry:    HKLM\Software\ProFlowMock\DLP
Matnli log:  %ProgramData%\ProFlowMock\Temp\Datagaze\<Y>\<M>\<D>\
```

Konsol rejimi **saqlangan**: `ProFlowSvc.exe` ni o'zingiz ishga tushirsangiz, hammasi avvalgidek ishlaydi.

### Rejim qanday aniqlanadi

| Qayerda | Belgi | Nega |
|---|---|---|
| `ProFlowSvc` `Main` | `Environment.UserInteractive \|\| --console` → konsol, aks holda `ServiceBase.Run` | Servis session 0 da, ko'rinadigan ish stoli yo'q → `UserInteractive = false` |
| Hamma boshqa joyda | `UserSession.IsSystem` (jarayon SYSTEM'mi) | Servis rejimida svc ham, u ishga tushirgan agent ham SYSTEM. Outlook esa hech qachon SYSTEM emas |

---

## 2. Fayllar bo'yicha o'zgarishlar

| # | Fayl | Nima qo'shildi | Nega |
|---|---|---|---|
| 1 | `ProFlowSvc/ProFlowSvc.csproj` | `System.ServiceProcess.ServiceController` paketi | .NET 10 da `ServiceBase` alohida paketda |
| 1 | `ProFlowSvc/Program.cs` | `Main` → `RunConsole` / `ServiceBase.Run`; umumiy yadro `StartSupervisor` / `StopSupervisor`; explorer kutish fon `Task`ga | `OnStart` ~30 s ichida qaytishi shart (aks holda xato 1053) |
| 2 | `ProFlowSvc/SupervisorService.cs` (yangi) | `ServiceBase`: `OnStart`, `OnStop`, `OnShutdown` | Real `Service1.cs` |
| 2 | `CommonUtils/AgentInfo.cs` | `ServiceName = "ProFlowSvc"` | svc, agent va installer bitta nomni ishlatadi |
| 4 | `SupervisorService.OnCustomCommand` + `CommonUtils/SharedServices/HostService.cs` | Agent avval `ServiceController.ExecuteCommand(int)` (SCM), bo'lmasa named pipe | Real yo'l; pipe faqat konsol rejimi uchun |
| 4 | `CommonUtils/CommonUtils.csproj` | Xuddi shu paket | `HostService` CommonUtils'da |
| 5 | `SupervisorService.OnSessionChange` + `Program.OnSessionEvent` | Logon → agent `-isLogon LOGON`, Unlock → `UNLOCK`, Logoff → 5 s kutib `start` | Real: sessiya hodisalari agentga uzatiladi |
| 6 | `CommonUtils/UserSession.cs` (yangi) | Kirgan foydalanuvchini topish (`WTSQueryUserToken`), uning `%APPDATA%`, nomi, SID'i | Bitta joyda barcha Win32 chaqiruvlar |
| 6 | `CommonUtils/DataPaths.cs` | `BaseRoot` = kirgan foydalanuvchi `%APPDATA%`; `ProgramDataRoot`; `AllProfileBaseRoots`; SYSTEM loglari → ProgramData | Agent SYSTEM bo'lsa ham DB foydalanuvchi profilida (real §6) |
| 7 | `CommonUtils/Configurations.cs` (`DlpRegistry`) | SYSTEM → HKLM, aks holda HKCU | SYSTEM'ning HKCU'si hech kimga ko'rinmaydi; installer HKLM'ga yozadi |
| — | `ProFlow/Agent.cs` | Register'da `UserName`, `SId`, domen — `UserSession.Current`'dan | Aks holda serverga "SYSTEM" ketardi va yangi xodim yaratilardi |
| — | `ProFlowSvc/Program.cs` `CleanAllData` | Har bir profilning `...\ProFlowMock\Public Cache` | Real: har bir profil |

---

## 3. Asosiy tushunchalar (qisqa)

**SCM va `ServiceBase.Run`.** SCM exe'ni ishga tushiradi va `ServiceBase.Run` chaqirilishini kutadi. `Run` exe'ni SCM'ga ulaydi va servis to'xtaguncha bloklanadi. SCM buyruqlari `On...` metodlariga keladi. Bu metodlar SCM thread'ida ishlaydi va **tez qaytishi kerak**. Shuning uchun `OnCustomCommand` va `OnSessionChange` ishni `Task.Run` bilan fonga beradi.

**Argumentlar ikki xil.**
- `binPath` dagi argumentlar (`-ip ...`) `Main(args)` ga keladi. WiX `ServiceInstall Arguments` ham shu.
- `sc start ProFlowSvc x` dagi argumentlar `OnStart(args)` ga keladi. Biz ularni ishlatmaymiz.

**Custom command 128..255.** 1..127 tizimga band. `ExecuteCommand` javob qaytarmaydi ("fire-and-forget"). Kim yubora olishini servis ACL'i belgilaydi: default bo'yicha SYSTEM va Administrators.

**Session 0 izolyatsiyasi.** Servislar session 0 da ishlaydi va foydalanuvchi ekranini ko'rmaydi. Shuning uchun agent oynasi ko'rinmaydi, lekin uning ma'lumotlari `WTSQueryUserToken` orqali topilgan kirgan foydalanuvchi profilida turadi. (Realda helper `CreateProcessAsUser` bilan foydalanuvchi ekraniga chiqariladi — mockda helper yo'q.)

**Qaysi sessiya.** Avval konsol sessiyasi (monitor). Unda hech kim kirmagan bo'lsa (masalan, Windows Server'ga RDP orqali kirilgan), `explorer.exe` ishlayotgan birinchi foydalanuvchi sessiyasi tanlanadi.

---

## 4. Qayerda nima chiqadi

| Nima | Konsol rejimi | Servis rejimi |
|---|---|---|
| **Svc logi** (`log.log`, `error.log`) | `%APPDATA%\ProFlowMock\Temp\Datagaze\<Y>\<M>\<D>\` + konsol oynasi | `C:\ProgramData\ProFlowMock\Temp\Datagaze\<Y>\<M>\<D>\` (konsol yo'q) |
| **Agent logi** | Konsol oynasi + DB `Log`/`Error` jadvallari | DB `Log`/`Error` (oyna session 0 da, ko'rinmaydi). DB ishlamasa `ProgramData\...\agent.log` |
| **HTTP logi** (`http.log`) | `%APPDATA%\...\Temp\Datagaze\...` | `C:\ProgramData\ProFlowMock\Temp\Datagaze\...` |
| **DB** `core.dll` | `%APPDATA%\ProFlowMock\Public Cache\6CE6...\MainFolder\` | **Kirgan foydalanuvchining** `C:\Users\<user>\AppData\Roaming\ProFlowMock\Public Cache\6CE6...\MainFolder\` |
| **Xat ilovalari** (`att\`) | `...\MainFolder\att\` | xuddi shu (foydalanuvchi profili) |
| **Registry** | `HKCU\Software\ProFlowMock\DLP` | `HKLM\Software\ProFlowMock\DLP` |
| **Event Viewer** → Windows Logs → Application | source `ProFlowMock` (agent xatolari va server aloqasi; source ro'yxatdan o'tgan bo'lsa) | + source `ProFlowSvc`: "service started/stopped successfully" (`ServiceBase.AutoLog`) |
| **Agent oynasi** | Ko'rinadi | **Ko'rinmaydi** (session 0) — bu normal |

> **Diqqat: yangi InstallationId.** Servis rejimida agent `InstallationId` ni HKLM'dan o'qiydi. U yerda hali qiymat yo'q, shuning uchun yangisi yaratiladi va server buni **yangi qurilma** deb ko'radi. Eski id'ni saqlab qolish kerak bo'lsa, servisni birinchi marta ishga tushirishdan oldin uni HKCU'dan HKLM'ga ko'chiring (admin PowerShell, siz kirgan akkauntdan):
>
> ```powershell
> New-Item HKLM:\Software\ProFlowMock\DLP -Force | Out-Null
> Set-ItemProperty HKLM:\Software\ProFlowMock\DLP InstallationId (Get-ItemProperty HKCU:\Software\ProFlowMock\DLP).InstallationId
> ```

Svc logini kuzatish uchun yordamchi buyruq. Ochiq qoldiring, yangi qatorlar o'zi chiqib turadi:

```powershell
$d = Get-Date; Get-Content "C:\ProgramData\ProFlowMock\Temp\Datagaze\$($d.Year)\$($d.Month)\$($d.Day)\log.log" -Tail 30 -Wait
```

Jarayonlar, ularning sessiyasi va egasi:

```powershell
Get-CimInstance Win32_Process -Filter "Name like 'ProFlow%'" | ForEach-Object { [pscustomobject]@{ Name = $_.Name; PID = $_.ProcessId; Session = $_.SessionId; User = (Invoke-CimMethod -InputObject $_ -MethodName GetOwner).User } } | Format-Table
```

Agentning DB logini Event Viewer'da ko'rish uchun source'ni bir marta ro'yxatdan o'tkazing (admin). Keyin agentni qayta ishga tushiring:

```powershell
New-EventLog -LogName Application -Source ProFlowMock
```

---

## 5. Sinov qo'llanmasi (Windows Server)

Hamma buyruqlar **admin PowerShell**'da (Run as administrator). Aks hol alohida aytilgan. PowerShell'da `sc` bu `Set-Content` taxallusi — **doim `sc.exe` deb yozing**.

> **Serverga o'rnatib bo'lmasa — o'z kompyuteringizda sinash.** Servisni o'z Windows kompyuteringizga o'rnatsangiz ham
> sinovlar bir xil. Faqat quyidagilar farq qiladi:
> - Ko'chirish (5.0) shart emas: `binPath` to'g'ridan-to'g'ri `C:\Dev\ProFlowMock\dist-debug\ProFlowSvc.exe` ga ishora qiladi.
> - Backend sifatida alpha serverga ulanish uchun: `-ip` bermang (default alpha).
> - Servis ishlab turganda **konsol rejimidagi agentni ishga tushirmang**: ikkala agent bitta DB'ga yozadi. Mutex `Local\`, ya'ni har bir sessiyaga alohida, shuning uchun ikkinchi agentni to'xtatmaydi.
> - Build'dan oldin `sc.exe stop ProFlowSvc` qiling, chunki servis ishlab tursa `dist-debug\*.exe` qulflanadi.

### 5.0 Tayyorgarlik

**Kompyuteringizda.** Agent va servisni to'xtating, keyin build qiling:

```powershell
powershell -ExecutionPolicy Bypass -File C:\Dev\ProFlowMock\build.ps1
```

**Serverga ko'chirish.** `C:\Dev\ProFlowMock\dist-debug\` ning **butun ichini** serverdagi `C:\ProFlowMock\` ga ko'chiring. Papka nomida bo'sh joy bo'lmasin.

**Serverda runtime.** Ro'yxatda `Microsoft.WindowsDesktop.App 10.0.x` bo'lishi shart. Yo'q bo'lsa ".NET 10 Desktop Runtime x64" ni o'rnating:

```powershell
dotnet --list-runtimes
```

**Eski 3-qadam qoldiqlari** (bo'lsa). Avvalgi sinovda agent SYSTEM profiliga yozgan papkani o'chirib tashlash mumkin. U endi ishlatilmaydi:

```powershell
Remove-Item "C:\Windows\System32\config\systemprofile\AppData\Roaming\ProFlowMock" -Recurse -Force -ErrorAction SilentlyContinue
```

**Eski servis** bo'lsa, avval o'chiring:

```powershell
sc.exe stop ProFlowSvc
```

```powershell
sc.exe delete ProFlowSvc
```

### T1. Servisni yaratish

```powershell
sc.exe create ProFlowSvc binPath= "C:\ProFlowMock\ProFlowSvc.exe -ip 87.192.248.251" start= demand obj= LocalSystem DisplayName= "ProFlow DLP Service (mock)"
```

Kutiladigan natija: `[SC] CreateService SUCCESS`.

Tekshirish:

```powershell
sc.exe qc ProFlowSvc
```

Bu buyruq quyidagilarni ko'rsatishi kerak: `START_TYPE: 3 DEMAND_START`, `BINARY_PATH_NAME: C:\ProFlowMock\ProFlowSvc.exe -ip 87.192.248.251`, `SERVICE_START_NAME: LocalSystem`.

> `=` dan keyin **bo'sh joy shart** (`binPath= "..."`). Bo'sh joy bo'lmasa, sc "USAGE" matnini chiqaradi.

### T2. Ishga tushirish va jarayonlar

```powershell
sc.exe start ProFlowSvc
```

Kutiladigan natija: `STATE: 2 START_PENDING`, bir necha soniyadan keyin esa `sc.exe query ProFlowSvc` → `STATE: 4 RUNNING`.

Svc logida (`C:\ProgramData\ProFlowMock\Temp\Datagaze\...\log.log`):

```
2026-12-16 15:40:01 ProFlowSvc ishga tushdi (servis rejimi, SYSTEM). Agent yo'li: C:\ProFlowMock\ProFlow.exe
2026-12-16 15:40:01 Agent ishga tushirildi (pid 4312) -isLogon start -ip 87.192.248.251
```

Jarayonlar jadvali (§4 dagi `Get-CimInstance` buyrug'i):

| Name | Session | User |
|---|---|---|
| ProFlowSvc.exe | 0 | SYSTEM |
| ProFlow.exe | 0 | SYSTEM |

Qo'shimcha belgilar:
- Event Viewer → Application, source `ProFlowSvc`: "The service started successfully" yozuvi bor.

### T3. Ma'lumotlar foydalanuvchi profilida

Bu buyruqni **oddiy** (admin bo'lmagan ham bo'ladi) PowerShell'da, kirgan akkauntingizdan bering:

```powershell
Get-ChildItem "$env:APPDATA\ProFlowMock\Public Cache\6CE6C512EA433A7FC5C8841628E7696CD0FF7F2B\MainFolder"
```

Kutiladigan natija: `core.dll`, `core.dll-wal`, `core.dll-shm` (va `att`). Bular agent (SYSTEM) yaratgan fayllar, lekin **sizning** profilingizda turadi.

Bu yerda **hech narsa bo'lmasligi** kerak (False):

```powershell
Test-Path "C:\Windows\System32\config\systemprofile\AppData\Roaming\ProFlowMock\Public Cache"
```

Registry:

```powershell
Get-ItemProperty HKLM:\Software\ProFlowMock\DLP
```

Natijada `InstallationId` ko'rinadi.

### T4. "O'chmaslik" — agent o'ldirilsa qayta tushadi

```powershell
Stop-Process -Name ProFlow -Force; Start-Sleep 3; Get-Process ProFlow | Select-Object Id
```

Kutiladigan natija: **yangi** PID. Svc logida:

```
Agent chiqdi (exit code -1).
Agent ishga tushirildi (pid 5120) -isLogon start -ip 87.192.248.251
```

### T5. Custom command'lar (128..136) — `OnCustomCommand`

`sc.exe control` SCM orqali xuddi agentning `ServiceController.ExecuteCommand` qiladigan ishini qiladi.

| Buyruq | Svc logida kutiladigan natija | Xavf |
|---|---|---|
| `sc.exe control ProFlowSvc 130` | `Buyruq keldi: 130 RestartAgent` → `O'ldirildi: ProFlow (pid …)` → `Agent chiqdi` → `Agent ishga tushirildi (pid yangi)` | yo'q |
| `sc.exe control ProFlowSvc 135` | `Buyruq keldi: 135 PoliticsChanged` → xuddi 130 kabi | yo'q |
| `sc.exe control ProFlowSvc 133` | `Buyruq keldi: 133 TurnOfComputer` → `Real: shutdown /s /t 0. MOCK: kompyuter O'CHIRILMAYDI.` | yo'q, faqat log |
| `sc.exe control ProFlowSvc 134` | `... MOCK: kompyuter QAYTA YUKLANMAYDI.` | yo'q, faqat log |
| `sc.exe control ProFlowSvc 128` | `Buyruq keldi: 128 StopAgent` → agent o'ldiriladi, **qayta tushmaydi** | `Get-Process ProFlow` bo'sh chiqadi |
| `sc.exe control ProFlowSvc 129` | `Buyruq keldi: 129 StartAgent` → agent yana ishga tushadi | 128 dan keyin shu bilan qaytaring |
| `sc.exe control ProFlowSvc 131` | `CleanAllData` → `O'chirildi: C:\Users\<user>\AppData\Roaming\ProFlowMock\Public Cache` → agent qayta tushadi | **Lokal DB o'chadi** (yuborilmagan qatorlar ham) |

`sc.exe control` ning o'zi chiqaradigan natija: `STATE: 4 RUNNING`.

### T6. Outlook → agent

Outlook (classic) ni **oddiy foydalanuvchi sifatida** oching (add-in o'rnatilgan bo'lsin) va xat yuboring.

Kutiladigan natija: DB `Log` jadvalida `outlook: "<mavzu>" -> <kimga> : ruxsat|BLOK (backend: ...)` qatori.
Agent session 0 da bo'lsa ham `localhost:3555` foydalanuvchi sessiyasidan ochiq (HTTP listener sessiyaga bog'liq emas).

### T7. Sessiya hodisalari — `OnSessionChange`

| Harakat | Svc logida kutiladigan natija |
|---|---|
| **Win+L** (lock) | `Sessiya hodisasi: SessionLock (session 2)` — faqat log |
| Qayta kirish (unlock) | `Sessiya hodisasi: SessionUnlock (session 2)` → `O'ldirildi: ProFlow …` → `Agent ishga tushirildi (pid …) -isLogon UNLOCK -ip …` |
| RDP oynasini yopish (disconnect) | `Sessiya hodisasi: RemoteDisconnect (session 2)` — faqat log |
| RDP qayta ulanish | `RemoteConnect`; agar ekran qulflangan bo'lsa, keyin `SessionUnlock` → agent `-isLogon UNLOCK` |
| **Sign out** (logoff) | `SessionLogoff` → agent o'ldiriladi → 5 s → `Foydalanuvchi sessiyasi yo'q … kutilmoqda...` (har 3 s da) |
| Keyin qayta kirish (logon) | `SessionLogon` → `Agent ishga tushirildi (pid …) -isLogon LOGON …` |

Agentning DB `Log` jadvalining birinchi qatorida sabab ko'rinadi: `===== ProFlow … start (isLogon=UNLOCK, pid=…) =====`.

### T8. Avtomatik start va reboot

```powershell
sc.exe config ProFlowSvc start= auto
```

Kutiladigan natija: `[SC] ChangeServiceConfig SUCCESS`.

Serverni qayta yuklang va **1–2 daqiqa kirmay turing**, keyin kiring. Svc logida:

```
ProFlowSvc ishga tushdi (servis rejimi, SYSTEM). ...
Foydalanuvchi sessiyasi yo'q (explorer.exe / token) — kutilmoqda...
Foydalanuvchi sessiyasi yo'q (explorer.exe / token) — kutilmoqda...
...
Sessiya hodisasi: SessionLogon (session 2)
Agent ishga tushirildi (pid …) -isLogon LOGON -ip …
```

Kirishdan oldin servis ishlaydi, lekin agent kutadi. Real agentdagi "explorer.exe paydo bo'lgach" xatti-harakati shu.

### T9. To'xtatish

```powershell
sc.exe stop ProFlowSvc
```

Kutiladigan natija: `STATE: 3 STOP_PENDING`, keyin `sc.exe query ProFlowSvc` → `STATE: 1 STOPPED`.

Svc logida:

```
O'ldirildi: ProFlow (pid …)
Supervisor to'xtadi.
```

Bu buyruq hech narsa chiqarmasligi kerak:

```powershell
Get-Process ProFlow* -ErrorAction SilentlyContinue
```

Event Viewer'da: "The service stopped successfully".

### T10. O'chirish

```powershell
sc.exe delete ProFlowSvc
```

Kutiladigan natija: `[SC] DeleteService SUCCESS`. Services oynasi (`services.msc`) ochiq bo'lsa, servis "marked for deletion" holatida qoladi. Oynani yoping.

### T11. Konsol rejimi buzilmaganini tekshirish (o'z kompyuteringizda)

```powershell
C:\Dev\ProFlowMock\dist-debug\ProFlowSvc.exe
```

Konsolda:
- `ProFlowSvc ishga tushdi (konsol rejimi). Agent yo'li: ...`
- `Agent ishga tushirildi ... -isLogon start`

Agent oynasi sizning ekraningizda ochiladi. Registry `HKCU`, loglar `%APPDATA%\ProFlowMock\Temp\...`. Ctrl+C bosilganda hammasi to'xtaydi.

---

## 6. Xatolar va sabablari

| Ko'rinish | Sabab | Nima qilish |
|---|---|---|
| `[SC] OpenSCManager FAILED 5: Access is denied` | PowerShell admin emas | "Run as administrator" |
| `[SC] CreateService FAILED 1073` | Servis allaqachon bor | `sc.exe delete ProFlowSvc`, keyin qayta yarating |
| `[SC] ... FAILED 1060` | Servis yo'q (nom xato yoki o'chirilgan) | `sc.exe query ProFlowSvc` |
| `[SC] ... FAILED 1072` | "Marked for deletion" | `services.msc` / Event Viewer'ni yoping yoki reboot |
| `StartService FAILED 1053` (did not respond in a timely fashion) | .NET 10 runtime yo'q, exe yo'li xato yoki `OnStart` sekin | `dotnet --list-runtimes`; Event Viewer → Application → ".NET Runtime" xatosi |
| Exe'ni qo'lda ishga tushirganda `1063` | `ServiceBase.Run` SCM'siz chaqirilgan (masalan, `UserInteractive` false bo'lgan muhitda) | `--console` argumentini bering |
| `sc.exe control ... 130` → `FAILED 1062` (service has not been started) | Servis Running emas | `sc.exe start ProFlowSvc` |
| Svc logida faqat `... kutilmoqda...` takrorlanadi | Hech kim kirmagan yoki sessiyadan token olinmayapti | Serverga kiring (konsol yoki RDP) |
| Serverda yangi xodim yoki qurilma paydo bo'ldi | Servis rejimida yangi `InstallationId` (HKLM) | §4 dagi eslatma: id'ni HKCU'dan HKLM'ga ko'chiring |
| Svc logi yo'q | Loglar endi ProgramData'da | `C:\ProgramData\ProFlowMock\Temp\Datagaze\...` (systemprofile'da emas) |

---

## 7. Installer (WiX) uchun

`sc.exe create` dagi har bir parametr WiX'dagi bitta atributga to'g'ri keladi:

| sc.exe | WiX `ServiceInstall` / `ServiceControl` |
|---|---|
| `ProFlowSvc` | `Name="ProFlowSvc"` (`AgentInfo.ServiceName` bilan bir xil) |
| `DisplayName=` | `DisplayName="ProFlow DLP Service (mock)"` |
| `binPath= "...ProFlowSvc.exe -ip X"` | `ServiceInstall` `ProFlowSvc.exe` `File` komponentida, `Arguments="-ip [SERVERIP]"` |
| `obj= LocalSystem` | `Account="LocalSystem"` |
| `start= auto` | `Start="auto"`, `Type="ownProcess"`, `ErrorControl="normal"` |
| `sc.exe start` (o'rnatishdan keyin) | `ServiceControl Start="install"` |
| `sc.exe stop` + `sc.exe delete` (o'chirishda) | `ServiceControl Stop="both" Remove="uninstall" Wait="yes"` |

Servis to'xtaganda u agentni (`AgentInfo.KillList`) o'zi o'ldiradi. Shuning uchun installerga alohida "kill" custom action shart emas. Faqat o'rnatish papkasidagi exe'lar fayl almashtirishdan oldin bo'shagan bo'lishi kerak, buni `ServiceControl Stop` ta'minlaydi.
