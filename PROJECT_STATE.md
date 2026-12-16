# NetMeter 2.1.0 — Loyiha Holati

- **Arxitektura:** `NetMeter.sln` (4 ta loyiha: `NetMeter.Core`, `NetMeter.Service`, `NetMeter`, `NetMeter.Tests`), `Version=2.1.0`.
- **Ma'lumotlar bazasi:** SQLite WAL (`NetMeterDb`) + `AppPaths.MigrateLegacyData()` (`%ProgramData%\NetMeter`, `AuthenticatedUserSid` Modify ACL) + `ImportLegacyJsonIfEmpty()` + `EnsureColumnNames()`.
- **NetLimiter 2.1 (Ravon va Aniq):**
  - `WinDivertEngine`: 5-tuple bog'lanish, big-endian port konvertatsiyasi (`HostPort`), oldindan ochiq ulanishlarni ham `ActiveConnectionsService` orqali darhol tutish.
  - `PacketShaper`: smooth token-bucket pacing (1–20 ms delay + nazoratli drop), paket darajasida `SetBlockedApps()`, Kill Switch, Ask-to-Connect, maxsus filtrlar.
  - `LimiterPage` & `App.xaml.cs`: barcha qoida/profil/Kill Switch/Ask amallari `ITrafficBackend` (Named Pipe IPC -> `NetMeter.Service`) orqali ishlaydi, jonli tezliklar (`DownBps`/`UpBps`) real vaqtda sinxronlanadi.
- **In-Place Live Update (Uninstall/Reinstall siz):**
  - `UpdateChecker.LaunchInPlaceZipUpdate`: `NetMeter-Update.zip` fonda yuklanib staging papkasiga ochiladi va 1–2 soniyalik hot-swap (`robocopy`) bilan to'g'ridan-to'g'ri o'rnatilgan fayllarni yangilab qayta ishga tushiradi.
  - `SettingsPage` da "Avtomatik yangilanish", "Yangilanishni tekshirish" va "Hozir yangilash" boshqaruvi.
  - `.github/workflows/release.yml` har bir relizda `NetMeter-Installer.exe`, `NetMeter-Update.zip` va `SHA256.txt` chiqaradi.
- **Testlar:** `dotnet test -c Release` — 9/9 o'tdi (0 xato, 0 ogohlantirish).
