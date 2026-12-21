# NetMeter 6.1.0 — Loyiha Holati

- **Arxitektura:** `NetMeter.sln` (4 ta loyiha: `NetMeter.Core`, `NetMeter.Service`, `NetMeter`, `NetMeter.Tests`), `Version=6.1.0`.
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
- **NetMeter 3.1.0 — AdGuard "TERMINATOR / HUNTER" (6-vektorli yadro + Multi-Browser Companion):**
  - **6-vektorli Kernel Terminator (`WinDivertEngine` + `DnsPacketCodec`):** (1) Outbound UDP:53 `0ms` bloklash (`0.0.0.0`/`::`/`NXDOMAIN`), (2) Inbound UDP:53 **CNAME Cloaking** inspektori va avto-o'rganish, (3) HTTPS TCP:443 TLS SNI + `0.1ms` **TCP `RST+ACK`**, (4) **DoH/DoT/DoQ Bypass Killer** (853-port + `dns.yandex.ru`/`cloudflare-dns.com`/`dns.google` + to'g'ridan-to'g'ri DoH IP lar), (5) **QUIC (`UDP:443`) Killer** (Yandex/Chrome/Edge ni TCP:443 SNI ga o'tkazadi), (6) Plain **HTTP TCP:80 `Host:`** bloker.
  - **Ad-Hunter Zero-Day Evristika (`AdHunterHeuristics`):** 3 rejim (`Standard` / `Strict` / `TERMINATOR`), Safe-List himoyasi bilan RTB/SSP/DSP/Popunder DGA (`x9k2m7q1.streamcash.xyz`) ni ro'yxatsiz real vaqtda tutish + jonli **Sandbox tester**.
  - **9 ta parallel onlayn filtr (~450,000+ domen):** AdGuard DNS, HaGeZi Multi PRO++, HaGeZi Pop-Up Ads, OISD Big, Peter Lowe, HaGeZi TIF, Phishing Army, HaGeZi Win/Office Telemetry, HaGeZi DoH Bypass — ishga tushganda avtomatik yuklanadi va 24 soatda yangilanadi.
  - **Browser Ad-Terminator Companion (`BrowserTerminatorService`):** `%ProgramData%\NetMeter\terminator-extension` da Manifest V3 kengaytma (YouTube video-reklama avto-o'tkazish + anti-adblock o'chirish, Yandex Direct kosmetik tozalash, streaming popunder click-hijack tuzoqlari, bo'sh reklama bloklari) — Yandex Browser, Chrome, Edge, Brave, Opera va Vivaldi ni avtomatik aniqlaydi.
- **NetMeter 3.2.0 — Anti-Banner, URL-Filtr, Custom Filter URL, Aqlli Anti-Porn & Maxsus Statistika:**
  - **Anti-Banner:** tarmoq + kosmetik banner/tizer/popunder bloker (Browser Companion bilan jonli sinxron).
  - **URL-Filtr (`shield_url_rules` + `EvaluateUrl` + `rules.json`):** `*` wildcard URL/yo'l qoidalari (`*/ads/*`, `*/banner/*`, `*/popunder*`, `*yandex.ru/clck/*`, `*youtube.com/pagead/*`) ham Kernel HTTP:80, ham Browser DNR darajasida ishlaydi.
  - **Custom Filter URL (`shield_filter_urls`):** foydalanuvchi istagan tashqi Hosts/AdGuard/domen ro'yxati havolasini qo'shishi, yoqib/o'chirishi + 1-klik `StevenBlack`, `OISD NSFW`, `HaGeZi Gambling` presetlari.
  - **Aqlli Anti-Porn & Majburiy SafeSearch:** HaGeZi NSFW 85k+ bazasi + zero-day evristika (`.xxx`/`.porn`/adult tokenlar + `camera`/`essex`/`campus` safe-word himoyasi) + Kernel DNS SafeSearch VIP (`Google 216.239.38.120`, `Bing 204.79.197.220`, `DuckDuckGo 52.149.246.39`) + Yandex/Google/Bing qidiruv URL SafeSearch.
  - **Maxsus Statistika (`ShieldPage` -> 4 tabli Command Center):** `Anti-Banner / URL-Filtr / Anti-Porn / Ad-Hunter` KPI kartalari, 7 kunlik bloklash grafigi (`StatsChart`), modullar ulushi (`DonutChartControl`), ilovalar bo'yicha bloklanganlar (`TopBlockedApps`) va Top 10 domenlar.
- **NetMeter 3.3.0 — Translyatsiya Pre-Roll Killer, Soddalashtirilgan 4-Darajali UI & Modulli Backend:**
  - **Translyatsiya / Video Pre-Roll Terminator (`BrowserTerminatorService` MAIN world `main_hunter.js` + `hunter.js` + `DnsShieldEngine`):**
    - `fetch` va `XMLHttpRequest` VAST/VPAID/VMAP/IMA so'rovlarini sahifaning MAIN JS olamida `0ms` da bo'sh `<VAST version="3.0"></VAST>` ga almashtirib translyatsiyani kutishsiz darhol ochadi.
    - Hardcode `.mp4` pre-roll videolarni `16x` tezlatib `ended` hodisasi beradi, "Пропустить через N сек" / "Skip" tugmalarini blokdan ochib avtomatik bosadi, YouTube `adPlacements` ni kesadi va MDH video-ad tarmoqlarini (`videonow`, `buzzoola`, `nativeroll`, `viqeo`, `uniontraff`, `adspyglass`, `exosrv`, `*/vast*`, `*/preroll*`) yadro darajasida bloklaydi.
  - **Soddalashtirilgan `ShieldPage` (Umumiy | Kengaytirilgan):** 4 ta aniq 1-klik **Himoya Darajasi** (`Asosiy` / `Kuchli` / `Terminator` / `Oila (Anti-Porn)`); barcha murakkab sozlamalar `Kengaytirilgan` qismiga tartibli ko'chirildi.
  - **Modulli & Optimallashtirilgan Backend (`PacketPipeline` + `IPacketInspector` + Lock-Free `_cfgSnap`):** har bir paket lock olmasdan tekshiriladi; kelajakdagi yirik modullar (GeoIP xarita, LAN Radar, Anomaly Detektor, QoS) `IPacketInspector` plagin sifatida to'g'ridan-to'g'ri ulanadi; 90 kunlik DB tozalash va 6 soatlik fon scheduler qo'shildi.
- **NetMeter 4.0.0 — 14 ta Vizual, Interaktiv & Kiber-Boshqaruv Yangiligi:**
  1. **Bento "Boshqaruv Markazi" (`HomePage` + `HealthRingControl`):** 0–100 Tarmoq salomatligi halqasi, 1-klik Rejimlar, jonli grafik, Kechagiga nisbatan `%` va oylik prognoz.
  2. **LAN Radar & Wi-Fi Kanal Analizatori (`LanRadarService` + `LanTopologyControl` + `RadarPage`):** interaktiv yulduzli LAN xaritasi, MAC OUI vendor aniqlash, Ishonchli qurilmalar (`lan_devices`), begona qurilma ogohlantirishi, Wake-on-LAN (`UDP:9`), TCP port skaneri va Wi-Fi eng bo'sh kanal tavsiyasi.
  3. **Gaming/Call Autopilot & SSID Hotspot Auto-Profile (`AutomationEngine` + `SecurityPage` + `LimiterPage`):** o'yin/Zoom/Discord ishga tushganda avtomatik `Gaming` profili + 1-klik Ustuvorlik yo'laklari (`Kritik / Yuqori / Oddiy / Fon`).
  4. **Vizual Multi-Hop Traceroute & 1-Klik "Network Doctor" (`DiagnosticsService` + `TracerouteControl` + `SpeedPage`):** `Adapter -> Router -> DNS -> Internet` diagnostikasi, `DNS Flush` va tugunli traceroute zanjiri.
  5. **Gaming Click-Through HUD (`WidgetWindow` + `WS_EX_TRANSPARENT`):** to'liq ekranli o'yin ustida ham o'q uzishga xalaqit bermaydigan shaffof tezlik HUD.
  6. **Telefon Masofaviy Boshqaruv Paneli (`LocalWebHubService` + `QrCodeControl` + `RadarPage`):** tokenli `HttpListener` dark-glass web paneli + sof C# ISO/IEC 18004 QR kodi.
  7. **Global Kiber-Xarita & GeoFirewall (`GeoFirewallService` + `GeoFirewallPacketInspector` + `WorldMapControl` + `SecurityPage`):** jonli Bezier yoylari bilan dunyo xaritasi va davlatni bosib yadro darajasida bloklash (`geo_blocked_countries`).
  8. **"Night Watch" Anomaliya Detektori (`AnomalyDetectorService` + `SecurityPage`):** shubhali portlar, Temp/Public `.exe`, tungi yuqori upload va yangi ilovalarni aniqlash + 1 klikda bloklash.
  9. **Vizual `IF -> THEN` Avtomatlashtirish (`AutomationEngine` + `automation_rules` + `SecurityPage`):** yuklab olish tugashi, tarif `%`, VPN uzilishi, hotspot shartlariga ko'ra profil/Kill Switch/Sleep/Shutdown.
  10. **24s "Time-Travel" Slayderi (`StatsPage`):** har bir daqiqadagi tarixiy `↓ / ↑` tezlikni ko'rish.
  11. **O'yin Serverlari Ping Radari (`DiagnosticsService.ScanGameServersAsync` + `SpeedPage`):** CS2, Dota 2, Valorant, PUBG, Telegram va Cloudflare bo'ylab `★ BEST` serverni topish.
  12. **VPN Guard + Avto VPN Kill Switch + DNS/IP Leak Test (`HomePage` + `DiagnosticsService`):** VPN adapter nazorati va uzilganda avtomatik Kill Switch.
  13. **Fokus & Pomodoro "Digital Detox" Taymeri (`HomePage`):** 25/45/60 daqiqa davomida DNS Shield orqali ijtimoiy tarmoqlarni avtomatik bloklash.
  14. **LAN AirDrop (`LocalWebHubService` + `RadarPage`):** Kompyuter ↔ Telefon o'rtasida Drag & Drop + QR kod orqali kabelsiz fayl almashish.
- **NetMeter 4.1.0 — Jonli Jadval (Extended Real-Time Traffic Monitor):**
  - **Core & IPC (`IpcProtocol.cs` + `LocalBackend.cs` + `Enums.cs`):** `DashboardPage.LiveTable`, `LiveEntityRowDto` va `BackendSnapshot` da `LiveApps` / `LivePlatforms` / `LiveSites` real-vaqt oqimlari (1 soniyalik EMA tezlik, `PeakBps`, sessiya `Down/Up`, kunlik hajm va `App ↔ Platforma/Sayt` bog'lanishi).
  - **UI & Vizualizatsiya (`LiveTablePage.xaml` + `LiveTablePage.xaml.cs` + `SparklineControl.cs`):**
    - `Ilovalar` va `Jonli` orasida yangi **`Jonli jadval`** bo'limi (`AppWindow`, tray menyu, `Ctrl+K`).
    - 4 ta jonli KPI karta (Yuklab olish/s, Yuborish/s, Eng ko'p sarflayotgan + `%` ulush, Sessiya jami), Pause/Resume, Sessiyani tozalash va CSV eksport.
    - `Barchasi / Ilovalar / Platformalar / Saytlar` filtri, `Faqat faol`, `Bloklangan`, tezkor qidiruv, barcha ustunlar bo'yicha saralash.
    - Virtualizatsiyalangan miltillamaydigan (`INotifyPropertyChanged`) jadval, 24 soniyalik GPU `SparklineControl`, qator ichida `Limit / Blok / Qalqon` tezkor tugmalari va pastki **Selected-Row Inspector Bar** (1-klik `NetLimiter da ochish`, `1 MB/s cheklash`, `Bloklash`, `DNS Qalqonda bloklash`).
- **NetMeter 5.0.0 — 40 ta kengaytirilgan interaktiv-vizual yangilik:**
  - **Jonli Jadval & Jonli (`LiveTablePage` + `LivePage`):** kengayuvchi ichki bog'lanishlar (`Children`), `Pufaklar` & `Treemap` (`LiveBubbleTreemapControl`), `Sankey` (`SankeyFlowControl`), `Paketlar` (Mini Wireshark Lite), Qadalgan kuzatuv (`Pinned Watchlist`), 60s `DVR` slayderi, `TachometerGaugeControl` spidometri va 5 daqiqalik `WaterfallSpectrumControl`.
  - **Analitika & Infografika (`StatsPage` + `AppsPage` + `HomePage`):** 7×24 issiqlik matritsasi (`WeeklyHeatmapControl`), `Taqqoslash` (Compare Mode overlay on `StatsChart`), `SunburstChartControl` toifalar diagrammasi, Trafik narxi kalkulyatori, 50 MB+ `Yuklamalar` jurnali, `Idle Audit`, `NetMeter Wrapped`, interaktiv `HTML/PDF` hisobot, `Ilova Pasporti`, `Strim & Qo'ng'iroq Tayyorligi`, moslanuvchan `Bento Tartiblash` va lokal `Tarmoq Maslahatchisi` (`Smart Insights`).
  - **Xavfsizlik, NetLimiter, Tezlik, Radar & UI (`ShieldPage` + `SecurityPage` + `LimiterPage` + `SpeedPage` + `RadarPage` + `SettingsPage` + `AppWindow`):** DNS Qalqon tejalgan vaqt/MB, `TrackerGraphControl`, 1-klik `Paranoia` rejimi, Zoom/Pan Kiber-Xarita (`WorldMapControl`), `HTTP:80 & Shifrlash Auditi`, `ARP Spoofing & Evil Twin Guard`, kunlik GB kvota (`AppQuotaStore`), Drag-and-Drop `QoS Kanban`, `Avto-Balanser` (Anti-Bufferbloat), `MultiPingStripControl`, `VPN Taqqoslash`, `ISP Sifat Pasporti`, `Router UPnP Gateway`, `TaskbarPillWindow`, `Breathing Glass`, `Spring/Odometer` animatsiyalari, `Split-View (Ctrl+\)`, `SoundscapeService`, AES-256-GCM `.nmbackup` zaxira va `Telefon Web-Hub v2 (PWA + Jonli jadval)`.
- **NetMeter 6.0.0 — Oddiy / Advanced Interfeys Bo‘linishi + 30 ta yangi taklif (#41–#70):**
  - **Oddiy (`Simple`) vs Kengaytirilgan (`Advanced`) rejimi (`AppWindow` + `AppSettings.ExperienceMode` + barcha sahifalar):** chap menyu tepasida va `Sozlamalar` da 1-klik **`Oddiy | Advanced`** almashgichi. `Oddiy` rejimda faqat 7 ta asosiy trafik bo‘limi va toza asosiy ko‘rsatkichlar qoladi; `Advanced` rejimda barcha 12 ta bo‘lim, `Split-View` va 70+ pro modullar bir zumda ochiladi.
  - **Vizualizatsiya (#41–#46):** `3D Shahar` (`IsometricCityControl`), `EKG` puls kengashi (`EkgPulseGridControl`), `Protokol Ulushi` (`ProtocolMixBarControl`), `DNS Kechikishi & Cache Hit` (`DnsLatencyChartControl`), `TCP Retransmission & SYN Handshake` (`TcpQualityService`) va `Tezlik Chegara Signali`.
  - **Xavfsizlik & Tarmoq Injiniringi (#47–#58):** Windows `hosts` vizual tahrirchisi, `Geo-Fence Whitelist`, `Kripto-Mayner & C2 Detektor`, `Authenticode` raqamli imzo tekshiruvi, `IP/Domen Whois`, `Ochiq/Kafe Wi-Fi Avto-Qalqoni`, `Ilovalar Guruhi` (`AppGroupStore`), `Domen Bo'yicha Limit` (`DomainThrottleStore`), `1-Klik Ping Booster`, `Multi-NIC` adapterlar monitori, `Ochiq LISTENING Portlar Radari` va `Avto-Qayta Ulanish` Watchdog.
  - **Analitika & Ekotizim (#59–#70):** `Kunlik Tarif Byudjeti`, `Haftalik Trend O'qchalari`, `Eng Tez Vaqt` tavsiyasi, `Ish Sessiyasi Trafik Taymeri`, `CPU % / RAM MB` bog'lanmasi, `Avtomatik Oylik Hisobot Arxivi`, `Ish Stoli Mini-Vidjetlari` (`DesktopGadgetWindow`), `Maxsus Mavzu Studiyasi (.nmtheme)`, `Global Hotkeys (Ctrl+Alt+K/G/H)`, `Jonli Tray Ikonka Indikatori`, `Telegram/Discord Webhook` va `LAN Fleet` ko'p kompyuterli monitor.
- **NetMeter 6.1.0 — HD Vektorli Global Kiber-Xarita & `Net.Doctor` Tarmoq Klinikasi:**
  - **HD Vektorli Global Jonli Kiber-Xarita (`Assets\world_countries_110m.json` + `WorldMapControl.cs` + `GeoFirewallService.cs` + `SecurityPage`):**
    - Natural Earth 50m asosidagi **235+ davlatning aniq vektor chegaralari** (273 KB WPF resurs, Miller silindrik proyeksiya, zoom da ham qirrali hairline chegaralar, Tungi/Kunduzgi/Monoxrom kontrastli kartografiya, `+` / `−` / `1x` tugmalari va sichqoncha g'ildiragi bilan markazli Zoom/Pan).
    - Har bir faol davlat va oqim yoyida aniq **`Ilova → Sayt / Platforma`** kapsulasi va suzuvchi glass Tooltip (top 5 jonli oqim `App → Platform (Site) :Port [Protocol]`).
    - Xarita ostida **Jonli Davlat va Oqimlar Inspektori**: barcha faol global oqimlarni yoki chap-klik bilan tanlangan davlat oqimlarini real vaqtda ko'rsatadi (har bir qatorda `Whois` va `Blok` tugmalari); davlatni bloklash endi tasodifiy chap-klikda emas, **O'ng klik** yoki aniq **`⛔ Davlatni bloklash`** tugmasi orqali bajariladi.
  - **Alohida `Net.Doctor` Tarmoq Klinikasi (`DoctorPage` + `DashboardPage.Doctor` + `DiagnosticsService.RunFullDoctorAsync`):**
    - Chap menyuda (ham `Oddiy`, ham `Advanced` rejimlarda ko'rinadi!), `Split-View` va `Ctrl+K` da yangi **`Net.Doctor`** bo'limi.
    - 6 bosqichli to'liq diagnostika (**Tarmoq Adapteri**, **Router/Shlyuz 4x ping/jitter/loss**, **DNS + 4 server benchmark**, **Internet/TLS Handshake/TCP Retransmit**, **Xavfsizlik Kill Switch/ARP/HTTP:80**, **Windows Ping Booster & Router UPnP**), 0–100 `HealthRingControl` + `A+..D` baho + asosiy sabab (**Root Cause**) xulosasi.
    - Har bir muammoli kartada inline 1-klik tuzatish + 6 ta **Repair Toolkit** tugmasi (`DNS Kesh Tozalash`, `IP / DHCP Yangilash`, `Cloudflare 1.1.1.1`, `AdGuard DNS`, `Ping Booster`, `Winsock / TCP Tiklash`), jonli `MultiPingStripControl`, `DnsLatencyChartControl`, tezkor nishonli vizual `TracerouteControl` va **Hisobotni nusxalash (Clipboard)**.
- **Testlar:** `dotnet test -c Release` — 24/24 o'tdi (0 xato, 0 ogohlantirish).
