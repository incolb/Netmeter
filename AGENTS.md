# AGENTS.md — AI Agentlar va Dasturchilar uchun Texnik Qo‘llanma

## Loyiha tuzilmasi
- `NetMeter.sln` — 4 ta loyiha: `NetMeter.Core`, `NetMeter.Service`, `NetMeter` (WPF UI), `NetMeter.Tests`.
- `installer/NetMeter.iss` + `build-installer.ps1` — win-x64 self-contained `dist/NetMeter-Installer.exe` yig‘uvchi.
- `.github/workflows/release.yml` — `main` push / `v*` tag da avtomatik test + installer + GitHub Release.

## Muhim qoidalar
1. **Ma’lumotlar joylashuvi (`%ProgramData%\NetMeter`):**
   - `NetMeter.Service` (`LocalSystem`) va `NetMeter.exe` (`asInvoker`) bitta `%ProgramData%\NetMeter\netmeter.db` (SQLite WAL) va `settings.json` dan foydalanadi.
   - `AppPaths.EnsureProgramDataAcl()` `AuthenticatedUserSid` ga Modify ruxsati beradi.
   - `NetMeterDb.EnsureColumnNames()` mavjud foydalanuvchi bazalaridagi eski ustun nomlarini ma’lumot yo‘qotmasdan migratsiya qiladi — yangi ustun qo‘shganda/o‘zgartirganda backward-compatibility saqlang.
2. **WPF XAML uslublari (`Themes/Styles.xaml`):**
   - `Button` uchun `PillButton` / `IconButton` / `TileButton` ishlating (`SegButton` faqat `RadioButton` uchun!).
   - `Loc.cs` WPF UI (`NetMeter.csproj`) tarkibida qolishi shart (`x:Static svc:Loc.Instance` XAML bindinglari uchun).
3. **IPC (`NetMeter.Service.Pipe`):**
   - `StreamReader` / `StreamWriter` da BOM siz `new UTF8Encoding(false)` ishlating (aks holda BOM sababli JSON deserializatsiya yoki pipe osilishi yuzaga kelishi mumkin).
4. **Har bir o‘zgarishdan keyin tekshirish:**
   - `dotnet test NetMeter.sln -c Release` — 100% o‘tishi shart.
   - Versiyani oshirganda barcha 3 ta `.csproj` (`NetMeter.csproj`, `NetMeter.Core.csproj`, `NetMeter.Service.csproj`) da `<Version>` ni bir xil qiling.
