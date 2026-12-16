# NetMeter 2.0.0

Windows 10/11 (x64) uchun real-vaqt internet trafik monitori, ilova/sayt statistikasi, faol ulanishlar boshqaruvi va WinDivert 2.2 asosidagi NetLimiter.

## Arxitektura (`NetMeter.sln`)
- **`NetMeter.Core`** (`net8.0-windows`, `AllowUnsafeBlocks=true`) — SQLite WAL baza (`NetMeterDb`), `AppPaths` (`%ProgramData%\NetMeter` + 1.4.1 migratsiyasi), ETW monitoring (`EtwNetworkMonitor`), WinDivert 2.2 (`WinDivertNative`, `WinDivertEngine`, `TlsSniParser`, `PacketShaper`, `LimitEngine`), `ActiveConnectionsService`, `UptimeMonitor`, `AlertEngine`, `ExportService`, `UpdateChecker`, IPC protokoli (`LocalBackend` / `RemotePipeBackend`).
- **`NetMeter.Service`** (`net8.0-windows`, LocalSystem Windows xizmati) — `NetMeterWorker`, `IpcServer` (Named Pipe: `"NetMeter.Service.Pipe"`), fon rejimida avtomatik yangilanish (Auto-Update).
- **`NetMeter`** (`net8.0-windows`, WPF + WinForms NotifyIcon, `asInvoker`) — taskbar vidjeti, tray menyusi, Statistika / Ilovalar / Jonli / Ulanishlar / Tezlik / NetLimiter / Sozlamalar sahifalari (Uz/Ru/En).
- **`NetMeter.Tests`** (xUnit) — baza, migratsiya, paket shakllantirish, TLS SNI, tarif/ogohlantirishlar, eksport/yangilanish va Named Pipe IPC roundtrip testlari.

## Build, Test va Installer
Talablar: `.NET 8 SDK` va `Inno Setup 6`.

```powershell
# Testlarni ishga tushirish
dotnet test NetMeter.sln -c Release

# O'rnatuvchi (dist\NetMeter-Installer.exe) yig'ish
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-installer.ps1
```

## Avtomatik yangilanish (Auto-Update)
1. Yangi versiya chiqarishda `NetMeter.csproj`, `NetMeter.Core/NetMeter.Core.csproj` va `NetMeter.Service/NetMeter.Service.csproj` ichidagi `<Version>` ni oshiring (masalan, `2.0.1`) va `main` ga push qiling.
2. `.github/workflows/release.yml` avtomatik testlarni o‘tkazadi, `NetMeter-Installer.exe` ni yig‘adi va GitHub Release (`v2.0.1`) ga yuklaydi.
3. O‘rnatilgan `NetMeter.Service` (har 6 soatda va ishga tushganda 30 s dan keyin) GitHub Releases API (`incolb/Netmeter`) ni tekshiradi, yangi installerni yuklab olib `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART` rejimida avtomatik yangilaydi.
   > Eslatma: Ochiq (tokensiz) auto-update ishlashi uchun GitHub repozitoriysi **Public** bo‘lishi kerak.
