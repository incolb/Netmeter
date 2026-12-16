# NetMeter 2.0.0 — Arxitektura va Reja

## Maqsad
NetMeter 1.4.1 manba kodini saqlab qolgan holda **NetMeter 2.0.0** modul arxitekturasiga ko'tarish:
1. `NetMeter.Core` (`net8.0-windows`, `AllowUnsafeBlocks=true`):
   - `Microsoft.Data.Sqlite` (WAL baza: kunlik/soatlik sarf, ilovalar, saytlar, daqiqalik tarix, uzilishlar, limitlar, filtrlar, ask-decisions, ogohlantirishlar)
   - `Microsoft.Diagnostics.Tracing.TraceEvent` (ETW monitoring)
   - `Native.WinDivert` 2.2.2 (`WinDivertNative`, `WinDivertEngine`, `TlsSniParser`, `PacketShaper`, `LimitEngine`)
   - `ActiveConnectionsService` (`iphlpapi.dll` + `SetTcpEntry`), `UptimeMonitor`, `AlertEngine`, `ExportService`, `UpdateChecker`
   - IPC protokoli va `ITrafficBackend` (`LocalBackend` / `RemotePipeBackend`)
2. `NetMeter.Service` (`net8.0-windows`, LocalSystem Windows Service):
   - `Microsoft.Extensions.Hosting.WindowsServices`
   - `IpcServer` (Named Pipe `"NetMeter.Service.Pipe"`)
3. `NetMeter` (WPF + WinForms NotifyIcon, `Version=2.0.0`, `asInvoker`):
   - Xizmatga `RemotePipeBackend` orqali ulanish, xizmat o'chiq bo'lsa `LocalBackend(startLoops: true)` ga avtomatik o'tish
   - Yangi `ConnectionsPage`, kengaytirilgan `StatsPage`, `AppsPage`, `LivePage`, `LimiterPage`, `SettingsPage`, `WidgetWindow` (Top-3 ilova + tezkor Kill Switch)
   - Ko'p monitor taskbar (`Shell_SecondaryTrayWnd`), Windows 11 Mica/Acrylic (`DWMWA_SYSTEMBACKDROP_TYPE = 38`), Uz/Ru/En `Loc.cs`
4. `NetMeter.Tests` (xUnit):
   - Barcha asosiy modullar + Named Pipe IPC roundtrip testlari (`dotnet test -c Release`)
5. Installer va GitHub:
   - `build-installer.ps1` + `installer/NetMeter.iss` -> `dist\NetMeter-Installer.exe`
   - GitHub (`https://github.com/incolb/Netmeter`) ga push qilish
