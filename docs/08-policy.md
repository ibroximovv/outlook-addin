# 8. Policy (`DlpRule`)

Kod: `CommonUtils/CommonUtils/DlpRule.cs`. Serverdan `GET /api/client/config` bilan keladi, `Configurations.dlpPolicy`
da xom JSON holida keshlanadi (keyingi offline startda ishlatiladi). `DlpRule.Current` — amaldagi policy.

## Format

```jsonc
// Server (ro'yxat)
{ "data": [ { "name": "webcontrol", "settings": [ { "name": "blockMode", "value": true } ] } ] }
```

`DlpRule.Normalize` `data[]` ni tekis shaklga aylantiradi (`"webcontrol": { "blockMode": true }`; `null` qiymatlar tashlanadi).

Har maydonda `[JsonProperty("...")]` — real loyihada Release obfuskatsiyasi nomlarni o'zgartirmasligi uchun shart.

## Agent o'qiydigan bo'limlar

Mock faqat Outlook yo'lini saqlaydi, shuning uchun policy'dan faqat ikki bo'lim o'qiladi. Qolganlari
(`usbcontrol`, `webcontrol` modullari, `printcontrol`, `modules` kalitlari...) e'tiborsiz qoladi.

| JSON kaliti | Klass | Muhim maydonlar |
|---|---|---|
| `sender` | `SenderRule` | `uploadPeriodInMinutes` (2), `debugUploadPeriodInSeconds` (faqat mock), `uploadItemsCount` (50), `autonomyPeriodInDays` (7) |
| `outlook` | `BlockRule` | `blockMode`, `blockIfOffline` — `InjectorListener` faqat `blockIfOffline` ni ishlatadi (backend yetib bo'lmaganda) |

Real serverda alohida `outlook` moduli yo'q: `Normalize` `webcontrol.SMTP=true` bo'lsa `webcontrol`ning
`blockMode` / `blockIfOffline` qiymatlaridan `outlook` bo'limini yasaydi (taxmin). Server `outlook` yuborsa — o'shasi.

## Policy qachon yangilanadi

Faqat agent startida (servisga 135 yuborilsa agent restart bo'ladi va policy qayta olinadi). Server offline'dan qaytganda
**qayta olinmaydi**. Server almashsa kesh tozalanadi ([02-agent-start.md](02-agent-start.md)).

