# ProFlowMock hujjatlari

Loyihaning muhim qismlari bo'yicha alohida hujjatlar. Tartib bilan o'qish tavsiya etiladi.

| # | Hujjat | Mavzu |
|---|---|---|
| 1 | [01-arxitektura.md](01-arxitektura.md) | Jarayonlar, aloqa nuqtalari, xatning to'liq yo'li, ma'lumot papkalari |
| 2 | [02-agent-start.md](02-agent-start.md) | `ProFlow.exe` start tartibi, `Agent.Start`, to'xtash |
| 4 | [04-lokal-db.md](04-lokal-db.md) | SQLite qatlami, sxema, migratsiya, Configurations, kanallar |
| 5 | [05-server-aloqa.md](05-server-aloqa.md) | REST, auth (JWT), SPKI pinning, send cycle, `ServerContract` |
| 7 | [07-outlook.md](07-outlook.md) | Outlook VSTO add-in va InjectorListener (`/outlook`) |
| 8 | [08-policy.md](08-policy.md) | Policy (`DlpRule`): `sender` va `outlook` |
| 9 | [09-servis-rejimi.md](09-servis-rejimi.md) | `ProFlowSvc` Windows servis sifatida: SCM, 128..136, sessiyalar, sinov qo'llanmasi |


Atamalar:
- **Real** — Datagaze'ning haqiqiy ProFlow agenti (kod izohlarida "Real: ..." deb yozilgan).
- **Mock** — shu repodagi o'quv nusxasi.
- **Kanal** — lokal jadval ↔ server endpoint'i (`/api/client/data/<kanal>`) juftligi.
- **blockIfOffline** — backend yetib bo'lmaganda xatni bloklash kerakmi (`outlook.blockIfOffline`).
