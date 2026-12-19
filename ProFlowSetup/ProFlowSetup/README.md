# ProFlowSetup — ProFlowMock installeri (WiX 5)

Bu papka ProFlowMock uchun `.msi` installerni quradi. Real Datagaze agentining o'rnatish tartibini takrorlaydi,
lekin mock chegaralari (`CLAUDE.md`) saqlanadi.

## Tuzilma

| Fayl | Vazifa |
|---|---|
| `ProFlowSetup.wixproj` | Build sozlamalari: `OutputName`, `Platform=x64`, `DistDir`, `ProFlowVersion` |
| `Package.wxs` | Paket: nomi, ishlab chiqaruvchi, versiya, `UpgradeCode`, `MajorUpgrade`, `Scope=perMachine`, feature |
| `Folders.wxs` | Papkalar: `C:\ProgramData\ProFlowMock\Public Cache\{...}\{...}\` (INSTALLFOLDER) |
| `Files.wxs` | Agent va kutubxona fayllari (`dist-debug\` dan) |
| `Service.wxs` | `ProFlowSvc` Windows servisi (LocalSystem, `-ip [SERVERIP]`) |
| `Config.wxs` | `SERVERIP` public property, uni registry'dan eslab qolish, `HKLM\Software\ProFlowMock\DLP\serverList` ga yozish |
| `Package.en-us.wxl` | Matnlar (xato xabarlari) |

## Qanday ishlaydi

```text
build.ps1  ->  dist-debug\*.exe, *.dll           (manba)
dotnet build ProFlowSetup.wixproj  ->  bin\x64\Debug\en-US\ProFlowMockSetup.msi
msiexec /i ProFlowMockSetup.msi SERVERIP=<ip>    (o'rnatish)
   ├─ fayllar -> INSTALLFOLDER
   ├─ ProFlowSvc servisi: -ip <ip> bilan, LocalSystem
   └─ HKLM\Software\ProFlowMock\DLP\serverList = <ip>
```

### Versiya

- `ProFlowVersion` (`ProFlowSetup.wixproj`) — faqat 3 raqam: `3.1.5`. MSI 4-raqamni solishtirmaydi.
- Yangi reliz: shu qiymatni oshiring. Versiyani oshirmasdan qayta build qilsangiz, `AllowSameVersionUpgrades` eskisini almashtiradi (ICE61 warning — shu sababli kutilgan).

### UpgradeCode

`49B38C62-CDE5-445A-8781-FDA19E0F1670` — mahsulot oilasining identifikatori. **Hech qachon o'zgartirmang.**
O'zgartirsangiz, eski va yangi msi yonma-yon o'rnatiladi.

### Scope

`perMachine`: admin bilan, `ProgramData` va `HKLM` ga o'rnatiladi. Servis uchun shart.

### Servis

`Service.wxs` real agentdagidek: `ProFlowSvc`, LocalSystem, `-ip [SERVERIP]`.

- `ServiceControl` install va uninstall da servisni to'xtatadi (fayllar band bo'lmasligi uchun), uninstall da ro'yxatdan chiqaradi.
- `Start="auto"` — kompyuter yonganda o'zi ishga tushadi. **Bu hali sinalmagan** (sinovda `demand` ishlatilgan). 3-bosqichda sinang.
- Servis va `ProFlowSvc.exe` bitta `Component` ichida: `KeyPath` shu fayl.

### SERVERIP

Ustuvorlik (agent tomonida): `-ip` argumenti -> `srvad.tc` -> registry `serverList` -> `AgentInfo.ServerAddressList`.
Installer `-ip` ni beradi, shuning uchun u eng yuqori.

- Default: `87.192.248.251` (`AgentInfo.ServerAddressList` bilan bir xil).
- O'rnatishda: `msiexec /i ... SERVERIP=192.168.100.21`.
- **Remember-property:** `RegistrySearch` qiymatni HKLM dan oladi, repair va upgrade da eski manzil saqlanadi.
  Buyruq qatoridagi qiymat ustun turadi (testda tekshiring).

### Remove (o'chirish)

- O'rnatilgan fayllar, servis va `serverList` qiymati o'chadi.
- **Qoladi:** `%APPDATA%\ProFlowMock\...` (DB, ma'lumotlar) va `%ProgramData%\ProFlowMock\Temp\...` (loglar).
  Ular foydalanuvchi ma'lumoti, installer ularni o'chirmaydi. Kerak bo'lsa qo'lda o'chiring.

## Chegaralar (CLAUDE.md)

- HKLM ga faqat o'z kaliti: `HKLM\Software\ProFlowMock\DLP`. Real agentning `HKLM\SOFTWARE\Datagaze\...` ga tegilmaydi.
- Fayl/papka ACL'lariga tegilmaydi.
- `srvad.tc` o'rnatilmaydi (server manzilini bosib qo'ymasligi uchun).
- `*.pdb` o'rnatilmaydi (debug fayllar).

## Build

```powershell
powershell -File C:\Dev\ProFlowMock\build.ps1
dotnet build C:\Dev\ProFlowMock\ProFlowSetup\ProFlowSetup\ProFlowSetup.wixproj
```

Eslatma: build avval `dist-debug\` ni yangilashi kerak. Agent ishlayotgan bo'lsa exe'lar qulflangan — avval to'xtating.

## Ma'lum warning'lar

- `ICE61` (`Package.wxs`): `AllowSameVersionUpgrades` sababli kutilgan.
- `ICE60` (`Files.wxs`, `e_sqlite3.dll`): native DLL'da versiya resursi bor, tili ko'rsatilmagan. Xavfsiz, o'rnatishga ta'sir qilmaydi.

## Hali sinalmagan (3-bosqich, sinov serverida)

- `msiexec /i` o'rnatish va `SERVERIP` ustuvorligi.
- `Start="auto"` bilan kompyuter qayta yonganda ishga tushish.
- Yangi versiya bilan upgrade (eskisi o'chadimi).
- Uninstall: servis va fayllar o'chadimi, `serverList` o'chadimi.
- Repair (remember-property).
- .NET 10 runtime: `ProFlowSvc` va agent framework-dependent. Sinov serverida .NET 10 Desktop Runtime kerak.
  O'rnatishda tekshiruv (`LaunchCondition`) hali yo'q — keyingi qadam.

## Lug'at

- **INSTALLFOLDER** — o'rnatish papkasi (`Folders.wxs`).
- **Component** — installer uchun eng kichik birlik: fayl, registry yozuvi yoki servis. Birlik bitta bo'lib o'rnatiladi/o'chadi.
- **KeyPath** — Component'ning "asosiy" elementi; uni yo'qolsa installer komponentni qayta o'rnatadi.
- **Property** — installer o'zgaruvchisi. Katta harfli (`SERVERIP`) buyruq qatoridan beriladi.
