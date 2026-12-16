# NetMeter 3.0.0 — Loyiha Holati

- **Arxitektura:** `NetMeter.sln` (4 ta loyiha: `NetMeter.Core`, `NetMeter.Service`, `NetMeter`, `NetMeter.Tests`), `Version=3.0.0`.
- **Ma'lumotlar bazasi:** SQLite WAL (`NetMeterDb`) + `AppPaths.MigrateLegacyData()` (`%ProgramData%\NetMeter`, `AuthenticatedUserSid` Modify ACL) + `ImportLegacyJsonIfEmpty()` + `EnsureColumnNames()`.
- **NetLimiter 2.1 (Ravon va Aniq):**
  - `WinDivertEngine`: 5-tuple bog'lanish, big-endian port konvertatsiyasi (`HostPort`), oldindan ochiq ulanishlarni ham `ActiveConnectionsService` orqali darhol tutish.
  - `PacketShaper`: smooth token-bucket pacing (1–20 ms delay + nazoratli drop), paket darajasida `SetBlockedApps()`, Kill Switch, Ask-to-Connect, maxsus filtrlar.
  - `LimiterPage` & `App.xaml.cs`: barcha qoida/profil/Kill Switch/Ask amallari `ITrafficBackend` (Named Pipe IPC -> `NetMeter.Service`) orqali ishlaydi, jonli tezliklar (`DownBps`/`UpBps`) real vaqtda sinxronlanadi.
- **In-Place Live Update (Uninstall/Reinstall siz):**
  - `UpdateChecker.LaunchInPlaceZipUpdate`: `NetMeter-Update.zip` fonda yuklanib staging papkasiga ochiladi va 1–2 soniyalik hot-swap (`robocopy`) bilan to'g'ridan-to'g'ri o'rnatilgan fayllarni yangilab qayta ishga tushiradi.
  - `SettingsPage` da "Avtomatik yangilanish", "Yangilanishni tekshirish" va "Hozir yangilash" boshqaruvi.
  - `.github/workflows/release.yml` har bir relizda `NetMeter-Installer.exe`, `NetMeter-Update.zip` va `SHA256.txt` chiqaradi.
- **UI va o‘qilishi (2.1.1 tayyorgarlik):**
  - `Themes\Styles.xaml`: barcha mavzular (Tungi/Kunduzgi) uchun `GridViewColumnHeader`, `TableListViewItem` va `DangerPillButton` uslublari qo‘shildi.
  - `ConnectionsPage`: aniq sarlavhalar, ustun bo‘yicha saralash, qidiruv placeholder, faol ulanishlar soni, faqat yopiladigan TCP qatorlarida "Yopish" tugmasi, fon oqimida yangilash.
  - `SettingsPage`: `Autostart.IsEnabled()` fon oqimiga olindi (UI qotmaydi), tozalash amallari IPC orqali xizmat bilan sinxronlanadi.
- **Ma'lumot aniqligi va unumdorlik:**
  - `AppUsageStore.AddSiteOnly()`: ilova trafiki saytlar bilan ikki marta sanalishi tuzatildi.
  - Servis (`NetMeter.Service`) ishlaganda `WidgetWindow`/`App` SQLite ga ikki karra yozmaydi; `StatsPage`, `AppsPage` va `LivePage` ma'lumotni fon oqimida SQLite WAL dan yangilab turadi.
  - `UsageStore.Range()` va `AppUsageStore.Range()` ISO sana kalitlari orqali tezkor taqqoslashga o‘tkazildi.
  - `WinDivertEngine`: 60 soniyalik PID kesh TTL va cheklangan flow/port kesh tozalash qo‘shildi.
  - `UpdateChecker`: aniq `Error` vs `UpToDate` ajratish (`CheckDetailedAsync`), `SHA256.txt` tekshiruvi, `update.log` jurnali, xizmatdan UI ni interaktiv sessiyada qayta ishga tushirish zaxira mexanizmi.
- **Yangi UI/UX uslublari (Neumorphism & Monochrome UI):**
  - `UiStyle.Neumorphism` & `WidgetStyle.Neumorphism`: yagona sirt (`#E8EEF5` / `#242933`), 315° ikki yo‘nalishli bevel (`CardBorder`/`InsetBorder`), bo‘rtma (`RaisedEffect`) va bosilganda ichkariga kiruvchi (`IsPressed`) taktil tugmalar.
  - `UiStyle.Monochrome` & `WidgetStyle.Monochrome`: sof oq-qora-kulrang kontrast (`#09090B`/`#121215`/`#FAFAFA` Tungi; `#F4F4F5`/`#FFFFFF`/`#18181B` Kunduzgi), inversiyali tanlangan menyu/tugmalar, kontrastli `ToggleThumbOn`/`ToggleThumbOff`, grafik va indikator uchun avtomatik monoxrom ranglar.
- **Liquid Glass, infografika va tugma effektlari:**
  - `UiStyle.LiquidGlass` / `WidgetStyle.LiquidGlass` + kuchaytirilgan `UiStyle.Glass`: organik yorug‘lik sinuvchi GPU `DrawingBrush` fon, diagonal jiloli shisha kartochkalar (`BuildGlassCard`) va yaltiroq shisha qirra (`BuildGlassRim`).
  - Tugma/Toggle effektlari: faol `Toggle` yo‘lagida nur (`ToggleGlowEffect`), 3D soyali tugmacha (`ThumbShadow`), tugmalarda shisha jilosi (`GlassSheen`), hover nurli ajratish (`ButtonHoverEffect`) va bosilganda ichkariga kirish.
  - Infografika statistika (`StatsPage`): har bir xulosa kartochkasida yuklab olish ulushi chizig‘i, 4-kartada konsentrik 3 halqali `RadialRingsControl`, `StatsChart` da **Chiziq / Ustun** (`Line` / `Bars`, shtrixli fon yo‘lakli yumaloq ustunlar + uchib turuvchi qiymat nishonchasi).
- **12 ta interaktiv yangilik (2.4.0 tayyor):**
  1. **24 soatlik drill-down (`StatsPage`):** jadvaldan istalgan kunni bosganda yoki `24 soat` rejimida 00:00–23:00 soatbay ustunli grafik.
  2. **NetLimiter slayder va jonli kichik grafik (`LimiterPage`):** logarifmik tezlik slayderi, `256 KB/s`/`1 MB/s`/`5 MB/s`/`∞` tugmalari va tanlangan ilova uchun `GraphControl`.
  3. **Tarif rejasi & Internet Uptime (`StatsPage`):** oylik limit progressi + inline sozlash oynasi, jonli Onlayn/Uzilgan indikatori, kunlik uptime `%` va uzilishlar tarixi.
  4. **Jonli `Ask-to-Connect` ruxsat kartasi (`AlertPopupWindow`):** Ruxsat berish / 1 marta / Bloklash.
  5. **Ilova domenlari (`AppsPage` + `app_site_daily_usage`) va Ulanishlar 1-klik (`ConnectionsPage`):** ilova bosilganda domenlari ochiladi; ulanishda o‘ng tugma bilan NetLimiter da ochish / Bloklash / GeoIP aniqlash.
  6. **`Ctrl+K` Tezkor Buyruqlar Paneli (`CommandPaletteOverlay`):** sahifa, profil, Kill Switch, mavzu/uslub va ilovalarni klaviaturadan 1 soniyada boshqarish.
  7. **Oylik kalendar issiqlik xaritasi (`CalendarHeatmapControl`):** dumaloq sanalar, trafik hajmiga qarab ranglanish va bosilganda kun hisoboti.
  8. **Tezlik testi tarixi (`SpeedHistoryStore` + `SpeedPage`):** SQLite saqlash, oldingi test bilan `%`/`ms` delta taqqoslash va tarix grafigi.
  9. **Interaktiv Vidjet Flyout (`WidgetWindow`):** jonli grafik + Top-3 faol ilova + tezkor Kill Switch + Profil + Dashboard tugmalari.
  10. **Ilovalar qidiruvi va Top-5 Donut (`DonutChartControl`):** interaktiv halqa diagramma + real vaqt qidiruv.
  11. **Trafik sakrashi bildirishnomasi (`AppSpike` + `AlertPopupWindow`):** 1 daqiqada katta sakrashda "1 MB/s cheklash" / "Bloklash" tugmali jonli karta.
  12. **Vaqtbay avtomatik profillar (`ScheduleEngine` + `LimiterPage`):** masalan `09:00–18:00 Work`, `23:00–07:00 Normal` (SQLite + IPC).
- **NetMeter 3.0.0 kordinal yangilanishlari:**
  - **Kernel DNS Shield & Reklama Blokeri (`DnsPacketCodec` + `DnsShieldEngine` + `WinDivertEngine` + `ShieldPage` + `ShieldRadarControl`):**
    - Butun Windows bo'ylab (brauzer plaginisiz!) UDP:53 DNS so'rovlarini 0 ms kechikishda `0.0.0.0`/`::`/`NXDOMAIN` javob paketi bilan bloklash + HTTPS TCP:443 TLS ClientHello SNI bloklash.
    - 6 ta kategoriya (`Reklama`, `Trekerlar`, `Zararli saytlar`, `Windows Telemetriya`, `Ijtimoiy tarmoqlar`, `18+`), ichki oflayn baza + 1-klik onlayn filtr yuklash (AdGuard DNS Filter, Peter Lowe, Phishing Army), shaxsiy Blocklist/Whitelist, jonli DNS/SNI oqimi va SQLite WAL kunlik statistikasi.
    - **1-Klik DNS Switcher & Benchmark (`DnsSwitcherService`):** AdGuard DNS, AdGuard Family, Cloudflare 1.1.1.1, Cloudflare Security, Quad9, Google DNS va DHCP uchun real UDP:53 kechikish sinovi va tizim adapterlariga qo'llash.
  - **Interaktiv Jonli Grafik (`GraphControl` + `LivePage`):** vertikal gradient fill, sichqoncha hover crosshair + aniq vaqt/tezlik tooltip kartasi, nurli nuqtalar, Peak nishonchasi, Pause/Resume, sichqoncha g'ildiragi bilan Zoom va Download/Upload kartochkasini bosib seriya filtrlash.
  - **Jonli Tarmoq Oqimi (`TrafficFlowControl` + `ConnectionsPage`):** `Jadval | Oqim (Flow)` ko'rinishi, `This PC → Ilovalar → Port/Protokol` harakatlanuvchi zarrachali Bezier oqimlari, hover highlight va tugunni bosib filtrlash.
  - **Yig'iladigan Jonli Sidebar (`AppWindow`), `AppsPage` 1-klik amallar va `SpeedPage` Share Card:** 72px/236px yig'iladigan menyu, pastda jonli `↓/↑` + onlayn nuqta + Shield blok hisoblagichi, `AppsPage` da saytni 1 klikda DNS Qalqonda bloklash va `SpeedPage` da natijani brendli PNG kartochka qilib clipboardga nusxalash.
- **Testlar:** `dotnet test -c Release` — 16/16 o'tdi (0 xato, 0 ogohlantirish).
