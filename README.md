# NetMeter

Real-time network usage and per-app traffic controls for Windows 10 and 11 x64. The desktop interface supports Uzbek, Russian and English.

[Latest Windows release](https://github.com/incolb/Netmeter/releases/latest) · [Build history](https://github.com/incolb/Netmeter/actions/workflows/release.yml) · [Report an issue](https://github.com/incolb/Netmeter/issues)

**O‘zbekcha** — NetMeter qaysi ilova qancha internet ishlatayotganini ko‘rsatadi. Dasturda trafik tarixini ko‘rish, faol ulanishlarni tekshirish va alohida ilovaga tezlik chegarasini qo‘yish mumkin.

**Русский** — NetMeter показывает расход трафика по приложениям, историю и активные подключения. Для первой установки откройте **Releases → Assets** и выберите `NetMeter-Installer.exe`.

## Windows’ga o‘rnatish

[Releases](https://github.com/incolb/Netmeter/releases/latest) sahifasidagi **Assets** ro‘yxatidan kerakli faylni tanlang.

| Fayl | Vazifasi |
| --- | --- |
| `NetMeter-Installer.exe` | Yangi kompyuterga o‘rnatish |
| `NetMeter-Update.zip` | Mavjud dastur fayllarini yangilash uchun paket |
| `SHA256.txt` | Yuklangan faylning nazorat summasini solishtirish |
| `incolb.NetMeter.yaml` | WinGet uchun paket tavsifi |

Yuklangan faylni tekshirish uchun shu papkada PowerShell oching va buyruqni bajaring.

```powershell
Get-FileHash .\NetMeter-Installer.exe -Algorithm SHA256
```

Natijani aynan shu versiyadagi `SHA256.txt` faylining `NetMeter-Installer.exe` qatori bilan solishtiring. Qiymatlar farq qilsa, o‘rnatishni to‘xtating.

## Dastlabki tekshiruv

1. NetMeter’ni oching va interfeys tilini tanlang.
2. **Ilovalar** bo‘limidan brauzeringizni toping. Brauzerda kichik fayl yuklab, qabul qilingan trafik qiymati o‘zgarishini tekshiring.
3. Statistikani kuzatish uchun tezlik cheklovlari yoki ulanish qoidalarini o‘zgartirish shart emas.
4. Xato uchrasa, [Issues](https://github.com/incolb/Netmeter/issues) bo‘limida Windows va dastur versiyasi, takrorlash qadamlari, kutilgan va amaldagi natijani yozing. IP manzillar, domenlar, foydalanuvchi nomlari va shaxsiy trafik tarixini yashiring.

## Components

| Project | Responsibilities |
| --- | --- |
| [NetMeter](NetMeter.csproj) | WPF interface, tray controls, widget and localized views |
| [NetMeter.Core](NetMeter.Core) | ETW traffic measurement, SQLite storage, WinDivert integration, reporting and update checks |
| [NetMeter.Service](NetMeter.Service) | Background Windows service and communication over the `NetMeter.Service.Pipe` named pipe |
| [NetMeter.Tests](NetMeter.Tests) | xUnit tests for storage, migration, traffic rules and service communication |

The service and desktop application share data under `%ProgramData%\NetMeter`. Treat the database, settings and exported reports as private data.

## Build and test

Use Windows x64, the .NET 8 SDK and Inno Setup 6. Run these commands in PowerShell from the repository root.

```powershell
dotnet test NetMeter.sln -c Release
if ($LASTEXITCODE -ne 0) { throw 'Tests failed' }
.\build-installer.ps1
```

The installer is written to `dist\NetMeter-Installer.exe`. See [project notes](PROJECT_STATE.md), [engineering guidance](AGENTS.md) and [font notices](THIRD-PARTY-FONTS.md).

## Publishing a version

Keep the version in all three application project files synchronized. The [Windows workflow](.github/workflows/release.yml) derives the release tag from `NetMeter.csproj`. It runs on pushes to `main`, version tags and manual dispatch. A successful run can replace files in an existing release when the version is unchanged. Check the release impact before merging.
