using System.ComponentModel;

namespace TrafficMonitor.Services;

/// <summary>Ko'p tilli matnlar. XAML: {Binding [kalit], Source={x:Static svc:Loc.Instance}}</summary>
public sealed class Loc : INotifyPropertyChanged
{
    public static Loc Instance { get; } = new();
    public event PropertyChangedEventHandler? PropertyChanged;

    private int _idx = 2;
    public AppLanguage Language { get; private set; } = AppLanguage.En;
    public char DecimalSeparator => Language == AppLanguage.En ? '.' : ',';

    public void SetLanguage(AppLanguage lang)
    {
        Language = lang;
        _idx = (int)lang;
        Format.DecimalSeparator = DecimalSeparator;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }

    public string this[string key] => Table.TryGetValue(key, out var v) ? v[_idx] : key;

    public static string T(string key) => Instance[key];

    public static string Weekday(DayOfWeek d) => Weekdays[(int)Instance.Language][(int)d];
    public static string Month(int month) => Months[(int)Instance.Language][month - 1];

    // DayOfWeek tartibi: Sunday = 0
    private static readonly string[][] Weekdays =
    {
        new[] { "Yakshanba", "Dushanba", "Seshanba", "Chorshanba", "Payshanba", "Juma", "Shanba" },
        new[] { "Воскресенье", "Понедельник", "Вторник", "Среда", "Четверг", "Пятница", "Суббота" },
        new[] { "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday" }
    };

    private static readonly string[][] Months =
    {
        new[] { "Yanvar", "Fevral", "Mart", "Aprel", "May", "Iyun", "Iyul", "Avgust", "Sentabr", "Oktabr", "Noyabr", "Dekabr" },
        new[] { "Январь", "Февраль", "Март", "Апрель", "Май", "Июнь", "Июль", "Август", "Сентябрь", "Октябрь", "Ноябрь", "Декабрь" },
        new[] { "January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December" }
    };

    // [uz, ru, en]
    private static readonly Dictionary<string, string[]> Table = new()
    {
        ["nav_stats"] = new[] { "Statistika", "Статистика", "Statistics" },
        ["nav_settings"] = new[] { "Sozlamalar", "Настройки", "Settings" },
        ["stats_title"] = new[] { "Trafik statistikasi", "Статистика трафика", "Traffic statistics" },
        ["settings_title"] = new[] { "Sozlamalar", "Настройки", "Settings" },
        ["today"] = new[] { "Bugun", "Сегодня", "Today" },
        ["this_week"] = new[] { "Shu hafta", "Эта неделя", "This week" },
        ["this_month"] = new[] { "Shu oy", "Этот месяц", "This month" },
        ["tab_days"] = new[] { "Kunlar", "Дни", "Days" },
        ["tab_weeks"] = new[] { "Haftalar", "Недели", "Weeks" },
        ["tab_months"] = new[] { "Oylar", "Месяцы", "Months" },
        ["col_period"] = new[] { "Davr", "Период", "Period" },
        ["col_down"] = new[] { "Yuklab olish", "Загрузка", "Download" },
        ["col_up"] = new[] { "Yuborish", "Отправка", "Upload" },
        ["col_total"] = new[] { "Jami", "Всего", "Total" },
        ["empty"] = new[] { "Hali ma'lumot yo'q", "Данных пока нет", "No data yet" },
        ["week_fmt"] = new[] { "{0}-hafta", "Неделя {0}", "Week {0}" },

        ["set_speed"] = new[] { "Tezlik birligi", "Единица скорости", "Speed unit" },
        ["set_speed_hint"] = new[]
        {
            "Real vaqt ko'rsatkichida tanlangan birlik o'zgarmaydi. 1 MB = 1024² bayt; Mbit/s = 1 000 000 bit/s.",
            "В реальном времени выбранная единица не меняется. 1 MB = 1024² байт; Mbit/s = 1 000 000 бит/с.",
            "The selected unit stays fixed in the live readout. 1 MB = 1024² bytes; Mbit/s = 1,000,000 bits/s."
        },
        ["set_colors"] = new[] { "Ranglar", "Цвета", "Colors" },
        ["set_down_color"] = new[] { "Yuklab olish rangi", "Цвет загрузки", "Download color" },
        ["set_up_color"] = new[] { "Yuborish rangi", "Цвет отправки", "Upload color" },
        ["set_font"] = new[] { "Shrift", "Шрифт", "Font" },
        ["set_font_hint"] = new[] { "Vidjetdagi yozuvlar shrifti", "Шрифт надписей в виджете", "Font of the widget text" },
        ["set_theme"] = new[] { "Mavzu", "Тема", "Theme" },
        ["theme_dark"] = new[] { "Tungi", "Тёмная", "Dark" },
        ["theme_light"] = new[] { "Kunduzgi", "Светлая", "Light" },
        ["set_language"] = new[] { "Til", "Язык", "Language" },
        ["set_widget"] = new[] { "Vidjet", "Виджет", "Widget" },
        ["set_dock"] = new[] { "Vazifalar paneliga joylash", "Закрепить на панели задач", "Dock to taskbar" },
        ["set_dock_hint"] = new[]
        {
            "Vidjet vazifalar paneli ustida joylashadi, sichqoncha bilan surib o'rnini o'zgartirish mumkin. O'chirilsa, ekranda erkin suriladi.",
            "Виджет размещается на панели задач; положение можно менять перетаскиванием. Если выключить, виджет свободно перемещается по экрану.",
            "The widget sits on the taskbar and can be dragged to adjust its position. When off, it floats freely on screen."
        },
        ["set_startup"] = new[] { "Windows bilan ishga tushirish", "Запускать вместе с Windows", "Start with Windows" },
        ["set_startup_hint"] = new[]
        {
            "Kompyuter yoqilganda dastur avtomatik ochiladi.",
            "Программа запускается автоматически при включении компьютера.",
            "The app starts automatically when you sign in."
        },
        ["set_reset"] = new[] { "Joylashuvni tiklash", "Сбросить положение", "Reset position" },


        // ---- 1.2: jonli monitoring ----
        ["nav_live"] = new[] { "Jonli", "Онлайн", "Live" },
        ["live_title"] = new[] { "Jonli monitoring", "Мониторинг онлайн", "Live monitoring" },
        ["range_1"] = new[] { "1 daqiqa", "1 мин", "1 min" },
        ["range_5"] = new[] { "5 daqiqa", "5 мин", "5 min" },
        ["range_15"] = new[] { "15 daqiqa", "15 мин", "15 min" },
        ["live_now"] = new[] { "Hozir", "Сейчас", "Now" },
        ["live_peak"] = new[] { "Eng yuqori", "Пик", "Peak" },
        ["live_avg"] = new[] { "O'rtacha", "Среднее", "Average" },
        ["live_hint"] = new[]
        {
            "Grafik oyna o'lchamiga qarab cho'ziladi. Oynani kattalashtirib, to'liq ekranda ham ko'rishingiz mumkin.",
            "График растягивается вместе с окном. Окно можно развернуть на весь экран.",
            "The graph stretches with the window. You can maximize the window for a full-screen view."
        },

        // ---- 1.2: kengaytirilgan sozlamalar ----
        ["set_interface"] = new[] { "Interfeys", "Интерфейс", "Interface" },
        ["set_style"] = new[] { "Interfeys uslubi", "Стиль интерфейса", "Interface style" },
        ["set_style_hint"] = new[]
        {
            "Glassmorphism va Aurora yarim shaffof qatlamlar bilan chiziladi (haqiqiy xiralashtirishsiz).",
            "Glassmorphism и Aurora рисуются полупрозрачными слоями (без настоящего размытия).",
            "Glassmorphism and Aurora use translucent layers (no real background blur)."
        },
        ["set_ui_font"] = new[] { "Interfeys shrifti", "Шрифт интерфейса", "Interface font" },
        ["set_widget_font"] = new[] { "Vidjet shrifti", "Шрифт виджета", "Widget font" },
        ["set_widget_font_hint"] = new[]
        {
            "Trafik tezligi yozuvi shrifti. O'chirilgan shriftlar kompyuterda o'rnatilmagan.",
            "Шрифт надписей скорости. Недоступные шрифты не установлены на компьютере.",
            "Font of the speed text. Disabled fonts are not installed on this computer."
        },
        ["font_missing"] = new[] { "Kompyuterda o'rnatilmagan", "Не установлен на компьютере", "Not installed on this computer" },
        ["set_size"] = new[] { "Yozuv o'lchami", "Размер текста", "Text size" },
        ["set_opacity"] = new[] { "Vidjet shaffofligi", "Прозрачность виджета", "Widget opacity" },
        ["set_graph"] = new[] { "Vidjetda grafikni ko'rsatish", "Показывать график в виджете", "Show graph in widget" },
        ["set_graph_hint"] = new[]
        {
            "Tezlik yozuvi yonidagi kichik grafik.",
            "Небольшой график рядом с надписью скорости.",
            "The small graph next to the speed text."
        },
        ["set_anim"] = new[] { "Animatsiyalar", "Анимации", "Animations" },
        ["set_anim_hint"] = new[]
        {
            "Yuklanish, ochilish va yopilish animatsiyalari. O'chirilsa, hammasi bir zumda almashadi.",
            "Анимации загрузки, открытия и закрытия. Если выключить, всё меняется мгновенно.",
            "Loading, opening and closing animations. When off, everything changes instantly."
        },
        ["set_data"] = new[] { "Ma'lumotlar", "Данные", "Data" },
        ["set_reset_stats"] = new[] { "Statistikani tozalash", "Очистить статистику", "Clear statistics" },
        ["set_reset_stats_confirm"] = new[]
        {
            "Barcha sarf tarixi o'chiriladi. Davom etasizmi?",
            "Вся история расхода будет удалена. Продолжить?",
            "All usage history will be deleted. Continue?"
        },
        ["set_open_data"] = new[] { "Ma'lumotlar papkasini ochish", "Открыть папку данных", "Open data folder" },
        ["set_about"] = new[] { "Dastur haqida", "О программе", "About" },
        ["splash_loading"] = new[] { "Yuklanmoqda…", "Загрузка…", "Loading…" },


        // ---- 1.3: ilovalar, NetLimiter, tezlik testi, joylashtirish ----
        ["nav_apps"] = new[] { "Ilovalar", "Приложения", "Apps" },
        ["nav_speed"] = new[] { "Tezlik testi", "Тест скорости", "Speed test" },
        ["nav_limiter"] = new[] { "NetLimiter", "NetLimiter", "NetLimiter" },
        ["tray_pin_overlay"] = new[] { "Joylashuv: panel ustida", "Закрепление: поверх панели", "Pin: overlay on taskbar" },
        ["tray_pin_embed"] = new[] { "Joylashuv: panelga o'rnatish", "Закрепление: встроить в панель", "Pin: embed in taskbar" },
        ["apps_title"] = new[] { "Ilovalar va saytlar sarfi", "Расход по приложениям и сайтам", "Usage by apps and sites" },
        ["apps_hint"] = new[] { "Har bir ilova va sayt qancha trafik sarflagani. Saytlar DNS ma'lumotidan aniqlanadi, shuning uchun qiymatlar taxminiy: CDN va shifrlangan trafik umumiy domen ostida ko'rinishi mumkin.", "Сколько трафика потратило каждое приложение и сайт. Сайты определяются по данным DNS, поэтому значения приблизительные: CDN и шифрованный трафик могут отображаться под общим доменом.", "How much traffic each app and site used. Sites are resolved from DNS data, so figures are approximate: CDN and encrypted traffic may show under a shared domain." },
        ["apps_tab_apps"] = new[] { "Ilovalar", "Приложения", "Apps" },
        ["apps_tab_sites"] = new[] { "Saytlar", "Сайты", "Sites" },
        ["apps_tab_platforms"] = new[] { "Platformalar", "Платформы", "Platforms" },
        ["col_name"] = new[] { "Nomi", "Название", "Name" },
        ["col_share"] = new[] { "Ulush", "Доля", "Share" },
        ["admin_needed_title"] = new[] { "Administrator huquqi kerak", "Требуются права администратора", "Administrator rights required" },
        ["admin_needed_text"] = new[] { "Ilova va saytlar bo'yicha monitoring hamda cheklovlar Windows tizim hodisalaridan foydalanadi, shuning uchun dastur administrator sifatida ishlashi kerak.", "Мониторинг по приложениям и сайтам и ограничения используют системные события Windows, поэтому программа должна работать от имени администратора.", "Per-app and per-site monitoring and limits use Windows system events, so the app must run as administrator." },
        ["admin_restart"] = new[] { "Administrator sifatida qayta ishga tushirish", "Перезапустить от имени администратора", "Restart as administrator" },
        ["monitor_error"] = new[] { "Monitoring ishga tushmadi", "Мониторинг не запустился", "Monitoring failed to start" },
        ["limiter_title"] = new[] { "NetLimiter", "NetLimiter", "NetLimiter" },
        ["limiter_hint"] = new[] { "Real vaqt jadvalidan ilovani tanlang va unga kvota yoki yuborish tezligi chegarasini qo'ying.", "Выберите приложение в таблице реального времени и задайте квоту или ограничение скорости отправки.", "Pick an app from the live table and set a quota or an upload speed cap." },
        ["limiter_note"] = new[]
        {
            "Kvota oshganda ilova Windows Firewall orqali bloklanadi va yangi davrda qayta ochiladi. Yuborish tezligi QoS orqali aniq cheklanadi. Yuklab olish tezligi taxminiy cheklanadi (eksperimental).",
            "При превышении квоты приложение блокируется через брандмауэр Windows и разблокируется в новом периоде. Скорость отправки ограничивается через QoS точно. Скорость загрузки ограничивается приблизительно (экспериментально).",
            "When the quota is exceeded the app is blocked through Windows Firewall and unblocked in the next period. Upload speed is capped precisely through QoS. Download speed is capped approximately (experimental)."
        },
        ["col_down_speed"] = new[] { "▼ Tezlik", "▼ Скорость", "▼ Speed" },
        ["col_up_speed"] = new[] { "▲ Tezlik", "▲ Скорость", "▲ Speed" },
        ["col_limit"] = new[] { "Cheklov", "Ограничение", "Limit" },
        ["limiter_selected"] = new[] { "Tanlangan ilova", "Выбранное приложение", "Selected app" },
        ["limiter_none"] = new[] { "Jadvaldan ilovani tanlang", "Выберите приложение в таблице", "Select an app in the table" },
        ["period_day"] = new[] { "Kun", "День", "Day" },
        ["period_week"] = new[] { "Hafta", "Неделя", "Week" },
        ["period_month"] = new[] { "Oy", "Месяц", "Month" },
        ["limiter_quota"] = new[] { "Kvota (jami trafik)", "Квота (общий трафик)", "Quota (total traffic)" },
        ["limiter_empty_hint"] = new[] { "bo'sh = cheklovsiz", "пусто = без ограничения", "empty = no limit" },
        ["limiter_cap"] = new[] { "Yuborish tezligi chegarasi (KB/s)", "Лимит скорости отправки (КБ/с)", "Upload speed cap (KB/s)" },
        ["limiter_apply"] = new[] { "Qo'llash", "Применить", "Apply" },
        ["limiter_remove"] = new[] { "Cheklovni olib tashlash", "Снять ограничение", "Remove limit" },
        ["limiter_unblock"] = new[] { "Blokdan chiqarish", "Разблокировать", "Unblock" },
        ["limiter_blocked"] = new[] { "Bloklangan", "Заблокировано", "Blocked" },
        ["limiter_no_path"] = new[] { "Bu ilovaning yo'li noma'lum, shuning uchun cheklov qo'yib bo'lmaydi.", "Путь к этому приложению неизвестен, поэтому ограничение задать нельзя.", "The path of this app is unknown, so a limit cannot be set." },
        ["limiter_saved"] = new[] { "Cheklov saqlandi", "Ограничение сохранено", "Limit saved" },
        ["limiter_invalid"] = new[] { "Qiymat noto'g'ri", "Неверное значение", "Invalid value" },
        ["speed_title"] = new[] { "Internet tezligini tekshirish", "Проверка скорости интернета", "Internet speed test" },
        ["speed_start"] = new[] { "Boshlash", "Начать", "Start" },
        ["speed_stop"] = new[] { "To'xtatish", "Остановить", "Stop" },
        ["speed_again"] = new[] { "Qayta tekshirish", "Проверить снова", "Test again" },
        ["speed_phase_ping"] = new[] { "Ping o'lchanmoqda…", "Измерение пинга…", "Measuring ping…" },
        ["speed_phase_down"] = new[] { "Yuklab olish tezligi…", "Скорость загрузки…", "Download speed…" },
        ["speed_phase_up"] = new[] { "Yuborish tezligi…", "Скорость отправки…", "Upload speed…" },
        ["speed_done"] = new[] { "Tayyor", "Готово", "Done" },
        ["speed_failed"] = new[] { "Test bajarilmadi. Internet ulanishini tekshiring.", "Не удалось выполнить тест. Проверьте подключение к интернету.", "The test failed. Check your internet connection." },
        ["speed_note"] = new[] { "Test Cloudflare serverlariga ulanadi va ikki bosqichning har birida taxminan 8 soniya ma'lumot uzatadi (trafik sarflanadi).", "Тест подключается к серверам Cloudflare и около 8 секунд на каждом из двух этапов передаёт данные (расходует трафик).", "The test connects to Cloudflare servers and transfers data for about 8 seconds in each of two phases (it uses data)." },
        ["ip_title"] = new[] { "IP manzillar", "IP-адреса", "IP addresses" },
        ["ip_local"] = new[] { "Mahalliy IP", "Локальный IP", "Local IP" },
        ["ip_global"] = new[] { "Global IP", "Глобальный IP", "Global IP" },
        ["ip_gateway"] = new[] { "Shlyuz", "Шлюз", "Gateway" },
        ["ip_adapter"] = new[] { "Tarmoq adapteri", "Сетевой адаптер", "Network adapter" },
        ["ip_country"] = new[] { "Mamlakat", "Страна", "Country" },
        ["ip_isp"] = new[] { "Provayder", "Провайдер", "Provider" },
        ["ip_refresh"] = new[] { "Yangilash", "Обновить", "Refresh" },
        ["ip_loading"] = new[] { "Aniqlanmoqda…", "Определяется…", "Detecting…" },
        ["ip_unknown"] = new[] { "Aniqlanmadi", "Не определён", "Not detected" },
        ["ip_privacy"] = new[] { "Global IP faqat shu bo'lim ochilganda yoki «Yangilash» bosilganda ipwho.is xizmatidan so'raladi.", "Глобальный IP запрашивается у сервиса ipwho.is только при открытии раздела или нажатии «Обновить».", "The global IP is requested from ipwho.is only when this section is opened or Refresh is pressed." },
        ["set_pin"] = new[] { "Joylashtirish usuli", "Способ закрепления", "Pin mode" },
        ["pin_embedded"] = new[] { "Panelga o'rnatish (soat kabi)", "Встроить в панель (как часы)", "Embed in taskbar (like the clock)" },
        ["pin_overlay"] = new[] { "Panel ustida", "Поверх панели", "Overlay" },
        ["set_pin_hint"] = new[] { "O'rnatish usuli vidjetni vazifalar panelining o'ziga yopishtiradi. Ko'rinmasa, «Panel ustida» ni tanlang yoki tray menyusidan almashtiring.", "Встроенный режим закрепляет виджет в самой панели задач. Если виджет не виден, выберите «Поверх панели» или переключите режим в меню в трее.", "Embedded mode pins the widget into the taskbar itself. If it is not visible, choose Overlay or switch it from the tray menu." },
        ["set_offset"] = new[] { "Joy siljishi", "Смещение", "Position offset" },
        ["set_admin"] = new[] { "Administrator rejimi", "Режим администратора", "Administrator mode" },
        ["set_admin_on"] = new[] { "Yoqilgan: ilova/sayt monitoringi va NetLimiter ishlaydi", "Включён: работают мониторинг приложений/сайтов и NetLimiter", "On: per-app/site monitoring and NetLimiter are available" },
        ["set_admin_off"] = new[] { "O'chiq: faqat umumiy trafik. Qo'shimcha imkoniyatlar uchun administrator sifatida ishga tushiring.", "Выключен: только общий трафик. Для дополнительных функций запустите от имени администратора.", "Off: total traffic only. Run as administrator for the extra features." },
        ["set_clear_limits"] = new[] { "Barcha cheklovlarni tizimdan olib tashlash", "Снять все ограничения в системе", "Remove all limits from the system" },
        ["set_reset_apps"] = new[] { "Ilova va sayt statistikasini tozalash", "Очистить статистику приложений и сайтов", "Clear app and site statistics" },


        // ---- 1.4 ----
        ["range_30m"] = new[] { "30 daqiqa", "30 мин", "30 min" },
        ["range_1h"] = new[] { "1 soat", "1 ч", "1 h" },
        ["range_5h"] = new[] { "5 soat", "5 ч", "5 h" },
        ["range_12h"] = new[] { "12 soat", "12 ч", "12 h" },
        ["range_24h"] = new[] { "24 soat", "24 ч", "24 h" },


        // ---- 1.4: ping ----
        ["ping_title"] = new[] { "Ping", "Пинг", "Ping" },
        ["ping_hint"] = new[] { "Katakni bosing: batafsil ma'lumot. O'ng tugma: manzilni o'zgartirish yoki joyini almashtirish.", "Нажмите на плитку для подробностей. Правая кнопка: изменить адрес или переставить.", "Click a tile for details. Right-click: edit the address or move it." },
        ["ping_time"] = new[] { "Borish-kelish vaqti (min / o'rt / maks)", "Время отклика (мин / сред / макс)", "Round-trip time (min / avg / max)" },
        ["ping_hops"] = new[] { "Marshrutdagi tugunlar (hop)", "Узлов в маршруте (хопов)", "Hop count" },
        ["ping_loss"] = new[] { "Yo'qotilgan paketlar", "Потери пакетов", "Packet loss" },
        ["ping_distance"] = new[] { "Taxminiy masofa", "Примерное расстояние", "Approx. distance" },
        ["ping_unavailable"] = new[] { "Mavjud emas", "Недоступно", "Unavailable" },
        ["ping_method_tcp"] = new[] { "ICMP bloklangan: TCP ulanish vaqti o'lchandi.", "ICMP заблокирован: измерено время TCP-соединения.", "ICMP is blocked: TCP connect time was measured." },
        ["ping_anycast_note"] = new[] { "Yirik platformalar ko'p serverlar orqali ishlaydi, shuning uchun masofa taxminiy.", "Крупные платформы работают через множество серверов, поэтому расстояние приблизительное.", "Large platforms use many servers, so the distance is approximate." },
        ["tile_edit"] = new[] { "Manzilni o'zgartirish…", "Изменить адрес…", "Edit address…" },
        ["tile_left"] = new[] { "Oldinga surish", "Сдвинуть раньше", "Move earlier" },
        ["tile_right"] = new[] { "Orqaga surish", "Сдвинуть позже", "Move later" },
        ["tile_reset"] = new[] { "Ro'yxatni asl holiga qaytarish", "Сбросить список", "Reset the list" },
        ["tile_name"] = new[] { "Nomi", "Название", "Name" },
        ["tile_host"] = new[] { "Manzil (sayt yoki IP)", "Адрес (сайт или IP)", "Address (site or IP)" },
        ["tile_invalid"] = new[] { "Manzil noto'g'ri", "Неверный адрес", "Invalid address" },
        ["dlg_ok"] = new[] { "OK", "OK", "OK" },
        ["dlg_cancel"] = new[] { "Bekor qilish", "Отмена", "Cancel" },


        // ---- 1.4: NetLimiter ----
        ["limiter_down_cap"] = new[] { "Yuklab olish tezligi chegarasi", "Лимит скорости загрузки", "Download speed cap" },
        ["limiter_up_cap"] = new[] { "Yuborish tezligi chegarasi", "Лимит скорости отправки", "Upload speed cap" },
        ["limiter_timer"] = new[] { "Qo'llash muddati (taymer)", "Срок действия (таймер)", "Apply timer" },
        ["timer_always"] = new[] { "Doimiy", "Постоянно", "Always" },
        ["timer_3h"] = new[] { "3 soat", "3 ч", "3 h" },
        ["limiter_down_note"] = new[] { "Yuklab olish chegarasi taxminiy: ilova qisqa muddatga to'xtatib turiladi, oynasi bir lahza qotishi mumkin. Tizim jarayonlari cheklanmaydi.", "Ограничение загрузки приблизительное: приложение кратковременно приостанавливается, его окно может на миг зависать. Системные процессы не ограничиваются.", "The download cap is approximate: the app is briefly paused, so its window may stutter. System processes are never limited." },


        // ---- 1.4: sozlamalar bo'limlari ----
        ["set_sec_indicator"] = new[] { "Trafik indikatori", "Индикатор трафика", "Traffic indicator" },
        ["set_sec_position"] = new[] { "Joylashuv va o'lcham", "Положение и размер", "Position and size" },
        ["set_sec_glow"] = new[] { "Podsvetka (yaltirash)", "Подсветка (свечение)", "Backlight (glow)" },
        ["set_sec_general"] = new[] { "Umumiy", "Общие", "General" },
        ["set_layout"] = new[] { "Ko'rinish turi", "Вид индикатора", "Indicator layout" },
        ["layout_stacked"] = new[] { "Ustma-ust", "Друг под другом", "Stacked" },
        ["layout_side"] = new[] { "Yonma-yon", "Рядом", "Side by side" },
        ["layout_downmain"] = new[] { "Yuklab olish asosiy", "Загрузка крупно", "Download emphasized" },
        ["layout_upmain"] = new[] { "Yuborish asosiy", "Отправка крупно", "Upload emphasized" },
        ["layout_graph"] = new[] { "Faqat grafik", "Только график", "Graph only" },
        ["layout_gauges"] = new[] { "Spidometrlar", "Спидометры", "Gauges" },
        ["set_widget_style"] = new[] { "Indikator uslubi", "Стиль индикатора", "Indicator style" },
        ["set_widget_theme"] = new[] { "Indikator rejimi", "Режим индикатора", "Indicator mode" },
        ["widget_theme_follow"] = new[] { "Interfeysga ergashish", "Как интерфейс", "Follow interface" },
        ["set_scale"] = new[] { "O'lcham (masshtab)", "Масштаб", "Scale" },
        ["set_lock"] = new[] { "O'lchamni qulflash", "Заблокировать размер", "Lock size" },
        ["set_lock_hint"] = new[] { "Yoqilsa, o'lchamni tasodifan o'zgartirib bo'lmaydi (Ctrl + sichqoncha g'ildiragi ham ishlamaydi).", "Если включено, размер нельзя изменить случайно (Ctrl + колесо мыши тоже не работает).", "When on, the size cannot be changed by accident (Ctrl + mouse wheel is disabled too)." },
        ["set_autofit"] = new[] { "Panelga avtomatik moslash", "Автоподгонка под панель", "Auto-fit to taskbar" },
        ["set_autofit_hint"] = new[] { "Indikator vazifalar paneliga sig'masa, o'zi kichrayadi.", "Если индикатор не помещается на панели, он уменьшается автоматически.", "If the indicator does not fit the taskbar, it shrinks automatically." },
        ["set_glow"] = new[] { "Yaltirash (podsvetka)", "Свечение (подсветка)", "Glow (backlight)" },
        ["set_glow_hint"] = new[] { "Yozuv va grafik atrofida yorug' nur.", "Свет вокруг текста и графика.", "A soft light around the text and graph." },
        ["set_glow_intensity"] = new[] { "Yorqinlik", "Яркость", "Intensity" },
        ["set_glow_color"] = new[] { "Yaltirash rangi", "Цвет свечения", "Glow color" },
        ["glow_auto"] = new[] { "Avto", "Авто", "Auto" },
        ["set_stats_unit"] = new[] { "Statistika birligi", "Единица статистики", "Statistics unit" },
        ["set_site_icons"] = new[] { "Sayt ikonkalarini yuklash", "Загружать значки сайтов", "Load site icons" },
        ["set_site_icons_hint"] = new[] { "Ikonka saytning o'zidan olinadi (sayt/favicon.ico) va kompyuterda saqlanadi. O'chirilsa, harfli belgi ko'rsatiladi.", "Значок берётся с самого сайта (сайт/favicon.ico) и сохраняется на компьютере. Если выключить, показывается буква.", "The icon is taken from the site itself (site/favicon.ico) and cached on this computer. When off, a letter badge is shown." },


        // ---- 1.4.1 ----
        ["tile_add"] = new[] { "Qo'shish", "Добавить", "Add" },
        ["tile_clear"] = new[] { "Katakni tozalash", "Очистить ячейку", "Clear slot" },


        // ---- 1.4.1: grafik uslubi, ikonka ----
        ["set_smooth"] = new[] { "Silliq grafik chiziqlari", "Плавные линии графиков", "Smooth graph lines" },
        ["set_smooth_hint"] = new[] { "Yoqilsa, grafiklar egri (silliq), o'chirilsa burchakli chiziq bilan chiziladi. Jonli sahifa, statistika va indikatorga ta'sir qiladi.", "Если включено, графики рисуются плавной кривой, иначе ломаной линией. Влияет на страницу «Онлайн», статистику и индикатор.", "When on, graphs are drawn as smooth curves, otherwise as angular lines. Affects Live, Statistics and the indicator." },
        ["set_icon_service"] = new[] { "Yuqori aniqlikdagi ikonka xizmati", "Сервис значков высокого разрешения", "High-resolution icon service" },
        ["set_icon_service_hint"] = new[] { "Saytning o'zida yaxshi ikonka bo'lmasa, aniq ikonka olish uchun faqat domen nomi tashqi xizmatga (Google) yuboriladi.", "Если на самом сайте нет хорошего значка, для чёткого значка во внешний сервис (Google) отправляется только имя домена.", "If the site has no good icon, only the domain name is sent to an external service (Google) to get a sharp icon." },


        // ---- 1.4.1: NetLimiter ----
        ["timer_custom"] = new[] { "Boshqa", "Свой", "Custom" },
        ["unit_min"] = new[] { "daq", "мин", "min" },
        ["unit_h"] = new[] { "soat", "ч", "h" },
        ["unit_d"] = new[] { "kun", "дн", "d" },
        ["limiter_block"] = new[] { "Bloklash", "Заблокировать", "Block app" },
        ["bl_title"] = new[] { "Blocklist", "Блок-лист", "Blocklist" },
        ["bl_empty"] = new[] { "Bloklangan ilova yo'q.", "Заблокированных приложений нет.", "No blocked apps." },


        // ---- 1.4.1: grafik kengligi ----
        ["set_graph_width_reset"] = new[] { "Grafik kengligini avtomatik qilish", "Вернуть автоширину графика", "Reset graph width to auto" },
        ["set_graph_width_hint"] = new[] { "Indikator grafigini chekkasidan sudrab cho'zing: raqamlar o'lchami o'zgarmaydi, grafik ko'proq vaqtni ko'rsatadi.", "Потяните график индикатора за край: размер цифр не меняется, график показывает больше времени.", "Drag the indicator graph by its edge: digit size stays the same, the graph shows more time." },

        ["tray_toggle"] = new[] { "Vidjetni ko'rsatish / yashirish", "Показать / скрыть виджет", "Show / hide widget" },
        ["tray_exit"] = new[] { "Chiqish", "Выход", "Exit" },

        // ---- 2.0: Ulanishlar, Kill Switch, Diagnostika ----
        ["nav_connections"] = new[] { "Ulanishlar", "Соединения", "Connections" },
        ["tray_kill_switch"] = new[] { "Tarmoq Kill Switch", "Kill Switch сети", "Network Kill Switch" },
        ["conn_title"] = new[] { "Faol tarmoq ulanishlari", "Активные сетевые соединения", "Active Network Connections" },
        ["conn_search"] = new[] { "Jarayon, IP yoki port qidirish...", "Поиск процесса, IP или порта...", "Search process, IP or port..." },
        ["conn_all"] = new[] { "Barchasi", "Все", "All" },
        ["conn_refresh"] = new[] { "Yangilash", "Обновить", "Refresh" },
        ["conn_export"] = new[] { "CSV eksport", "Экспорт CSV", "Export CSV" },
        ["conn_close"] = new[] { "Ulanishni yopish", "Закрыть соединение", "Close Connection" },
        ["conn_close_short"] = new[] { "Yopish", "Закрыть", "Close" },
        ["conn_col_proto"] = new[] { "Proto", "Прото", "Proto" },
        ["conn_col_app"] = new[] { "Ilova", "Приложение", "App" },
        ["conn_col_pid"] = new[] { "PID", "PID", "PID" },
        ["conn_col_local"] = new[] { "Mahalliy manzil", "Локальный адрес", "Local Endpoint" },
        ["conn_col_remote"] = new[] { "Tashqi manzil", "Удалённый адрес", "Remote Endpoint" },
        ["conn_col_state"] = new[] { "Holat", "Состояние", "State" },
        ["conn_col_action"] = new[] { "Amal", "Действие", "Action" },
        ["conn_empty"] = new[] { "Mos ulanish topilmadi", "Соединения не найдены", "No matching connections" },

        // ---- 2.1: NetLimiter 2.1 + Live Update ----
        ["limiter_profile"] = new[] { "Profil", "Профиль", "Profile" },
        ["limiter_kill_switch"] = new[] { "Kill Switch", "Kill Switch", "Kill Switch" },
        ["limiter_ask"] = new[] { "So'rab ulash", "Спрашивать", "Ask-to-Connect" },
        ["limiter_engine_wd"] = new[] { "Dvigatel: WinDivert 2.2 (faol, ravon)", "Движок: WinDivert 2.2 (активен, плавный)", "Engine: WinDivert 2.2 (active, smooth)" },
        ["limiter_engine_fallback"] = new[] { "Dvigatel: Zaxira rejim (WinDivert o'chiq)", "Движок: Резервный режим (WinDivert выкл.)", "Engine: Fallback mode (WinDivert off)" },
        ["set_updates"] = new[] { "Yangilanishlar (Live Update)", "Обновления (Live Update)", "Updates (Live Update)" },
        ["set_auto_update"] = new[] { "Avtomatik yangilanish (GitHub)", "Автоматическое обновление (GitHub)", "Automatic updates (GitHub)" },
        ["set_auto_update_hint"] = new[] { "Yangi versiya chiqqanda dasturni o'chirmasdan, ishlab turgan holatda avtomatik yangilaydi.", "При выходе новой версии обновляет программу на лету без удаления и переустановки.", "Updates the app in-place without uninstall/reinstall when a new release is pushed." },
        ["set_check_update"] = new[] { "Yangilanishni tekshirish", "Проверить обновления", "Check for updates" },
        ["set_apply_update"] = new[] { "Hozir yangilash", "Обновить сейчас", "Update now" },
        ["upd_checking"] = new[] { "Tekshirilmoqda...", "Проверка...", "Checking..." },
        ["upd_uptodate"] = new[] { "Eng oxirgi versiya o'rnatilgan", "Установлена последняя версия", "You are up to date" },
        ["upd_available"] = new[] { "Yangi versiya mavjud", "Доступна новая версия", "New version available" },
        ["upd_applying"] = new[] { "Yangilanish yuklanmoqda va qo'llanmoqda...", "Загрузка и применение обновления...", "Downloading and applying live update..." },
        ["upd_error"] = new[] { "Yangilanishni tekshirib bo'lmadi", "Не удалось проверить обновления", "Update check failed" },

        // ---- 2.3: Infografika ----
        ["chart_line"] = new[] { "Chiziq", "Линия", "Line" },
        ["chart_bars"] = new[] { "Ustun", "Столбцы", "Bars" },
        ["chart_hourly"] = new[] { "24 soat", "24 ч", "24h" },
        ["chart_calendar"] = new[] { "Kalendar", "Календарь", "Calendar" },
        ["stats_mix"] = new[] { "Trafik nisbati", "Доля трафика", "Traffic mix" },

        // ---- 2.4: Interaktiv funksiyalar (1-12) ----
        ["plan_title"] = new[] { "Tarif rejasi", "Тарифный план", "Data plan" },
        ["plan_off"] = new[] { "O'chiq (sozlash uchun bosing)", "Выкл. (нажмите для настройки)", "Off (click to configure)" },
        ["plan_edit"] = new[] { "Sozlash", "Настроить", "Configure" },
        ["plan_days_left"] = new[] { "{0} kun qoldi", "осталось {0} дн.", "{0}d left" },
        ["plan_limit_gb"] = new[] { "Oylik limit (GB, 0 = o'chirish)", "Месячный лимит (ГБ, 0 = выкл.)", "Monthly limit (GB, 0 = disable)" },
        ["plan_bill_day"] = new[] { "Hisob-kitob kuni (1-28)", "День расчёта (1-28)", "Billing day (1-28)" },
        ["uptime_title"] = new[] { "Internet barqarorligi", "Стабильность сети", "Internet uptime" },
        ["uptime_online"] = new[] { "Onlayn", "Онлайн", "Online" },
        ["uptime_offline"] = new[] { "Uzilgan", "Офлайн", "Offline" },
        ["uptime_outages"] = new[] { "Uzilishlar: {0}", "Сбоев: {0}", "Outages: {0}" },
        ["uptime_no_outages"] = new[] { "Uzilish qayd etilmagan", "Сбоев не зафиксировано", "No outages recorded" },
        ["hourly_hint"] = new[] { "Kunlik 24 soatlik sarf ({0})", "Почасовой расход за {0}", "Hourly breakdown for {0}" },
        ["apps_search"] = new[] { "Ilova yoki sayt qidirish...", "Поиск приложения или сайта...", "Search app or site..." },
        ["apps_top5"] = new[] { "Top-5 ulush", "Топ-5 доля", "Top-5 share" },
        ["apps_no_sites"] = new[] { "Bu ilova uchun domenlar hali aniqlanmagan", "Домены для этого приложения пока не определены", "No domains recorded for this app yet" },
        ["limiter_slider_hint"] = new[] { "Tezkor slayder (surib o'zgartiring)", "Быстрый ползунок", "Quick slider" },
        ["limiter_live_graph"] = new[] { "Jonli tezlik (tanlangan ilova)", "Скорость в реальном времени", "Live app speed" },
        ["sched_title"] = new[] { "Vaqtbay avtomatik profillar", "Расписание профилей", "Scheduled profiles" },
        ["sched_empty"] = new[] { "Jadval qoidasi yo'q (masalan: 09:00–18:00 Work).", "Правил расписания нет (напр.: 09:00–18:00 Work).", "No schedules yet (e.g., 09:00–18:00 Work)." },
        ["sched_add"] = new[] { "Qo'shish", "Добавить", "Add" },
        ["sched_del"] = new[] { "O'chirish", "Удалить", "Delete" },
        ["conn_block_app"] = new[] { "Ilovani bloklash", "Заблокировать приложение", "Block app" },
        ["conn_open_limiter"] = new[] { "NetLimiter da ochish", "Открыть в NetLimiter", "Open in NetLimiter" },
        ["conn_geoip"] = new[] { "IP manzilini aniqlash", "Определить страну IP", "Lookup IP location" },
        ["conn_geoip_lan"] = new[] { "Mahalliy tarmoq (LAN)", "Локальная сеть (LAN)", "Local network (LAN)" },
        ["speed_history"] = new[] { "Testlar tarixi", "История тестов", "Test history" },
        ["speed_history_empty"] = new[] { "Hali saqlangan test yo'q", "Сохранённых тестов пока нет", "No saved tests yet" },
        ["speed_clear_hist"] = new[] { "Tarixni tozalash", "Очистить историю", "Clear history" },
        ["cmd_placeholder"] = new[] { "Sahifa, amal yoki ilova qidirish... (Ctrl+K)", "Поиск страницы, действия или приложения... (Ctrl+K)", "Search page, action, or app... (Ctrl+K)" },
        ["cmd_shortcut"] = new[] { "Qidirish  Ctrl+K", "Поиск  Ctrl+K", "Search  Ctrl+K" },
        ["ask_title"] = new[] { "Tarmoqqa ulanish so'rovi", "Запрос выхода в сеть", "Connection request" },
        ["ask_allow"] = new[] { "Ruxsat berish", "Разрешить", "Allow" },
        ["ask_once"] = new[] { "1 marta", "1 раз", "Once" },
        ["ask_block"] = new[] { "Bloklash", "Блокировать", "Block" },
        ["spike_title"] = new[] { "Katta trafik sakrashi!", "Резкий скачок трафика!", "High traffic spike!" },
        ["spike_limit"] = new[] { "1 MB/s cheklash", "Лимит 1 МБ/с", "Limit 1 MB/s" },
        ["spike_dismiss"] = new[] { "Yopish", "Закрыть", "Dismiss" },
        ["fly_top_apps"] = new[] { "Faol ilovalar", "Активные приложения", "Active apps" },
        ["fly_dashboard"] = new[] { "Boshqaruv paneli", "Панель управления", "Dashboard" },

        // ---- 3.0: DNS Shield (AdBlocker), Interaktiv Grafik, Traffic Flow, Sidebar & Share Card ----
        ["nav_shield"] = new[] { "DNS Qalqon", "DNS Щит", "DNS Shield" },
        ["nav_toggle_sidebar"] = new[] { "Menyuni yig'ish / yoyish", "Свернуть / развернуть меню", "Collapse / expand sidebar" },

        ["shield_title"] = new[] { "DNS Qalqon & Reklama Blokeri", "DNS Щит и Блокировщик рекламы", "DNS Shield & AdBlocker" },
        ["shield_kernel_active"] = new[] { "Kernel WinDivert faol", "Ядро WinDivert активно", "Kernel WinDivert active" },
        ["shield_kernel_idle"] = new[] { "Himoya tayyor", "Защита готова", "Protection ready" },
        ["shield_admin_hint"] = new[] { "Xizmat / Admin kerak", "Нужна служба / Админ", "Service / Admin required" },
        ["shield_update_lists"] = new[] { "Ro'yxatlarni yangilash", "Обновить фильтры", "Update filter lists" },
        ["shield_clear_stats"] = new[] { "Statistikani tozalash", "Сбросить статистику", "Clear stats" },
        ["shield_status_on"] = new[] { "Himoya yoqilgan", "Защита включена", "Protection active" },
        ["shield_status_off"] = new[] { "Himoya o'chirilgan", "Защита отключена", "Protection paused" },
        ["shield_rules_unit"] = new[] { "ta domen qoidasi", "доменов в фильтрах", "domain rules active" },
        ["shield_updating"] = new[] { "Onlayn filtrlar yuklanmoqda...", "Загрузка онлайн-фильтров...", "Downloading online filter lists..." },
        ["shield_last_upd"] = new[] { "Yangilangan", "Обновлено", "Updated" },
        ["shield_builtin_ready"] = new[] { "Ichki baza tayyor — onlayn ro'yxatni yuklashingiz mumkin", "Встроенная база готова — можно обновить списки", "Built-in database ready — update lists for 50k+ rules" },
        ["shield_sni"] = new[] { "HTTPS TLS SNI + RST", "HTTPS TLS SNI + RST", "HTTPS TLS SNI + RST" },
        ["shield_quic"] = new[] { "QUIC (UDP:443) Killer", "QUIC (UDP:443) Killer", "QUIC (UDP:443) Killer" },
        ["shield_doh_kill"] = new[] { "DoH / DoT Bypass Killer", "Блок DoH / DoT обхода", "DoH / DoT Bypass Killer" },
        ["shield_cname_http"] = new[] { "CNAME Cloaking + HTTP:80", "CNAME Cloaking + HTTP:80", "CNAME Cloaking + HTTP:80" },
        ["shield_ext_title"] = new[] { "Browser Ad-Terminator (Istalgan brauzer)", "Browser Ad-Terminator (Любой браузер)", "Browser Ad-Terminator (Any browser)" },
        ["shield_ext_hint"] = new[] { "YouTube, Yandex Direct, popunder va bo'sh reklama bloklarini yo'qotish uchun brauzeringizni tanlang -> Developer Mode -> Load unpacked.", "Выберите браузер для удаления рекламы YouTube, Яндекс Директ и попандеров -> Режим разработчика -> Загрузить распакованное.", "Click your browser to remove YouTube ads, Yandex Direct, popunders & blank slots -> Developer Mode -> Load unpacked." },
        ["shield_ext_copy"] = new[] { "Yo'lni nusxalash", "Копировать путь", "Copy path" },
        ["shield_ext_folder"] = new[] { "Papkani ochish", "Открыть папку", "Open folder" },
        ["shield_ext_copied"] = new[] { "Papka yo'li nusxalandi", "Путь к папке скопирован", "Extension path copied" },
        ["shield_hunter_ph"] = new[] { "Ad-Hunter sinovi: istalgan domenni yozing (masalan: x9k2m7q1.adpop.xyz)", "Тест Ad-Hunter: введите любой домен (напр.: x9k2m7q1.adpop.xyz)", "Ad-Hunter sandbox: test any domain (e.g., x9k2m7q1.adpop.xyz)" },
        ["shield_hunter_test"] = new[] { "Tekshirish", "Проверить", "Hunt" },

        ["shield_tab_protect"] = new[] { "Himoya & Oqim", "Защита и Поток", "Protection & Stream" },
        ["shield_tab_filters"] = new[] { "URL-Filtr & Custom URL", "URL-Фильтр и Списки", "URL Filter & Lists" },
        ["shield_tab_analytics"] = new[] { "Maxsus Statistika", "Статистика Щита", "Shield Analytics" },
        ["shield_tab_browser"] = new[] { "Brauzer & DNS", "Браузер и DNS", "Browser & DNS" },

        ["shield_antibanner"] = new[] { "Anti-Banner", "Анти-Баннер", "Anti-Banner" },
        ["shield_antibanner_desc"] = new[] { "Banner, tizer, popunder va bo'sh joylarni tozalash", "Удаление баннеров, тизеров и попандеров", "Blocks banners, teasers & popups" },
        ["shield_urlfilter"] = new[] { "URL-Filtr", "URL-Фильтр", "URL Filter" },
        ["shield_url_active"] = new[] { "ta faol URL qoida", "активных URL-правил", "active URL rules" },
        ["shield_antiporn"] = new[] { "Aqlli Anti-Porn", "Умный Анти-Порно", "Smart Anti-Porn" },
        ["shield_safesearch"] = new[] { "Majburiy SafeSearch (Google/Yandex/Bing)", "Принудительный SafeSearch (Google/Yandex/Bing)", "Enforce SafeSearch (Google/Yandex/Bing)" },

        ["shield_url_rules_title"] = new[] { "URL-Filtr qoidalari (Wildcard)", "Правила URL-фильтра (Wildcard)", "URL-Filter Rules (Wildcard)" },
        ["shield_url_rules_hint"] = new[] { "HTTP yo'llar va brauzer so'rovlarini * shabloni orqali bloklash (masalan: */ads/*, */banner/*, *yandex.ru/clck/*).", "Блокировка URL и путей через шаблон * (напр.: */ads/*, */banner/*, *yandex.ru/clck/*).", "Block HTTP paths & browser URLs with * wildcards (e.g., */ads/*, */banner/*)." },
        ["shield_custom_url_title"] = new[] { "Custom Filter URL (Tashqi ro'yxatlar)", "Custom Filter URL (Внешние списки)", "Custom Filter URLs (External lists)" },
        ["shield_custom_url_hint"] = new[] { "Istalgan Hosts, AdGuard (||dom^) yoki domen ro'yxati havolasini qo'shing — avtomatik yuklanadi va yangilanadi.", "Добавьте любую ссылку Hosts, AdGuard (||dom^) или списка доменов — загружается автоматически.", "Add any Hosts, AdGuard (||dom^), or domain list URL — downloaded & updated automatically." },
        ["shield_custom_url_empty"] = new[] { "Hozircha tashqi ro'yxat qo'shilmagan — yuqoridagi tugmalardan yoki o'z havolangizni qo'shing.", "Внешние списки пока не добавлены — используйте пресеты выше или вставьте ссылку.", "No custom filter URLs yet — use presets above or paste your own URL." },

        ["shield_stats_7day"] = new[] { "Oxirgi 7 kunlik bloklash dinamikasi", "Динамика блокировок за 7 дней", "7-Day Blocking Trend" },
        ["shield_stats_breakdown"] = new[] { "Modullar bo'yicha ulush", "Распределение по модулям", "Module Breakdown" },
        ["shield_stats_apps"] = new[] { "Ilovalar bo'yicha bloklanganlar", "Блокировки по приложениям", "Blocked by App" },

        ["shield_view_simple"] = new[] { "Umumiy", "Общий", "Simple" },
        ["shield_view_pro"] = new[] { "Kengaytirilgan", "Расширенный", "Advanced" },
        ["shield_levels_title"] = new[] { "Himoya darajasini tanlang (1 klik)", "Выберите уровень защиты (1 клик)", "Choose Protection Level (1 click)" },
        ["shield_lvl_light"] = new[] { "Asosiy", "Базовый", "Light" },
        ["shield_lvl_light_desc"] = new[] { "Yengil himoya: asosiy bannerlar va zararli saytlar.", "Лёгкая защита: основные баннеры и вредоносные сайты.", "Light shield: core banners and malware." },
        ["shield_lvl_balanced"] = new[] { "Kuchli", "Усиленный", "Balanced" },
        ["shield_lvl_balanced_desc"] = new[] { "Reklama, trekerlar, telemetriya va video pre-roll lar.", "Реклама, трекеры, телеметрия и видео прероллы.", "Ads, trackers, telemetry & video pre-rolls." },
        ["shield_lvl_terminator_desc"] = new[] { "Maksimal: 450k+ baza, Zero-Day Hunter, Translyatsiya Pre-Roll va DoH/QUIC.", "Максимум: 450k+ база, Zero-Day Hunter, Прероллы и блок DoH/QUIC.", "Maximum: 450k+ rules, Zero-Day Hunter, Stream Pre-Roll & DoH/QUIC." },
        ["shield_lvl_family"] = new[] { "Oila / Anti-Porn", "Семья / Анти-Порно", "Family / Anti-Porn" },
        ["shield_lvl_family_desc"] = new[] { "Terminator + Aqlli Anti-Porn (85k+ NSFW + AI) va majburiy SafeSearch.", "Terminator + Умный Анти-Порно (85k+ NSFW + AI) и SafeSearch.", "Terminator + Smart Anti-Porn (85k+ NSFW + AI) & SafeSearch." },
        ["shield_ext_hint_short"] = new[] { "Translyatsiya pre-roll (VAST/VPAID), YouTube va Yandex reklamalarini 100% yo'qotish uchun brauzeringizni bosing.", "Нажмите свой браузер для 100% удаления прероллов трансляций (VAST/VPAID), YouTube и Яндекс Директ.", "Click your browser to wipe out Livestream Pre-Rolls (VAST/VPAID), YouTube & Yandex ads." },
        ["shield_pro_modules"] = new[] { "Nozik sozlamalar (Kategoriyalar & Yadro himoyasi)", "Тонкие настройки (Категории и Защита ядра)", "Fine-Grained Controls (Categories & Kernel Armor)" },
        ["shield_blocked_today"] = new[] { "Bugun bloklangan", "Заблокировано сегодня", "Blocked today" },
        ["shield_of_queries"] = new[] { "jami so'rovlardan", "от всех запросов", "of all queries" },
        ["shield_saved_today"] = new[] { "Tejalgan trafik", "Сэкономлено трафика", "Traffic saved" },
        ["shield_saved_hint"] = new[] { "Reklama va trekerlarsiz", "Без рекламы и трекеров", "Ads & trackers stripped" },
        ["shield_queries_today"] = new[] { "DNS so'rovlar", "DNS-запросы", "DNS queries" },
        ["shield_queries_hint"] = new[] { "Real vaqtda tekshirilgan", "Проверено в реальном времени", "Inspected in real time" },
        ["shield_domains_short"] = new[] { "domen", "доменов", "domains" },

        ["shield_cat_ads"] = new[] { "Reklama (Ads)", "Реклама (Ads)", "Ads & Banners" },
        ["shield_cat_trackers"] = new[] { "Trekerlar", "Трекеры", "Trackers" },
        ["shield_cat_malware"] = new[] { "Zararli saytlar", "Вредоносные сайты", "Malware & Phishing" },
        ["shield_cat_telemetry"] = new[] { "Windows Telemetriya", "Телеметрия Windows", "Windows Telemetry" },
        ["shield_cat_social"] = new[] { "Ijtimoiy tarmoqlar", "Соцсети (Фокус)", "Social Media (Focus)" },
        ["shield_cat_adult"] = new[] { "18+ (Ota-ona nazorati)", "18+ (Родительский)", "Adult (Parental)" },

        ["shield_live_stream"] = new[] { "Jonli DNS & SNI oqimi", "Живой поток DNS и SNI", "Live DNS & SNI stream" },
        ["shield_filter_blocked"] = new[] { "Bloklangan", "Заблокировано", "Blocked" },
        ["shield_filter_allowed"] = new[] { "Ruxsat", "Разрешено", "Allowed" },
        ["shield_search_domain"] = new[] { "Domen, ilova yoki kategoriya qidirish...", "Поиск домена, приложения или категории...", "Search domain, app, or category..." },
        ["shield_stream_empty"] = new[] { "Hozircha DNS so'rovlar qayd etilmadi. Brauzer yoki ilova ochilganda bu yerda jonli ko'rinadi.", "DNS-запросов пока нет. Как только откроете сайт или приложение, они появятся здесь.", "No DNS queries captured yet. Browse or open apps to see live filtering here." },
        ["shield_top_blocked"] = new[] { "Eng ko'p bloklangan", "Топ заблокированных", "Top blocked domains" },
        ["shield_no_blocks_yet"] = new[] { "Hali bloklangan domenlar yo'q", "Заблокированных доменов пока нет", "No blocked domains yet" },
        ["shield_custom_rules"] = new[] { "Shaxsiy qoidalar", "Свои правила", "Custom rules" },
        ["shield_btn_block"] = new[] { "Bloklash", "Блокировать", "Block" },
        ["shield_btn_allow"] = new[] { "Ruxsat", "Разрешить", "Allow" },
        ["shield_block_site"] = new[] { "DNS Qalqon bilan bloklash", "Заблокировать в DNS Щите", "Block in DNS Shield" },
        ["shield_site_blocked_msg"] = new[] { "DNS Qalqon qora ro'yxatiga qo'shildi", "Добавлен в чёрный список DNS Щита", "Added to DNS Shield blocklist" },

        ["shield_dns_title"] = new[] { "1-Klik Tezkor DNS Switcher & Benchmark", "Быстрый выбор DNS и тест скорости", "1-Click DNS Switcher & Benchmark" },
        ["shield_dns_hint"] = new[] { "Barcha tarmoq adapterlari uchun eng tezkor yoki reklama bloklovchi DNS ni tanlang.", "Выберите самый быстрый или блокирующий рекламу DNS для всех адаптеров.", "Pick the fastest or ad-blocking DNS server for all active adapters." },
        ["shield_dns_bench"] = new[] { "Tezlikni sinash", "Тест скорости DNS", "Benchmark DNS" },
        ["shield_dns_benching"] = new[] { "DNS serverlari tekshirilmoqda...", "Проверка задержки DNS...", "Benchmarking DNS servers..." },
        ["shield_dns_fastest"] = new[] { "Eng tezkor DNS", "Самый быстрый DNS", "Fastest DNS" },
        ["shield_dns_apply"] = new[] { "Qo'llash", "Применить", "Apply" },
        ["shield_dns_active"] = new[] { "Faol ✓", "Активен ✓", "Active ✓" },

        ["live_pause"] = new[] { "Pauza", "Пауза", "Pause" },
        ["live_resume"] = new[] { "Davom etish", "Продолжить", "Resume" },
        ["live_toggle_series"] = new[] { "Grafikda ko'rsatish / yashirish uchun bosing", "Нажмите, чтобы показать / скрыть на графике", "Click to toggle series visibility on graph" },
        ["conn_view_table"] = new[] { "Jadval", "Таблица", "Table" },
        ["conn_view_flow"] = new[] { "Oqim (Flow)", "Поток (Flow)", "Flow" },
        ["speed_copy_card"] = new[] { "Rasm nusxalash", "Копировать карточку", "Copy PNG Card" },
        ["speed_copied"] = new[] { "Nusxalandi!", "Скопировано!", "Copied!" },

        // ---- 4.0: Command Center, LAN Radar, AirDrop, Phone Remote, Cyber-Map, Night Watch, Automation ----
        ["nav_home"] = new[] { "Boshqaruv Markazi", "Центр управления", "Command Center" },
        ["nav_radar"] = new[] { "LAN & AirDrop", "LAN и AirDrop", "LAN & AirDrop" },
        ["nav_security"] = new[] { "Kiber & Avto", "Кибер и Авто", "Cyber & Auto" },
        ["tray_hud_mode"] = new[] { "Gaming HUD (Click-Through)", "Gaming HUD (Поверх игр)", "Gaming HUD (Click-Through)" },

        ["home_title"] = new[] { "Boshqaruv Markazi", "Центр управления", "Command Center" },
        ["home_health"] = new[] { "Tarmoq salomatligi", "Здоровье сети", "Network Health" },
        ["home_live_card"] = new[] { "Jonli tezlik & Prognoz", "Живая скорость и прогноз", "Live Speed & Forecast" },
        ["home_yesterday"] = new[] { "Kechagiga nisbatan", "К вчерашнему дню", "vs Yesterday" },
        ["home_forecast"] = new[] { "Oylik prognoz", "Прогноз на месяц", "Month-End Forecast" },
        ["home_vpn_title"] = new[] { "VPN Guard & Leak Test", "VPN Guard и тест утечек", "VPN Guard & Leak Test" },
        ["home_vpn_off"] = new[] { "VPN ulanmagan (Ochiq tarmoq)", "VPN не активен (Открытая сеть)", "VPN Disconnected (Direct)" },
        ["home_vpn_ks"] = new[] { "Avto VPN Kill Switch", "Авто VPN Kill Switch", "Auto VPN Kill Switch" },
        ["home_dns_leak"] = new[] { "DNS / IP Leak Test", "Тест утечки DNS / IP", "DNS / IP Leak Test" },
        ["home_focus_title"] = new[] { "Fokus & Digital Detox", "Фокус и Digital Detox", "Focus & Digital Detox" },
        ["home_focus_hint"] = new[] { "Taymer yoqilganda ijtimoiy tarmoqlar avtomatik bloklanadi", "Во время таймера соцсети автоматически блокируются", "Social media is auto-blocked while timer runs" },
        ["home_focus_done"] = new[] { "Fokus sessiyasi yakunlandi!", "Сессия фокуса завершена!", "Focus session complete!" },
        ["home_modules_title"] = new[] { "Tezkor Modullar (4.0)", "Быстрые модули (4.0)", "Quick Modules (4.0)" },

        ["radar_title"] = new[] { "LAN Radar, AirDrop & Telefon Paneli", "LAN Радар, AirDrop и Пульт с телефона", "LAN Radar, AirDrop & Phone Remote" },
        ["radar_tab_lan"] = new[] { "LAN & Wi-Fi Radar", "LAN и Wi-Fi Радар", "LAN & Wi-Fi Radar" },
        ["radar_tab_remote"] = new[] { "Telefon Paneli", "Пульт с телефона", "Phone Remote" },
        ["radar_scan"] = new[] { "Tarmoqni skanerlash", "Сканировать сеть", "Scan Network" },
        ["radar_scanning"] = new[] { "Skanerlanmoqda...", "Сканирование...", "Scanning..." },
        ["radar_map_title"] = new[] { "Interaktiv Tarmoq Xaritasi", "Интерактивная карта сети", "Interactive LAN Topology" },
        ["radar_device_info"] = new[] { "Qurilmani tanlang — WoL, ishonchlilik yoki portlarni tekshirish", "Выберите устройство — WoL, доверие или проверка портов", "Select a device for WoL, trust toggle, or port scan" },
        ["radar_trust"] = new[] { "Ishonchli deb belgilash", "Пометить доверенным", "Mark Trusted" },
        ["radar_trusted_ok"] = new[] { "Ishonchli ✓", "Доверенное ✓", "Trusted ✓" },
        ["radar_ports"] = new[] { "Portlarni tekshirish", "Сканировать порты", "Scan Ports" },
        ["radar_devices_list"] = new[] { "Aniqlangan qurilmalar", "Найденные устройства", "Discovered Devices" },
        ["radar_found"] = new[] { "ta qurilma", "устройств", "devices" },
        ["radar_unknown"] = new[] { "noma'lum", "неизвестных", "unknown" },
        ["radar_all_trusted"] = new[] { "barchasi ishonchli", "все доверенные", "all trusted" },
        ["radar_wifi_title"] = new[] { "Wi-Fi Kanal Tahlilchisi (Best Channel)", "Анализатор каналов Wi-Fi", "Wi-Fi Channel Analyzer" },
        ["radar_wifi_scan"] = new[] { "Wi-Fi skanerlash", "Сканировать Wi-Fi", "Scan Wi-Fi" },

        ["airdrop_title"] = new[] { "LAN AirDrop — Kompyuter ↔ Telefon", "LAN AirDrop — ПК ↔ Телефон", "LAN AirDrop — PC ↔ Phone" },
        ["airdrop_drop_hint"] = new[] { "Fayllarni shu yerga tashlang (Drag & Drop) yoki bosing", "Перетащите файлы сюда (Drag & Drop) или нажмите", "Drop files here (Drag & Drop) or click to browse" },
        ["airdrop_sub"] = new[] { "Kabelsiz, lokal Wi-Fi orqali maksimal tezlikda fayl almashing", "Обмен файлами без кабеля по локальному Wi-Fi на макс. скорости", "Transfer files wirelessly over local Wi-Fi at full LAN speed" },
        ["airdrop_open_dl"] = new[] { "Qabul papkasini ochish", "Открыть папку приёма", "Open Received Folder" },
        ["airdrop_shared_list"] = new[] { "Ulashilgan fayllar", "Общие файлы", "Shared Files" },

        ["remote_title"] = new[] { "Telefon Boshqaruv Paneli (WebHub)", "Панель управления с телефона (WebHub)", "Phone Remote Dashboard (WebHub)" },
        ["remote_hint"] = new[] { "Telefoningiz kamerasini QR kodga tuting — jonli tezlik, Kill Switch, Profillar va DNS Shield ni masofadan boshqaring.", "Наведите камеру телефона на QR-код — управляйте скоростью, Kill Switch, профилями и DNS Щитом.", "Scan the QR code with your phone to monitor live speed and control Kill Switch, Profiles & DNS Shield." },
        ["remote_copy_url"] = new[] { "Havolani nusxalash", "Копировать ссылку", "Copy URL" },
        ["remote_off_hint"] = new[] { "WebHub o'chiq — yoqsangiz shu yerda QR kod paydo bo'ladi", "WebHub выключен — включите для генерации QR-кода", "WebHub is off — enable to generate QR code" },

        ["sec_title"] = new[] { "Kiber-Xarita, Night Watch & Avtomatlashtirish", "Кибер-Карта, Night Watch и Автоматизация", "Cyber-Map, Night Watch & Automation" },
        ["sec_tab_geo"] = new[] { "Kiber-Xarita & GeoFirewall", "Кибер-Карта и GeoFirewall", "Cyber-Map & GeoFirewall" },
        ["sec_tab_auto"] = new[] { "Avtopilot & Qoidalar", "Автопилот и Правила", "Autopilot & Rules" },
        ["sec_geo_title"] = new[] { "Global Jonli Kiber-Xarita", "Глобальная живая Кибер-Карта", "Global Live Cyber-Map" },
        ["sec_geo_hint"] = new[] { "Chap klik: davlatdagi barcha ilova va sayt oqimlarini ko'rish · O'ng klik: GeoFirewall orqali bloklash/ruxsat · G'ildirak: Zoom", "ЛКМ: просмотр приложений и сайтов страны · ПКМ: блок/разрешение в GeoFirewall · Колесо: Zoom", "Left-click: inspect apps & sites for a country · Right-click: block/allow in GeoFirewall · Scroll: Zoom" },
        ["sec_geo_countries"] = new[] { "GeoFirewall davlatlari", "Страны GeoFirewall", "GeoFirewall Countries" },
        ["sec_watch_hint"] = new[] { "Shubhali portlar, Temp papkadagi exe lar va tungi trafik sizib chiqishini real vaqtda aniqlaydi.", "Обнаруживает подозрительные порты, запуск из Temp и ночные утечки трафика в реальном времени.", "Detects suspicious ports, Temp executables, and night upload spikes in real time." },
        ["sec_watch_empty"] = new[] { "Hozircha shubhali faollik aniqlanmadi — tarmoq toza ✓", "Подозрительной активности не обнаружено — сеть чиста ✓", "No anomalies detected — your network is clean ✓" },
        ["sec_autopilot_title"] = new[] { "Aqlli Avtopilot (Avtomatik profillar)", "Умный Автопилот (Авто-профили)", "Smart Autopilot (Auto-Profiles)" },
        ["sec_auto_empty"] = new[] { "Hozircha IF -> THEN qoidasi qo'shilmagan. Yuqoridan 1 klikda yarating.", "Правил IF -> THEN пока нет. Создайте правило выше в 1 клик.", "No IF -> THEN rules yet. Add one above in 1 click." },

        ["speed_diag_title"] = new[] { "1-Klik Tarmoq Shifokori & Vizual Traceroute", "Сетевой Доктор и Визуальный Traceroute", "1-Click Network Doctor & Visual Traceroute" },
        ["speed_doctor_btn"] = new[] { "Network Doctor", "Сетевой Доктор", "Network Doctor" },
        ["speed_doctor_running"] = new[] { "Tarmoq bosqichlari tekshirilmoqda...", "Проверка узлов сети...", "Diagnosing network path..." },
        ["speed_repair_btn"] = new[] { "DNS Flush / Tuzatish", "Сброс DNS / Починить", "DNS Flush / Repair" },
        ["speed_games_title"] = new[] { "O'yin Serverlari Ping Radari (Best Server)", "Радар игровых серверов (Лучший пинг)", "Game Server Ping Radar (Best Server)" },
        ["speed_games_scan"] = new[] { "Serverlarni sinash", "Проверить серверы", "Scan Game Servers" },
        ["speed_games_hint"] = new[] { "CS2, Dota 2, Valorant, PUBG, Telegram va Cloudflare serverlaridan eng past pinglisini topadi.", "Находит сервер с минимальным пингом для CS2, Dota 2, Valorant, PUBG, Telegram и Cloudflare.", "Finds the lowest-ping server across CS2, Dota 2, Valorant, PUBG, Telegram & Cloudflare." },

        ["stats_timetravel"] = new[] { "⏱ 24s Vaqt sayohati:", "⏱ 24ч Машина времени:", "⏱ 24h Time-Travel:" },
        ["limiter_priority"] = new[] { "Ustuvorlik yo'lagi (1 klik)", "Приоритет канала (1 клик)", "Priority Lane (1 click)" },

        // ---- 4.1: Jonli Trafik Jadvali (Extended Real-Time Monitor) ----
        ["nav_live_table"] = new[] { "Jonli Jadval", "Онлайн таблица", "Live Table" },
        ["lt_title"] = new[] { "Jonli Trafik Jadvali", "Онлайн таблица трафика", "Live Traffic Table" },
        ["lt_pause"] = new[] { "To'xtatish", "Пауза", "Pause" },
        ["lt_resume"] = new[] { "Davom ettirish", "Продолжить", "Resume" },
        ["lt_reset_session"] = new[] { "Sessiyani tozalash", "Сбросить сессию", "Reset session" },
        ["lt_top_consumer"] = new[] { "Eng faol manba", "Лидер трафика", "Top consumer" },
        ["lt_session_total"] = new[] { "Sessiya jami", "Итого за сессию", "Session total" },
        ["lt_active_apps_fmt"] = new[] { "Faol ilovalar: {0}", "Активных приложений: {0}", "Active apps: {0}" },
        ["lt_active_plats_fmt"] = new[] { "Faol platformalar: {0}", "Активных платформ: {0}", "Active platforms: {0}" },
        ["lt_scope_all"] = new[] { "Barchasi", "Все", "All" },
        ["lt_active_only"] = new[] { "Faqat faol", "Только активные", "Active only" },
        ["lt_search"] = new[] { "Ilova, platforma yoki domen qidirish...", "Поиск приложения, платформы или домена...", "Search app, platform, or domain..." },
        ["lt_col_trend"] = new[] { "Trend (24s)", "Тренд (24с)", "Trend (24s)" },
        ["lt_col_session"] = new[] { "Sessiya", "Сессия", "Session" },
        ["lt_kind_app"] = new[] { "Ilova", "Прил.", "App" },
        ["lt_kind_platform"] = new[] { "Platforma", "Платформа", "Platform" },
        ["lt_kind_site"] = new[] { "Sayt", "Сайт", "Site" },
        ["lt_block_short"] = new[] { "Blok", "Блок", "Block" },
        ["lt_unblock_short"] = new[] { "Ochish", "Снять", "Allow" },
        ["lt_shield_short"] = new[] { "Qalqon", "Щит", "Shield" },
        ["lt_shield_block"] = new[] { "DNS Qalqonda bloklash", "Блокировать в DNS Щите", "Block in DNS Shield" },
        ["lt_empty"] = new[] { "Hozircha mos jonli trafik yo'q", "Нет подходящего онлайн-трафика", "No matching live traffic yet" },

        // ---- 6.1: Net.Doctor (Tarmoq Diagnostika Klinikasi) ----
        ["nav_doctor"] = new[] { "Net.Doctor", "Net.Doctor", "Net.Doctor" },
        ["doc_title"] = new[] { "Net.Doctor — Tarmoq Shifokori", "Net.Doctor — Сетевой Доктор", "Net.Doctor — Network Clinic" },
        ["doc_subtitle"] = new[] { "6 bosqichli chuqur diagnostika, muammo manbasini aniqlash va 1-klik tarmoqni davolash markazi", "6-этапная глубокая диагностика, поиск первопричины и лечение сети в 1 клик", "6-stage deep diagnostics, root-cause detection, and 1-click network repair clinic" },
        ["doc_run_btn"] = new[] { "🩺 To'liq Diagnostika", "🩺 Полная Диагностика", "🩺 Run Full Checkup" },
        ["doc_copy_report"] = new[] { "📋 Hisobotni nusxalash", "📋 Копировать отчёт", "📋 Copy Report" },
        ["doc_ready_title"] = new[] { "Tarmoq tekshiruvga tayyor", "Сеть готова к проверке", "Ready for Network Checkup" },
        ["doc_ready_desc"] = new[] { "Adapter, Router, DNS, Internet/TLS, Xavfsizlik va Ping holatini to'liq tekshirish uchun tugmani bosing.", "Нажмите кнопку для полной проверки адаптера, роутера, DNS, TLS, безопасности и пинга.", "Click to run a full 6-stage check across adapter, router, DNS, TLS, security, and ping." },
        ["doc_scanning"] = new[] { "Tarmoq chuqur tekshirilmoqda...", "Глубокая диагностика сети...", "Running deep network checkup..." },
        ["doc_repair_title"] = new[] { "🧰 1-Klik Tezkor Davolash Asboblari (Repair Toolkit)", "🧰 Инструменты быстрого лечения сети (1 клик)", "🧰 1-Click Network Repair Toolkit" },

        // ---- 6.2: Net.Booster (Internet Kuchaytirish / Turbo Accelerator) ----
        ["nav_booster"] = new[] { "Net.Booster", "Net.Booster", "Net.Booster" },
        ["boost_title"] = new[] { "Net.Booster — Internet Kuchaytirish", "Net.Booster — Ускоритель Интернета", "Net.Booster — Internet Accelerator" },
        ["boost_subtitle"] = new[] { "TCP/NIC Turbo optimizatsiyasi, bitta ilovaga 95% kanal fokuslash va 16-oqimli tezlashtirilgan yuklab olish", "Турбо-оптимизация TCP/NIC, фокус 95% канала на одно приложение и 16-поточная ускоренная загрузка", "Windows TCP/NIC turbo tuning, 95% single-app focus lane, and 16-stream parallel downloader" },
        ["boost_restore_btn"] = new[] { "↺ Standartga qaytarish", "↺ Сбросить настройки", "↺ Restore Defaults" },
        ["boost_max_turbo_btn"] = new[] { "🚀 Maksimal Turbo Yoqish", "🚀 Включить Макс. Турбо", "🚀 Enable Max Turbo" },
        ["boost_auto_dns_btn"] = new[] { "⚡ Eng Tez DNS ga o'tish (Auto)", "⚡ Самый быстрый DNS (Авто)", "⚡ Switch to Fastest DNS (Auto)" },
        ["boost_refresh_btn"] = new[] { "🔄 Holatni yangilash", "🔄 Обновить статус", "🔄 Refresh Status" },
        ["boost_isp_title"] = new[] { "🔍 ISP Throttling Detektori (Provayder Cheklovini Aniqlash)", "🔍 Детектор шейпинга провайдера (ISP Throttling)", "🔍 ISP Throttling Detector" },
        ["boost_before_after_btn"] = new[] { "📊 Oldin/Keyin o'lchash", "📊 До/После замер", "📊 Measure Before/After" },
        ["boost_isp_check_btn"] = new[] { "🔍 Provayder (ISP) Tekshiruvi", "🔍 Проверка ISP", "🔍 Check ISP Throttling" },
        ["boost_focus_title"] = new[] { "🎯 Jonli Fokus & Uzoq Upload/Yuklash Barqarorlashtirgich", "🎯 Живой Фокус и Стабилизатор Upload", "🎯 Live Focus & Upload Stabilizer" },
        ["boost_stability_title"] = new[] { "🛡 Barqarorlik & Upload Himoyasi", "🛡 Стабильность и защита Upload", "🛡 Stability & Upload Protection" },

        // ---- 6.6: Onboarding Wizard (Full Uz/Ru/En) ----
        ["ob_title"] = new[] { "NetMeter ga xush kelibsiz!", "Добро пожаловать в NetMeter!", "Welcome to NetMeter!" },
        ["ob_subtitle"] = new[] { "10 soniyada o'zingizga mos rejim va ko'rinishni tanlang", "Выберите удобный режим и оформление за 10 секунд", "Pick your preferred mode and look in 10 seconds" },
        ["ob_step1_lang"] = new[] { "1. Interfeys tili", "1. Язык интерфейса", "1. Interface language" },
        ["ob_step1_mode"] = new[] { "2. Qaysi rejim qulay?", "2. Какой режим удобнее?", "2. Which mode suits you?" },
        ["ob_mode_simple_t"] = new[] { "✨ Oddiy (Tavsiya)", "✨ Простой (Рекомендуется)", "✨ Simple (Recommended)" },
        ["ob_mode_simple_d"] = new[] { "6 ta asosiy sahifa: Holat, Statistika, Ilovalar, Tezlik testi, NetLimiter va Sozlamalar.", "6 основных разделов: Обзор, Статистика, Приложения, Тест скорости, NetLimiter и Настройки.", "6 core pages: Home, Stats, Apps, Speed Test, NetLimiter, and Settings." },
        ["ob_mode_adv_t"] = new[] { "⚡ Advanced (Pro)", "⚡ Advanced (Про)", "⚡ Advanced (Pro)" },
        ["ob_mode_adv_d"] = new[] { "Barcha 14 bo'lim: DNS Qalqon, Kiber-Xarita, LAN Radar, Net.Doctor va Net.Booster.", "Все 14 разделов: DNS Щит, Кибер-Карта, LAN Радар, Net.Doctor и Net.Booster.", "All 14 modules: DNS Shield, Cyber-Map, LAN Radar, Net.Doctor, and Net.Booster." },
        ["ob_step2_theme"] = new[] { "Mavzu (Tungi / Kunduzgi)", "Тема (Тёмная / Светлая)", "Theme (Dark / Light)" },
        ["ob_theme_dark"] = new[] { "🌙 Tungi", "🌙 Тёмная", "🌙 Dark" },
        ["ob_theme_light"] = new[] { "☀ Kunduzgi", "☀ Светлая", "☀ Light" },
        ["ob_step2_style"] = new[] { "Dizayn uslubi", "Стиль оформления", "Design style" },
        ["ob_step3_title"] = new[] { "DNS Qalqon va Reklama Himoyasi", "DNS Щит и Защита от рекламы", "DNS Shield & Ad Protection" },
        ["ob_step3_desc"] = new[] { "YouTube, Google va Telegram kabi rasmiy platformalar har doim himoyalangan — faqat reklamalar, qimor va zararli saytlar bloklanadi.", "Официальные платформы (YouTube, Google, Telegram) всегда защищены — блокируются только реклама, казино и вредоносные сайты.", "Official platforms (YouTube, Google, Telegram) stay protected — only ads, gambling, and malware are blocked." },
        ["ob_skip"] = new[] { "O'tkazib yuborish", "Пропустить", "Skip" },
        ["ob_back"] = new[] { "← Orqaga", "← Назад", "← Back" },
        ["ob_next"] = new[] { "Keyingi →", "Далее →", "Next →" },
        ["ob_done"] = new[] { "✓ Tayyor — Boshlash", "✓ Готово — Начать", "✓ Done — Start" },

        // ---- HomePage & DoctorPage extra localized headers ----
        ["home_net_status"] = new[] { "Internet holati", "Статус интернета", "Internet Status" },
        ["home_today_usage"] = new[] { "Bugungi sarf", "Расход за сегодня", "Today's Usage" },
        ["home_top_today"] = new[] { "Bugun eng ko'p sarflayotgan", "Лидер расхода сегодня", "Top Consumer Today" },
        ["home_live_flow"] = new[] { "Jonli trafik oqimi", "Живой поток трафика", "Live Traffic Flow" },
        ["home_quality_issue"] = new[] { "Aloqa sifati va muammo", "Качество связи и проблемы", "Connection Quality" },
        ["home_who_uses"] = new[] { "Hozir kim internetni yeyapti?", "Кто сейчас тратит интернет?", "Who's Using Bandwidth Now?" },
        ["doc_problems_title"] = new[] { "⚠ Kuzatilayotgan real muammolar:", "⚠ Обнаруженные реальные проблемы:", "⚠ Detected Real Issues:" },

        // ---- 7.0: Presets, Maintenance, Snapshots, Split-Tunnel Proxy, Dynamic Island, Radial ----
        ["set_presets_title"] = new[] { "⚡ 1-Klik Tayyor Rejim Preset Paketlari", "⚡ Готовые наборы правил (1 клик)", "⚡ 1-Click Ready-Made Preset Packs" },
        ["set_presets_hint"] = new[] { "Bo'sh turgan pro jadvallarni (guruh, kvota, jadval, avto-qoida) 1 klikda foydali qoidalar bilan to'ldiradi. Shaxsiy qoidalaringizga tegilmaydi.", "Заполняет пустые про-таблицы (группы, квоты, расписание, авто-правила) в 1 клик, не трогая ваши правила.", "Populates empty pro tables (groups, quotas, schedules, automation) in 1 click without touching your custom rules." },
        ["set_maint_title"] = new[] { "🧰 Disk & Baza Parvarishi + Self-Check", "🧰 Обслуживание диска/БД и Self-Check", "🧰 Disk & DB Maintenance + Self-Check" },
        ["set_snap_title"] = new[] { "📸 Tarmoq Sozlamalari Snapshot & 1-Klik Rollback", "📸 Снимки настроек сети и откат (Rollback)", "📸 Network Settings Snapshots & Rollback" },
        ["set_island_title"] = new[] { "🏝 Dynamic Island (Ekran tepasi jonli kapsula)", "🏝 Dynamic Island (Живая пилюля сверху)", "🏝 Dynamic Island (Top-center Live Pill)" },
        ["set_radial_title"] = new[] { "🎡 Global Radial Wheel Menu (Alt+N)", "🎡 Радиальное меню быстрого доступа (Alt+N)", "🎡 Global Radial Wheel Menu (Alt+N)" },
        ["proxy_title"] = new[] { "🔀 Per-App Split-Tunnel & SOCKS5 / HTTP Proxy", "🔀 Раздельное туннелирование и SOCKS5/HTTP прокси", "🔀 Per-App Split-Tunnel & SOCKS5/HTTP Proxy" },
        ["proxy_empty"] = new[] { "Hozircha ilova bo'yicha proksi qoidasi qo'shilmagan.", "Правила прокси для приложений пока не добавлены.", "No per-app proxy routes added yet." },

        // ---- 7.1: Dynamic Island v2, Radial Menu, LAN Fleet, Config/Backup, Full Page Localization ----
        ["radial_ks"] = new[] { "⛔ Kill", "⛔ Стоп", "⛔ Kill" },
        ["radial_gaming"] = new[] { "🎮 O'yin", "🎮 Игры", "🎮 Gaming" },
        ["radial_work"] = new[] { "💼 Ish", "💼 Работа", "💼 Work" },
        ["radial_shield"] = new[] { "🛡 Qalqon", "🛡 Щит", "🛡 Shield" },
        ["radial_hud"] = new[] { "🎯 HUD", "🎯 HUD", "🎯 HUD" },
        ["radial_island"] = new[] { "🏝 Orolcha", "🏝 Остров", "🏝 Island" },

        ["island_top_apps"] = new[] { "FAOL ILOVALAR (TOP-3)", "АКТИВНЫЕ ПРИЛОЖЕНИЯ (ТОП-3)", "ACTIVE APPS (TOP 3)" },
        ["island_open"] = new[] { "📊 Panel", "📊 Панель", "📊 Open" },
        ["island_ks_active"] = new[] { "⛔ Kill Switch Faol", "⛔ Kill Switch Вкл.", "⛔ Kill Switch Active" },
        ["island_idle"] = new[] { "Hozir trafik tinch", "Трафик сейчас спокоен", "Network is currently idle" },

        ["fleet_title"] = new[] { "🖥 LAN Fleet — Avtomatik Ko'p Kompyuterli Monitor", "🖥 LAN Fleet — Автомониторинг ПК в сети", "🖥 LAN Fleet — Auto Multi-PC Monitor" },
        ["fleet_manual_hint"] = new[] { "Qo'shimcha HTTP peerlar (ixtiyoriy, vergul bilan: 192.168.1.25:47821?t=TOKEN):", "Доп. HTTP-узлы (необязательно, через запятую: 192.168.1.25:47821?t=TOKEN):", "Optional manual HTTP peers (comma-separated: 192.168.1.25:47821?t=TOKEN):" },

        ["set_cfg_export"] = new[] { "🔐 Sozlamalar eksport (.nmconfig)", "🔐 Экспорт настроек (.nmconfig)", "🔐 Export Encrypted Config (.nmconfig)" },
        ["set_cfg_import"] = new[] { "📥 Sozlamalar import (.nmconfig)", "📥 Импорт настроек (.nmconfig)", "📥 Import Encrypted Config (.nmconfig)" },
        ["set_island_hint"] = new[] { "Ekran yuqori markazida jonli tezlik, Top-3 ilova va tezkor boshqaruv kapsulasi.", "Живая пилюля сверху экрана: скорость, Топ-3 приложения и быстрые действия.", "Top-center live pill with hover Top-3 apps, shield count, and quick actions." },
        ["set_island_autohide"] = new[] { "🎮 To'liq ekranda (o'yin/video) avtomatik yashirish", "🎮 Авто-скрытие в полноэкранных играх/видео", "🎮 Auto-hide over fullscreen games & videos" },
        ["set_island_autohide_hint"] = new[] { "To'liq ekranli o'yin yoki kino yoqilganda Dynamic Island xalaqit bermaydi.", "Скрывает Dynamic Island, когда запущена полноэкранная игра или фильм.", "Hides Dynamic Island automatically when a fullscreen game or video is active." },
        ["set_island_monitor"] = new[] { "Dynamic Island monitori:", "Монитор Dynamic Island:", "Dynamic Island monitor:" },
        ["set_radial_hint"] = new[] { "Alt+N bosilganda kursor atrofida 6-tugmali tezkor doiraviy menyu ochiladi.", "По Alt+N открывает 6-кнопочное радиальное меню вокруг курсора.", "Press Alt+N anywhere to pop a 6-action radial wheel around your cursor." },
        ["set_exp_mode_title"] = new[] { "Interfeys rejimi (Oddiy / Advanced)", "Режим интерфейса (Простой / Advanced)", "Interface Mode (Simple / Advanced)" },
        ["set_exp_mode_hint"] = new[] { "Oddiy rejimda faqat eng asosiy trafik ko'rsatkichlari ko'rinadi; Advanced barcha 70+ pro vositalarni ochadi.", "В простом режиме только базовые показатели; Advanced открывает все 70+ про-инструментов.", "Simple mode keeps only core traffic metrics; Advanced unlocks all 70+ pro tools." },
        ["set_mode_simple"] = new[] { "Oddiy", "Простой", "Simple" },
        ["set_mode_advanced"] = new[] { "Advanced (Pro)", "Advanced (Про)", "Advanced (Pro)" },
        ["set_cost_title"] = new[] { "Trafik xarajat kalkulyatori (1 GB narxi)", "Калькулятор стоимости трафика (цена за 1 ГБ)", "Traffic Cost Calculator (Price per 1 GB)" },
        ["set_save_btn"] = new[] { "Saqlash", "Сохранить", "Save" },
        ["set_full_backup_title"] = new[] { "💾 To'liq Baza Zaxirasi va Ko'chirish (.nmbackup)", "💾 Полная резервная копия БД (.nmbackup)", "💾 Full Database Backup & Migration (.nmbackup)" },
        ["set_full_backup_hint"] = new[] { "Barcha statistika, NetLimiter qoidalari, DNS qalqon ro'yxatlari va sozlamalarni bitta SHA-256 tekshirilgan faylga saqlaydi.", "Сохраняет всю статистику, правила NetLimiter, списки DNS Щита и настройки в один файл с проверкой SHA-256.", "Backs up all stats, NetLimiter rules, DNS Shield lists, and settings into a SHA-256 verified archive." },
        ["set_backup_export"] = new[] { "📤 Zaxira olish (.nmbackup)", "📤 Создать бэкап (.nmbackup)", "📤 Export Backup (.nmbackup)" },
        ["set_backup_restore"] = new[] { "📥 Zaxiradan tiklash", "📥 Восстановить бэкап", "📥 Restore Backup" },
        ["set_backup_optimize"] = new[] { "🧹 DB & Kesh optimizatsiya", "🧹 Оптимизация БД и кэша", "🧹 Optimize DB & Cache" },
        ["set_preset_gaming"] = new[] { "🎮 O'yinchi", "🎮 Геймер", "🎮 Gaming" },
        ["set_preset_work"] = new[] { "💼 Ish & Fokus", "💼 Работа и Фокус", "💼 Work & Focus" },
        ["set_preset_family"] = new[] { "👨‍👩‍👧 Oila", "👨‍👩‍👧 Семья", "👨‍👩‍👧 Family" },
        ["set_preset_hotspot"] = new[] { "📶 Hotspot", "📶 Хотспот", "📶 Hotspot" },
        ["set_preset_clear"] = new[] { "✕ Preset tozalash", "✕ Сбросить пресеты", "✕ Clear Presets" },
        ["set_maint_scan"] = new[] { "🔍 Tekshirish", "🔍 Сканировать", "🔍 Scan Disk & DB" },
        ["set_maint_clean"] = new[] { "🗑 Eski loglarni tozalash", "🗑 Очистить старые логи", "🗑 Clean Legacy Logs" },
        ["set_maint_vacuum"] = new[] { "⚡ VACUUM & 180k Retention", "⚡ VACUUM и очистка >180д", "⚡ VACUUM & 180d Retention" },
        ["set_maint_selfcheck"] = new[] { "🩺 Konflikt Self-Check", "🩺 Проверка конфликтов", "🩺 Conflict Self-Check" },
        ["set_snap_take"] = new[] { "📸 Nuqta olish", "📸 Сделать снимок", "📸 Take Snapshot" },
        ["set_snap_refresh"] = new[] { "🔄 Yangilash", "🔄 Обновить", "🔄 Refresh" },
        ["set_snap_restore"] = new[] { "↺ Tiklash", "↺ Откатить", "↺ Rollback" },
        ["set_taskbar_pill"] = new[] { "Windows Taskbar mini-kapsula", "Мини-пилюля в панели задач", "Windows Taskbar Mini-Pill" },
        ["set_taskbar_pill_hint"] = new[] { "Soat yonida doimiy turadigan juda ixcham ↓/↑ tezlik kapsulasi.", "Компактная пилюля скорости ↓/↑ рядом с часами.", "Ultra-compact ↓/↑ speed pill sitting near the taskbar clock." },
        ["set_breathing_glass"] = new[] { "Breathing Glass (Trafikka sezgir fon)", "Breathing Glass (Живой фон)", "Breathing Glass (Traffic-Reactive Backdrop)" },
        ["set_breathing_glass_hint"] = new[] { "Tarmoq yuklamasi oshganda oyna foni nuri mayin o'zgarib turadi.", "Подсветка фона мягко реагирует на загрузку сети.", "Subtly shifts window glow intensity as network load changes." },
        ["set_soundscape"] = new[] { "Tovushli signallar (Soundscape)", "Звуковые сигналы (Soundscape)", "Sound Alerts (Soundscape)" },
        ["set_soundscape_hint"] = new[] { "Uzilish, yuklama tugashi va xavfsizlik hodisalarida minimalist tovush.", "Минималистичные звуки при обрыве, загрузке и угрозах.", "Minimalist audio cues for outages, downloads, and security alerts." },
        ["set_test_btn"] = new[] { "🔔 Sinash", "🔔 Тест", "🔔 Test" },
        ["set_onboarding_btn"] = new[] { "✨ Tezkor sozlash ustasi", "✨ Мастер настройки", "✨ Quick Setup Wizard" },

        // ---- HomePage remaining labels ----
        ["home_widgets_btn"] = new[] { "🧩 Vidjetlar", "🧩 Виджеты", "🧩 Gadgets" },
        ["home_customize_btn"] = new[] { "⊞ Tartiblash", "⊞ Настроить", "⊞ Customize" },
        ["home_tacho_title"] = new[] { "JONLI SPIDOMETR", "ЖИВОЙ СПИДОМЕТР", "LIVE SPEEDOMETER" },
        ["home_stream_title"] = new[] { "🎬 Strim & Qo'ng'iroq Tayyorligi", "🎬 Готовность к стриму и звонкам", "🎬 Stream & Call Readiness" },
        ["home_insights_title"] = new[] { "💡 Tarmoq Maslahatchisi", "💡 Советник по сети", "💡 Smart Network Insights" },

        // ---- BoosterPage remaining labels ----
        ["boost_admin_btn"] = new[] { "🛡 Admin sifatida qayta ochish", "🛡 Перезапустить от Администратора", "🛡 Restart as Administrator" },
        ["boost_admin_warn"] = new[] { "⚠ Net.Booster ning BBRv2, Windows QoS (DSCP-46) va NIC LSOv2/EEE tuzatishlari ishlashi uchun dasturni Administrator huquqi bilan oching!", "⚠ Для работы BBRv2, Windows QoS (DSCP-46) и исправлений NIC LSOv2/EEE запустите программу от имени Администратора!", "⚠ Run as Administrator to enable BBRv2, Windows QoS (DSCP-46), and NIC LSOv2/EEE optimizations!" },
        ["boost_stack_scanning"] = new[] { "Windows tarmoq steki tekshirilmoqda...", "Проверка сетевого стека Windows...", "Inspecting Windows network stack..." },
        ["boost_isp_hint"] = new[] { "Provayder Telegram, YouTube yoki GitHub tezligini cheklayaptimi — 1 klikda tekshiring.", "Проверьте в 1 клик, ограничивает ли провайдер Telegram, YouTube или GitHub.", "Check in 1 click whether your ISP throttles Telegram, YouTube, or GitHub." },
        ["boost_focus_hint"] = new[] { "Tanlangan ilova (Telegram, brauzer, bulut...) uzoq upload/download paytida maksimal tezlikni ushlab turishi uchun:", "Чтобы выбранное приложение (Telegram, браузер, облако...) держало максимальную скорость при долгой передаче:", "Keep maximum sustained speed for one app (Telegram, browser, cloud) during long transfers:" },
        ["boost_sustain_start"] = new[] { "🎯 Sustain Yoqish", "🎯 Включить Sustain", "🎯 Enable Sustain" },
        ["boost_stop_btn"] = new[] { "To'xtatish", "Остановить", "Stop" },
        ["boost_sustain_off"] = new[] { "Sustain o'chiq — barcha ilovalar teng huquqda.", "Sustain выключен — все приложения равны.", "Sustain off — all apps share bandwidth equally." },
        ["boost_focus_graph_lbl"] = new[] { "Tanlangan ilova jonli tezlik grafigi (↓ / ↑):", "График скорости выбранного приложения (↓ / ↑):", "Selected app live speed graph (↓ / ↑):" },
        ["boost_antibloat_title"] = new[] { "Avto-Balanser (Anti-Bufferbloat)", "Авто-балансер (Anti-Bufferbloat)", "Auto-Balancer (Anti-Bufferbloat)" },
        ["boost_antibloat_desc"] = new[] { "Yuklama 85%+ bo'lganda fon ilovalarini yumshoq cheklaydi", "Мягко ограничивает фоновые приложения при загрузке канала >85%", "Gently throttles background apps when link load exceeds 85%" },
        ["boost_keepalive_title"] = new[] { "Session Keep-Alive (Aloqa ushlagich)", "Session Keep-Alive (Удержание сессий)", "Session Keep-Alive" },
        ["boost_keepalive_desc"] = new[] { "Uzoq upload/yuklash sessiyalarida NAT uzilishini oldini oladi", "Предотвращает обрыв NAT при длительных загрузках и аплоадах", "Prevents idle NAT drops during long uploads and downloads" },
        ["boost_dl_title"] = new[] { "⚡ Ko'p Oqimli Turbo Yuklab Oluvchi (Multi-Stream Accelerator)", "⚡ Многопоточный Турбо-загрузчик (Multi-Stream)", "⚡ Multi-Stream Turbo Downloader" },
        ["boost_dl_hint"] = new[] { "Sekin yuklanayotgan to'g'ridan-to'g'ri fayl havolasini (URL) kiriting — NetMeter uni parallel oqimlarda maksimal tezlikda Downloads papkasiga yuklaydi:", "Вставьте прямую ссылку на файл (URL) — NetMeter скачает его в папку Загрузки в несколько потоков на максимальной скорости:", "Paste a direct file URL — NetMeter downloads it to your Downloads folder across parallel streams at full speed:" },
        ["boost_dl_probe"] = new[] { "Tekshirish", "Проверить", "Probe" },
        ["boost_dl_start"] = new[] { "⚡ Turbo Yuklash", "⚡ Турбо-загрузка", "⚡ Turbo Download" },
        ["boost_dl_ready"] = new[] { "Sinov uchun tayyor havola kiritilgan — '⚡ Turbo Yuklash' ni bosing yoki o'zingizning havolangizni qo'ying.", "Вставлена тестовая ссылка — нажмите «⚡ Турбо-загрузка» или введите свою.", "Sample test URL ready — click '⚡ Turbo Download' or paste your own link." },
        ["boost_dl_open_folder"] = new[] { "📂 Yuklangan faylni papkada ochish", "📂 Открыть файл в папке", "📂 Show downloaded file in folder" },
        ["boost_streams_4"] = new[] { "4 oqim", "4 потока", "4 streams" },
        ["boost_streams_8"] = new[] { "8 oqim", "8 потоков", "8 streams" },
        ["boost_streams_16"] = new[] { "16 oqim", "16 потоков", "16 streams" },

        // ---- DoctorPage remaining labels ----
        ["doc_flush_dns"] = new[] { "🧹 DNS Kesh Tozalash", "🧹 Очистить DNS кэш", "🧹 Flush DNS Cache" },
        ["doc_renew_dhcp"] = new[] { "🔄 IP / DHCP Yangilash", "🔄 Обновить IP / DHCP", "🔄 Renew IP / DHCP" },
        ["doc_cf_dns"] = new[] { "⚡ Cloudflare DNS (1.1.1.1)", "⚡ Cloudflare DNS (1.1.1.1)", "⚡ Cloudflare DNS (1.1.1.1)" },
        ["doc_ag_dns"] = new[] { "🛡 AdGuard DNS (Reklamasiz)", "🛡 AdGuard DNS (Без рекламы)", "🛡 AdGuard DNS (Ad-Free)" },
        ["doc_ping_boost"] = new[] { "🚀 Ping Booster (TCP/NIC)", "🚀 Ping Booster (TCP/NIC)", "🚀 Ping Booster (TCP/NIC)" },
        ["doc_reset_winsock"] = new[] { "🔧 Winsock / TCP Tiklash", "🔧 Сброс Winsock / TCP", "🔧 Reset Winsock / TCP" },
        ["doc_dns_speed_title"] = new[] { "🌐 DNS Serverlar Tezligi", "🌐 Скорость DNS-серверов", "🌐 DNS Server Latency" },
        ["doc_multiping_title"] = new[] { "📡 Jonli Multi-Ping & Paket Yo'qotish", "📡 Живой Multi-Ping и потери пакетов", "📡 Live Multi-Ping & Packet Loss" },
        ["doc_traceroute_title"] = new[] { "🧭 Vizual Marshrut (Multi-Hop Traceroute)", "🧭 Визуальный маршрут (Traceroute)", "🧭 Visual Route (Multi-Hop Traceroute)" },

        // ---- SecurityPage / RadarPage / ShieldPage extra labels ----
        ["sec_arp_title"] = new[] { "🛡️ ARP Spoofing & Evil Twin", "🛡️ Защита от ARP Spoofing и Evil Twin", "🛡️ ARP Spoofing & Evil Twin Guard" },
        ["sec_tls_title"] = new[] { "🔐 Shifrlash & HTTP:80 Auditi", "🔐 Аудит шифрования и HTTP:80", "🔐 Encryption & Plain HTTP:80 Audit" },
        ["sec_miner_title"] = new[] { "⛏️ Kripto-Mayner & C2 Detektor", "⛏️ Детектор крипто-майнеров и C2", "⛏️ Crypto-Miner & C2 Detector" },
        ["sec_ports_title"] = new[] { "📡 Ochiq LISTENING Portlar Radari", "📡 Радар открытых портов LISTENING", "📡 Open LISTENING Ports Radar" },
        ["sec_check_btn"] = new[] { "Tekshirish", "Проверить", "Check Now" },
        ["sec_pac_server"] = new[] { "🌐 PAC Server", "🌐 PAC Сервер", "🌐 PAC Server" },
        ["sec_proxy_test"] = new[] { "⚡ Proxy sinash", "⚡ Тест прокси", "⚡ Test Proxy" },
        ["sec_proxy_add"] = new[] { "+ Qo'shish", "+ Добавить", "+ Add" },
        ["sec_proxy_launch"] = new[] { "▶ Ochish", "▶ Запустить", "▶ Launch" },
        ["sec_proxy_copy"] = new[] { "Flag nusxa", "Коп. флаг", "Copy Flag" },
        ["radar_wifi_hist"] = new[] { "📶 Wi-Fi Signal % Tarixi (24s)", "📶 История сигнала Wi-Fi % (24ч)", "📶 Wi-Fi Signal % History (24h)" },
        ["radar_wifi_qr_title"] = new[] { "QR Ulashish", "Поделиться QR", "Share Wi-Fi QR" },
        ["radar_wifi_qr_sub"] = new[] { "Mehmonlar uchun 1-skan Wi-Fi", "Wi-Fi для гостей в 1 скан", "1-scan guest Wi-Fi access" },
        ["radar_wifi_qr_btn"] = new[] { "QR yaratish", "Создать QR", "Generate QR" },
        ["radar_router_title"] = new[] { "🌐 Router Boshqaruv Markazi (UPnP + Parol bilan kirish)", "🌐 Центр управления роутером (UPnP + Вход)", "🌐 Router Control Center (UPnP + Login)" },
        ["shield_lan_dns_title"] = new[] { "📡 Uy LAN DNS Server (Telefon & TV)", "📡 Домашний LAN DNS сервер (Телефон и ТВ)", "📡 Whole-Home LAN DNS Server (Phone & TV)" },
        ["shield_https_proxy_title"] = new[] { "🔐 Lokal HTTPS Ad-Filter Proxy", "🔐 Локальный HTTPS Ad-Filter Прокси", "🔐 Local HTTPS Ad-Filter Proxy" },
    };
}
