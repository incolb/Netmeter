# NetMeter 2.0.0 — Loyiha Holati

- **Arxitektura:** `NetMeter.sln` (4 ta loyiha: `NetMeter.Core`, `NetMeter.Service`, `NetMeter`, `NetMeter.Tests`).
- **Ma'lumotlar bazasi:** SQLite WAL (`NetMeterDb`) + `AppPaths.MigrateLegacyData()` (`%ProgramData%\NetMeter`, `AuthenticatedUserSid` Modify ACL) + `ImportLegacyJsonIfEmpty()` + `EnsureColumnNames()`.
- **Tarmoq va NetLimiter 2.0:** `WinDivertNative`, `WinDivertEngine`, `TlsSniParser`, `PacketShaper`, `LimitEngine`, `ActiveConnectionsService`, `UptimeMonitor`, `AlertEngine`, `ExportService`, `UpdateChecker`.
- **Xizmat, IPC va Auto-Update:** `NetMeter.Service` + `IpcServer` (`"NetMeter.Service.Pipe"`) + `RemotePipeBackend` / `LocalBackend` + GitHub Releases (`incolb/Netmeter`) orqali fon rejimida avtomatik yangilanish (`NetMeterWorker.AutoUpdateLoopAsync`).
- **CI/CD:** `.github/workflows/release.yml` — `main` push / `v*` tag da avtomatik test, `NetMeter-Installer.exe` yig'ish va GitHub Release yaratish.
- **UI:** `App.xaml.cs` (RemotePipeBackend -> LocalBackend fallback + UI fallback auto-update), `ConnectionsPage` (`PillButton` / `SegButton`, null-xavfsiz filtr), `WidgetWindow` (tray Connections + Kill Switch), `ThemeManager` (Mica/Acrylic), `Native` (ko'p monitor + auto-hide).
- **Testlar:** `dotnet test -c Release` — 9/9 o'tdi (1.01 s).
- **Installer:** `src\dist\NetMeter-Installer.exe` yig'ildi (Inno Setup 6.7.3).
- **Alohida paketlar:** `NetMeter-2.0.0-Source.zip` (toza asl manbaa zaxirasi), `NetMeter-2.0.0-Source\` (git push ga tayyor), `NetMeter-2.0.0-Uzatish\` (auto-update li o'rnatuvchi).
