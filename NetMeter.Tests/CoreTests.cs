using System.Buffers.Binary;
using System.IO;
using System.Text;
using NetMeter.Service;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;
using Xunit;

namespace NetMeter.Tests;

public sealed class CoreTests : IDisposable
{
    private readonly string _tempDir;

    public CoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NetMeterTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); } catch { }
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
    }

    private NetMeterDb NewDb(string name = "test.db")
    {
        var db = new NetMeterDb(Path.Combine(_tempDir, name));
        db.Initialize();
        return db;
    }

    [Fact]
    public void Sqlite_MigratesOldColumnNames_Works()
    {
        string dbFile = Path.Combine(_tempDir, "oldcols.db");
        using (var raw = new NetMeterDb(dbFile).OpenConnection())
        using (var cmd = raw.CreateCommand())
        {
            cmd.CommandText = """
                CREATE TABLE minute_history (minute_utc INTEGER PRIMARY KEY, down REAL NOT NULL, up REAL NOT NULL);
                CREATE TABLE uptime_daily (day TEXT PRIMARY KEY, ok_count INTEGER NOT NULL, fail_count INTEGER NOT NULL);
                CREATE TABLE ask_decisions (app TEXT PRIMARY KEY, allow INTEGER NOT NULL, updated_utc TEXT NOT NULL);
                CREATE TABLE alerts (id INTEGER PRIMARY KEY AUTOINCREMENT, created_utc TEXT NOT NULL, kind TEXT NOT NULL, title TEXT NOT NULL, message TEXT NOT NULL, ack INTEGER NOT NULL DEFAULT 0);
                """;
            cmd.ExecuteNonQuery();
        }

        using var db = new NetMeterDb(dbFile);
        db.Initialize();
        var hist = new MinuteHistory(db);
        hist.Load(DateTime.UtcNow);
        var alerts = new AlertEngine(db);
        Assert.Empty(alerts.Recent());
    }

    [Fact]
    public void Sqlite_DailyHourly_And_LegacyJsonImport_Works()
    {
        File.WriteAllText(Path.Combine(_tempDir, "usage.json"),
            """{"2026-11-09":{"Down":500,"Up":100},"2026-11-30":{"Down":2000,"Up":400}}""");
        File.WriteAllText(Path.Combine(_tempDir, "apps.json"),
            """{"2026-11-30":{"Apps":{"chrome":{"Down":1500,"Up":300}},"Sites":{"youtube.com":{"Down":1000,"Up":100}}}}""");
        File.WriteAllText(Path.Combine(_tempDir, "apps.json.paths"),
            """{"chrome":"C:\\Program Files\\Google\\Chrome\\chrome.exe"}""");
        File.WriteAllText(Path.Combine(_tempDir, "history.json"),
            """[{"M":29934000,"D":1234.5,"U":567.5}]""");
        File.WriteAllText(Path.Combine(_tempDir, "limits.json"),
            """[{"App":"Telegram","ExePath":"C:\\tg\\Telegram.exe","Period":"Day","QuotaBytes":0,"UploadCapKBps":0,"UploadCapBps":0,"DownloadCapBps":0,"Enabled":true}]""");

        using var db = NewDb("import.db");
        db.ImportLegacyJsonIfEmpty(_tempDir);

        var usage = new UsageStore(db);
        usage.Load();
        var (dn, up) = usage.Range(new DateTime(2026, 11, 1), new DateTime(2026, 11, 30));
        Assert.Equal(2500, dn);
        Assert.Equal(500, up);

        var now = new DateTime(2026, 12, 1, 14, 20, 0);
        usage.AddAt(now, 1024, 512);
        usage.Save();
        var hourly = usage.Hourly(now.Date);
        Assert.Equal(24, hourly.Count);
        Assert.Equal(1024, hourly[14].Down);
        Assert.Equal(512, hourly[14].Up);

        var apps = new AppUsageStore(db);
        apps.Load();
        Assert.Equal(@"C:\Program Files\Google\Chrome\chrome.exe", apps.GetPath("chrome"));
        var (appList, siteList) = apps.Range(new DateTime(2026, 11, 30), new DateTime(2026, 11, 30));
        Assert.Single(appList);
        Assert.Equal("chrome", appList[0].Name);
        Assert.Single(siteList);
        Assert.Equal("youtube.com", siteList[0].Name);
    }

    [Fact]
    public void MinuteHistory_PersistsAndComputesStats()
    {
        using var db = NewDb("hist.db");
        var utc = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        var h1 = new MinuteHistory(db);
        h1.Add(utc.AddMinutes(-2), 100, 20);
        h1.Add(utc.AddMinutes(-2).AddSeconds(30), 200, 40);
        h1.Add(utc.AddMinutes(-1), 300, 60);
        h1.Save();

        var h2 = new MinuteHistory(db);
        h2.Load(utc);
        var (d, u) = h2.Last(3, utc);
        Assert.Equal(150, d[0], 1);
        Assert.Equal(300, d[1], 1);
        Assert.Equal(0, d[2], 1);

        var (peak, avg) = h2.Stats(d);
        Assert.Equal(300, peak, 1);
        Assert.Equal(150, avg, 1);
    }

    [Fact]
    public void PacketShaper_KillSwitch_AskToConnect_Filters_And_Caps()
    {
        using var db = NewDb("shaper.db");
        var shaper = new PacketShaper(db);

        // Protected process bypasses KillSwitch
        shaper.KillSwitch = true;
        Assert.Equal(PacketVerdict.Allow, shaper.Evaluate("svchost", "1.1.1.1", 443, "TCP", true, 1000, 1.0));
        Assert.Equal(PacketVerdict.Drop, shaper.Evaluate("chrome", "1.1.1.1", 443, "TCP", true, 1000, 1.0));
        shaper.KillSwitch = false;

        // Ask-to-Connect
        shaper.AskToConnect = true;
        Assert.Equal(PacketVerdict.Pending, shaper.Evaluate("discord", "8.8.8.8", 443, "TCP", true, 500, 1.0));
        Assert.Single(shaper.PendingApps);
        shaper.ResolveAsk("discord", allow: true, remember: true);
        Assert.Equal(PacketVerdict.Allow, shaper.Evaluate("discord", "8.8.8.8", 443, "TCP", true, 500, 1.0));
        shaper.AskToConnect = false;

        // Custom Filter
        shaper.UpsertFilter(new NetworkFilterRule { Id = "f1", App = "torrent", Port = 6881, Action = FilterAction.Block, Enabled = true });
        Assert.Equal(PacketVerdict.Drop, shaper.Evaluate("torrent", "5.5.5.5", 6881, "TCP", true, 100, 1.0));
        shaper.RemoveFilter("f1");

        // Hard blocklist -> HardBlock=true bilan darhol Drop (hatto kichik TCP SYN/ACK ham o'tmaydi!)
        shaper.SetBlockedApps(["badapp"]);
        var blkDec = shaper.EvaluateStrict("badapp", "1.1.1.1", 443, "TCP", true, 54, 0, 1.0);
        Assert.Equal(PacketVerdict.Drop, blkDec.Verdict);
        Assert.True(blkDec.HardBlock);
        shaper.SetBlockedApps([]);

        // Qat'iy 1.00x shift testi: 1 MB/s cheklovga 12 MB/s oqim urilganda hech bir soniyada 1 MB/s dan OSHMASLIGI shart!
        const double cap1Mb = 1024 * 1024;
        shaper.UpdateCaps(new Dictionary<string, (double, double)> { ["curl"] = (cap1Mb, cap1Mb) });
        long totalAllowed = 0;
        for (int sec = 0; sec < 5; sec++)
        {
            long secAllowed = 0;
            for (int ms = 0; ms < 1000; ms += 2) // har 2ms da 16 x 1500B = 12 MB/s flood!
            {
                double t = sec + ms / 1000.0;
                for (int p = 0; p < 16; p++)
                {
                    var d = shaper.EvaluateStrict("curl", "1.1.1.1", 443, "TCP", false, 1500, 1460, t);
                    if (d.Verdict == PacketVerdict.Allow)
                    {
                        secAllowed += 1500;
                        totalAllowed += 1500;
                    }
                }
            }
            Assert.True(secAllowed <= cap1Mb, $"Second {sec} overshot 1 MB/s cap: {secAllowed} B");
            Assert.True(secAllowed >= cap1Mb * 0.85, $"Second {sec} starved below 85% of cap: {secAllowed} B");
        }
        Assert.True(totalAllowed <= 5 * cap1Mb);

        // Sof TCP ACK (payload=0) cheklangan (lekin bloklanmagan) ilovada o'tadi
        Assert.Equal(PacketVerdict.Allow, shaper.EvaluateStrict("curl", "1.1.1.1", 443, "TCP", false, 54, 0, 5.01).Verdict);

        // WinDivert 2.2 FLOW/SOCKET host-order IPv4, IPv4-mapped IPv6, native IPv6 va host-order port dekodlash!
        Assert.Equal("142.250.74.46", WinDivertEngine.DecodeFlowIp(false, 0x8EFA4A2Eu, 0, 0, 0));
        Assert.Equal("142.250.74.46", WinDivertEngine.DecodeFlowIp(true, 0x8EFA4A2Eu, 0x0000FFFFu, 0, 0));
        Assert.Equal("2001:db8::1", WinDivertEngine.DecodeFlowIp(true, 0x00000001u, 0, 0, 0x20010DB8u));
        Assert.Equal((ushort)443, WinDivertEngine.HostPort(0xBB01));

        var (fullKey, portKey) = WinDivertEngine.BuildFlowKeys(
            TlsSniParser.ProtoTcp, false, 0x8EFA4A2Eu, 0, 0, 0, 54321, 443);
        Assert.Equal("6:54321:142.250.74.46:443", fullKey);
        Assert.Equal("6:54321", portKey);

        var (fullKeyV6, portKeyV6) = WinDivertEngine.BuildFlowKeys(
            TlsSniParser.ProtoUdp, true, 0x00000001u, 0, 0, 0x20010DB8u, 51820, 443);
        Assert.Equal("17:51820:2001:db8::1:443", fullKeyV6);
        Assert.Equal("17:51820", portKeyV6);
    }

    [Fact]
    public void TlsSniParser_ExtractsSniFromIpv4TcpClientHello()
    {
        string host = "example.com";
        byte[] hostBytes = Encoding.ASCII.GetBytes(host);

        // Build minimal TLS ClientHello with SNI extension
        var ext = new List<byte>();
        // Extension type 0x0000
        ext.Add(0x00); ext.Add(0x00);
        int listLen = 3 + hostBytes.Length;
        int extLen = 2 + listLen;
        ext.Add((byte)(extLen >> 8)); ext.Add((byte)extLen);
        ext.Add((byte)(listLen >> 8)); ext.Add((byte)listLen);
        ext.Add(0x00); // host_name
        ext.Add((byte)(hostBytes.Length >> 8)); ext.Add((byte)hostBytes.Length);
        ext.AddRange(hostBytes);

        var ch = new List<byte>();
        ch.Add(0x01); // ClientHello
        ch.Add(0); ch.Add(0); ch.Add(0); // placeholder length
        ch.Add(0x03); ch.Add(0x03); // TLS 1.2
        ch.AddRange(new byte[32]); // Random
        ch.Add(0x00); // SessionId len
        ch.Add(0x00); ch.Add(0x02); ch.Add(0x13); ch.Add(0x01); // CipherSuites
        ch.Add(0x01); ch.Add(0x00); // Compression
        ch.Add((byte)(ext.Count >> 8)); ch.Add((byte)ext.Count);
        ch.AddRange(ext);

        var rec = new List<byte> { 0x16, 0x03, 0x01, (byte)(ch.Count >> 8), (byte)ch.Count };
        rec.AddRange(ch);

        // IPv4 (20 bytes) + TCP (20 bytes) + TLS
        byte[] pkt = new byte[40 + rec.Count];
        pkt[0] = 0x45; // IPv4, IHL=5
        BinaryPrimitives.WriteUInt16BigEndian(pkt.AsSpan(2, 2), (ushort)pkt.Length);
        pkt[9] = 6; // TCP
        pkt[12] = 192; pkt[13] = 168; pkt[14] = 1; pkt[15] = 10;
        pkt[16] = 93; pkt[17] = 184; pkt[18] = 216; pkt[19] = 34;
        BinaryPrimitives.WriteUInt16BigEndian(pkt.AsSpan(20, 2), 54321);
        BinaryPrimitives.WriteUInt16BigEndian(pkt.AsSpan(22, 2), 443);
        pkt[32] = 0x50; // TCP header = 20 bytes
        rec.CopyTo(pkt, 40);

        Assert.True(TlsSniParser.TryParsePacket(pkt, out var parsed));
        Assert.Equal(443, parsed.DstPort);
        Assert.Equal("93.184.216.34", parsed.DstIp);
        Assert.True(TlsSniParser.TryExtractSni(pkt.AsSpan(parsed.PayloadOffset, parsed.PayloadLength), out string sni));
        Assert.Equal("example.com", sni);
    }

    private sealed class FakeFirewall : IFirewall
    {
        public readonly HashSet<string> Blocked = new(StringComparer.OrdinalIgnoreCase);
        public bool Block(string app, string exePath) { Blocked.Add(app); return true; }
        public bool Unblock(string app) { Blocked.Remove(app); return true; }
        public bool SetUploadCap(string app, string exePath, int kbps) => true;
        public bool ClearUploadCap(string app) => true;
    }

    [Fact]
    public void LimitEngine_ProfilesAndShaperCaps_Work()
    {
        using var db = NewDb("limits.db");
        var fw = new FakeFirewall();
        var engine = new LimitEngine(fw, (_, _, _) => 0, db: db);
        var now = new DateTime(2026, 12, 1, 10, 0, 0);

        engine.ApplyProfile(LimiterProfile.Gaming, now);
        var caps = engine.ShaperCaps(now);
        Assert.True(caps.ContainsKey("OneDrive"));
        Assert.True(caps.ContainsKey("qbittorrent"));
        Assert.Equal(256 * 1024, caps["OneDrive"].DownBps);
    }

    [Fact]
    public void BillingPeriod_And_AlertEngine_Work()
    {
        var s = new AppSettings
        {
            PlanBillingDay = 15,
            DataPlanEnabled = true,
            PlanLimitBytes = 1000,
            PlanWarnPercent = 80,
            AlertsEnabled = true,
            AlertDailyLimitBytes = 500
        };
        s.Normalize();

        var (from, to) = s.BillingPeriodRange(new DateTime(2026, 12, 1));
        Assert.Equal(new DateTime(2026, 11, 15), from);
        Assert.Equal(new DateTime(2026, 12, 14), to);

        using var db = NewDb("alerts.db");
        var alerts = new AlertEngine(db);
        alerts.Evaluate(s, todayTotalBytes: 600, billingPeriodTotalBytes: 850, new DateTime(2026, 12, 1));
        var list = alerts.Recent(10);
        Assert.Equal(2, list.Count);
        Assert.Contains(list, a => a.Kind == "DailyLimit");
        Assert.Contains(list, a => a.Kind == "DataPlanWarn");
    }

    [Fact]
    public void UpdateChecker_And_ExportService_Work()
    {
        Assert.True(UpdateChecker.IsNewer("1.4.1", "v2.0.0"));
        Assert.False(UpdateChecker.IsNewer("2.0.0", "v2.0.0"));
        var info = UpdateChecker.ParseReleaseJson(
            """{"tag_name":"v2.2.0","html_url":"https://github.com/incolb/Netmeter/releases/tag/v2.2.0","body":"Fixes","assets":[{"name":"NetMeter-Installer.exe","browser_download_url":"https://github.com/incolb/Netmeter/releases/download/v2.2.0/NetMeter-Installer.exe"},{"name":"NetMeter-Update.zip","browser_download_url":"https://github.com/incolb/Netmeter/releases/download/v2.2.0/NetMeter-Update.zip"}]}""",
            "2.1.0");
        Assert.NotNull(info);
        Assert.Equal("2.2.0", info!.Version);
        Assert.Equal("https://github.com/incolb/Netmeter/releases/download/v2.2.0/NetMeter-Installer.exe", info.DownloadUrl);
        Assert.Equal("https://github.com/incolb/Netmeter/releases/download/v2.2.0/NetMeter-Update.zip", info.UpdateZipUrl);

        string csv = ExportService.ConnectionsToCsv([
            new ActiveConnection("TCP", "chrome", 1234, "127.0.0.1", 5000, "1.1.1.1", 443, "ESTABLISHED")
        ]);
        Assert.Contains("TCP,chrome,1234,127.0.0.1,5000,1.1.1.1,443,ESTABLISHED", csv);

        string settingsFile = Path.Combine(_tempDir, "exp_settings.json");
        var orig = new AppSettings { Theme = AppTheme.Light, PlanBillingDay = 20 };
        ExportService.ExportSettings(orig, settingsFile);
        var loaded = ExportService.ImportSettings(settingsFile);
        Assert.NotNull(loaded);
        Assert.Equal(AppTheme.Light, loaded!.Theme);
        Assert.Equal(20, loaded.PlanBillingDay);
    }

    [Fact]
    public void IpcServer_And_RemotePipeBackend_Roundtrip_Works()
    {
        using var db = NewDb("ipc.db");
        using var local = new LocalBackend(startLoops: false, db: db, settings: new AppSettings());
        string pipeName = "NetMeter.Test.Pipe." + Guid.NewGuid().ToString("N");
        using var server = new IpcServer(local, pipeName);
        server.Start();

        using var client = new RemotePipeBackend(pipeName, connectTimeoutMs: 2000);
        Assert.True(client.TryPing());

        client.SetKillSwitch(true);
        client.ApplyProfile(LimiterProfile.Strict);

        var snap = client.GetSnapshot();
        Assert.True(snap.KillSwitch);
        Assert.Equal(LimiterProfile.Strict, snap.ActiveProfile);
        Assert.Contains(snap.Rules, r => r.App.Equals("steam", StringComparison.OrdinalIgnoreCase));

        local.Usage.AddAt(DateTime.Now, 1024, 512);
        local.AppUsage.Add(DateTime.Now, "chrome", "youtube.com", 2048, 256);
        client.ClearUsageStats();
        client.ClearAppStats();
        Assert.Equal((0L, 0L), local.Usage.Range(DateTime.Today, DateTime.Today));
        Assert.Empty(local.AppUsage.Range(DateTime.Today, DateTime.Today).Apps);

        var sched = new ScheduleRule { Id = "s1", StartHour = 9, EndHour = 18, Profile = LimiterProfile.Work, Enabled = true };
        client.UpsertSchedule(sched);
        var snap2 = client.GetSnapshot();
        Assert.Contains(snap2.Schedules!, r => r.Id == "s1");
        client.RemoveSchedule("s1");
        Assert.DoesNotContain(client.GetSnapshot().Schedules!, r => r.Id == "s1");
    }

    [Fact]
    public void AppUsageStore_AddSiteOnly_DoesNotDoubleCountApp_And_RangeWorks()
    {
        using var db = NewDb("appusage_nodup.db");
        var store = new AppUsageStore(db);
        var d1 = new DateTime(2026, 12, 10);
        var d2 = new DateTime(2026, 12, 11);

        store.Add(d1, "chrome", null, 1000, 200);
        store.AddSiteOnly(d1, "youtube.com", 800, 100);
        store.Add(d2, "chrome", null, 500, 50);
        store.Save();

        var (apps1, sites1) = store.Range(d1, d1);
        Assert.Single(apps1);
        Assert.Equal(1000, apps1[0].Down);
        Assert.Equal(200, apps1[0].Up);
        Assert.Single(sites1);
        Assert.Equal("youtube.com", sites1[0].Name);
        Assert.Equal(800, sites1[0].Down);

        Assert.Equal(1750, store.AppTotal("chrome", d1, d2));
        Assert.Equal(1200, store.AppTotal("chrome", d1, d1));
    }

    [Fact]
    public async Task UpdateChecker_Sha256Verification_And_DetailedCheckErrors()
    {
        var info = UpdateChecker.ParseReleaseJson(
            """{"tag_name":"v2.2.0","html_url":"https://github.com/incolb/Netmeter/releases/tag/v2.2.0","body":"Notes","assets":[{"name":"NetMeter-Update.zip","browser_download_url":"https://example.com/NetMeter-Update.zip"},{"name":"SHA256.txt","browser_download_url":"https://example.com/SHA256.txt"}]}""",
            "2.1.0");
        Assert.NotNull(info);
        Assert.Equal("https://example.com/SHA256.txt", info!.Sha256Url);

        string sample = Path.Combine(_tempDir, "sample.zip");
        File.WriteAllText(sample, "netmeter-live-update-payload");
        string expectedHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(sample)));
        string manifest = $"{expectedHash}  NetMeter-Update.zip\n";

        Assert.True(UpdateChecker.VerifySha256(sample, manifest, "NetMeter-Update.zip"));
        Assert.False(UpdateChecker.VerifySha256(sample, "0000000000000000000000000000000000000000000000000000000000000000  NetMeter-Update.zip", "NetMeter-Update.zip"));
        Assert.False(UpdateChecker.VerifySha256(sample, manifest, "Missing.zip"));

        var badRepo = await UpdateChecker.CheckDetailedAsync("invalid_repo_without_slash", "2.1.0");
        Assert.False(badRepo.Ok);
        Assert.NotNull(badRepo.Error);

        var redir = UpdateChecker.ParseRedirectLocation("https://github.com/incolb/Netmeter/releases/tag/v2.1.1", "incolb/Netmeter", "2.1.0");
        Assert.NotNull(redir);
        Assert.Equal("2.1.1", redir!.Version);
        Assert.Equal("https://github.com/incolb/Netmeter/releases/download/v2.1.1/NetMeter-Update.zip", redir.UpdateZipUrl);
        Assert.Equal("https://github.com/incolb/Netmeter/releases/download/v2.1.1/SHA256.txt", redir.Sha256Url);
        Assert.Null(UpdateChecker.ParseRedirectLocation("https://github.com/incolb/Netmeter/releases/tag/v2.1.1", "incolb/Netmeter", "2.1.1"));
    }

    [Fact]
    public void LimitEngine_WinDivertMode_BlocksWithoutPath_And_ClearAllRemovesRules()
    {
        using var db = NewDb("limits_wd.db");
        var fw = new FakeFirewall();
        var engine = new LimitEngine(fw, (_, _, _) => 5000, db: db) { SkipQosCaps = true };
        var now = new DateTime(2026, 12, 16, 12, 0, 0);

        engine.Upsert(new LimitRule { App = "uwpapp", ExePath = "", QuotaBytes = 1000, Enabled = true }, now);
        engine.Evaluate(now);

        Assert.Contains("uwpapp", engine.BlockedApps(now));
        Assert.Empty(fw.Blocked); // ExePath yo'q bo'lganda WinDivert darajasida bloklanadi

        engine.ClearAllFromSystem();
        Assert.Empty(engine.Rules);
        Assert.Empty(engine.BlockedApps(now));
        Assert.Empty(engine.ShaperCaps(now));
    }

    [Fact]
    public void StyleCatalog_And_WidgetStyleCatalog_SupportNeumorphismAndMonochrome()
    {
        foreach (UiStyle st in Enum.GetValues<UiStyle>())
        {
            Assert.False(string.IsNullOrWhiteSpace(StyleCatalog.DisplayName(st)));
            foreach (AppTheme th in Enum.GetValues<AppTheme>())
            {
                var t = StyleCatalog.Get(st, th);
                Assert.Matches(StyleCatalog.HexRx, t.Bg1);
                Assert.Matches(StyleCatalog.HexRx, t.Card);
                Assert.Matches(StyleCatalog.HexRx, t.CardBorder);
                Assert.Matches(StyleCatalog.HexRx, t.TextPrimary);
                Assert.Matches(StyleCatalog.HexRx, t.Accent);
                Assert.Matches(StyleCatalog.HexRx, t.SegSelected);
                Assert.Matches(StyleCatalog.HexRx, t.SegSelectedText);
                if (t.HighlightColor != null) Assert.Matches(StyleCatalog.HexRx, t.HighlightColor);
                if (t.AccentText != null) Assert.Matches(StyleCatalog.HexRx, t.AccentText);
            }
        }

        var neuLight = StyleCatalog.Get(UiStyle.Neumorphism, AppTheme.Light);
        Assert.True(neuLight.IsNeumorphic);
        Assert.True(neuLight.HasShadow);
        Assert.Equal(neuLight.Bg1, neuLight.Card);
        Assert.NotNull(neuLight.HighlightColor);
        Assert.Equal(315, neuLight.ShadowDirection);

        var monoDark = StyleCatalog.Get(UiStyle.Monochrome, AppTheme.Dark);
        Assert.True(monoDark.IsMonochrome);
        Assert.Equal("#FAFAFA", monoDark.Accent);
        Assert.Equal("#09090B", monoDark.AccentText);
        Assert.Equal("#FAFAFA", monoDark.SegSelected);
        Assert.Equal("#09090B", monoDark.SegSelectedText);

        var monoLight = StyleCatalog.Get(UiStyle.Monochrome, AppTheme.Light);
        Assert.True(monoLight.IsMonochrome);
        Assert.Equal("#18181B", monoLight.SegSelected);
        Assert.Equal("#FFFFFF", monoLight.SegSelectedText);

        var liquidLight = StyleCatalog.Get(UiStyle.LiquidGlass, AppTheme.Light);
        Assert.True(liquidLight.IsGlass);
        Assert.True(liquidLight.IsLiquidGlass);
        Assert.NotNull(liquidLight.HighlightColor);
        Assert.True(liquidLight.HasShadow);

        var glassDark = StyleCatalog.Get(UiStyle.Glass, AppTheme.Dark);
        Assert.True(glassDark.IsGlass);
        Assert.False(glassDark.IsLiquidGlass);
        Assert.NotNull(glassDark.HighlightColor);

        foreach (WidgetStyle ws in Enum.GetValues<WidgetStyle>())
        {
            Assert.False(string.IsNullOrWhiteSpace(WidgetStyleCatalog.DisplayName(ws)));
            var dn = WidgetStyleCatalog.Get(ws, night: true);
            var dy = WidgetStyleCatalog.Get(ws, night: false);
            Assert.Matches(StyleCatalog.HexRx, dn.Bg1);
            Assert.Matches(StyleCatalog.HexRx, dy.Bg1);
        }
    }

    [Fact]
    public void SpeedHistoryStore_ScheduleEngine_And_PerAppSites_Work()
    {
        using var db = NewDb("interactive24.db");

        // 1. SpeedHistoryStore
        var speed = new SpeedHistoryStore(db);
        speed.Add(18.5, 2.1, 240.0, 95.5, "Cloudflare", "Uztelecom");
        speed.Add(14.0, 1.4, 310.0, 120.0, "Cloudflare", "Uztelecom");
        var rec = speed.Recent(10);
        Assert.Equal(2, rec.Count);
        Assert.Equal(310.0, rec[0].DownMbps);
        speed.Clear();
        Assert.Empty(speed.Recent(10));

        // 2. ScheduleEngine (kunduzgi va tungi oraliqlar)
        var sched = new ScheduleEngine(db);
        sched.Upsert(new ScheduleRule { Id = "work", StartHour = 9, StartMinute = 0, EndHour = 18, EndMinute = 0, Profile = LimiterProfile.Work });
        sched.Upsert(new ScheduleRule { Id = "night", StartHour = 23, StartMinute = 0, EndHour = 7, EndMinute = 0, Profile = LimiterProfile.Normal });

        var sched2 = new ScheduleEngine(db);
        sched2.Load();
        Assert.Equal(2, sched2.Rules.Count);
        Assert.Equal(LimiterProfile.Work, sched2.ActiveProfileAt(new DateTime(2026, 12, 16, 14, 30, 0)));
        Assert.Equal(LimiterProfile.Normal, sched2.ActiveProfileAt(new DateTime(2026, 12, 16, 2, 15, 0)));
        Assert.Null(sched2.ActiveProfileAt(new DateTime(2026, 12, 16, 20, 0, 0)));

        // 3. Per-app site breakdown without double-counting app bytes
        var appStore = new AppUsageStore(db);
        var day = new DateTime(2026, 12, 16);
        appStore.Add(day, "chrome", null, 5000, 1000);
        appStore.AddSiteForApp(day, "chrome", "youtube.com", 3000, 200);
        appStore.AddSiteForApp(day, "chrome", "github.com", 1000, 300);
        appStore.Save();

        var appStore2 = new AppUsageStore(db);
        appStore2.Load();
        Assert.Equal(6000, appStore2.AppTotal("chrome", day, day)); // ikki marta sanalmagan!
        var chromeSites = appStore2.SitesForApp("chrome", day, day);
        Assert.Equal(2, chromeSites.Count);
        Assert.Equal("youtube.com", chromeSites[0].Name);
        Assert.Equal(3200, chromeSites[0].Total);
    }

    [Fact]
    public void DnsPacketCodec_ParsesQuery_And_BuildsValidBlockedResponse()
    {
        byte[] dnsQuery = DnsPacketCodec.BuildSimpleQuery("ads.doubleclick.net", txId: 0xBEEF);
        Assert.True(DnsPacketCodec.TryExtractQuery(dnsQuery, out var q));
        Assert.Equal((ushort)0xBEEF, q.TransactionId);
        Assert.Equal("ads.doubleclick.net", q.Domain);
        Assert.Equal(DnsPacketCodec.TypeA, q.QueryType);

        // IPv4 + UDP:53 so'rov paketini yig'ish
        int udpLen = 8 + dnsQuery.Length;
        int totalLen = 20 + udpLen;
        byte[] reqPkt = new byte[totalLen];
        reqPkt[0] = 0x45;
        reqPkt[2] = (byte)(totalLen >> 8);
        reqPkt[3] = (byte)(totalLen & 0xFF);
        reqPkt[8] = 64;
        reqPkt[9] = TlsSniParser.ProtoUdp;
        reqPkt[12] = 192; reqPkt[13] = 168; reqPkt[14] = 1; reqPkt[15] = 10; // Src
        reqPkt[16] = 1; reqPkt[17] = 1; reqPkt[18] = 1; reqPkt[19] = 1;      // Dst
        reqPkt[20] = 0xD4; reqPkt[21] = 0x31; // SrcPort = 54321
        reqPkt[22] = 0x00; reqPkt[23] = 53;   // DstPort = 53
        reqPkt[24] = (byte)(udpLen >> 8);
        reqPkt[25] = (byte)(udpLen & 0xFF);
        dnsQuery.CopyTo(reqPkt, 28);

        Assert.True(DnsPacketCodec.TryBuildBlockedResponse(reqPkt, out byte[] respPkt));
        Assert.True(TlsSniParser.TryParsePacket(respPkt, out var parsed));
        Assert.Equal("1.1.1.1", parsed.SrcIp);
        Assert.Equal("192.168.1.10", parsed.DstIp);
        Assert.Equal(53, parsed.SrcPort);
        Assert.Equal(54321, parsed.DstPort);
        // IPv4 header checksum 0 bo'lishi kerak (valid)
        Assert.Equal((ushort)0, DnsPacketCodec.ComputeChecksum(respPkt.AsSpan(0, 20)));
        // DNS response flags QR=1, ANCOUNT=1, RDATA=0.0.0.0
        var dnsResp = respPkt.AsSpan(parsed.PayloadOffset, parsed.PayloadLength);
        Assert.Equal((ushort)0xBEEF, System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(dnsResp.Slice(0, 2)));
        Assert.True((System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(dnsResp.Slice(2, 2)) & 0x8000) != 0);
        Assert.Equal((ushort)1, System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(dnsResp.Slice(6, 2)));
        Assert.Equal(0, dnsResp[^1] | dnsResp[^2] | dnsResp[^3] | dnsResp[^4]);
    }

    [Fact]
    public void DnsShieldEngine_BlocksAdsSubdomains_SupportsWhitelist_Parser_And_Ipc()
    {
        using var db = NewDb("shield.db");
        var shield = new DnsShieldEngine(db, Path.Combine(_tempDir, "shield-lists"));
        shield.Load();

        // 1. Ichki baza va subdomain suffix match
        var d1 = shield.Evaluate("pagead.sub.doubleclick.net", "chrome", "A", "DNS");
        Assert.True(d1.Blocked);
        Assert.Equal(ShieldCategory.Ads, d1.Category);

        var d2 = shield.Evaluate("vortex.data.microsoft.com", "svchost", "A", "DNS");
        Assert.True(d2.Blocked);
        Assert.Equal(ShieldCategory.Telemetry, d2.Category);

        var d3 = shield.Evaluate("github.com", "chrome", "A", "DNS");
        Assert.False(d3.Blocked);

        // 2. Whitelist ustuvorligi
        shield.AddCustomRule("doubleclick.net", isAllow: true);
        Assert.False(shield.CheckOnly("sub.doubleclick.net").Blocked);

        // 3. Shaxsiy Blocklist
        shield.AddCustomRule("banner.example.uz", isAllow: false);
        var d4 = shield.Evaluate("cdn.banner.example.uz", "chrome", "A", "DNS");
        Assert.True(d4.Blocked);
        Assert.Equal(ShieldCategory.Custom, d4.Category);

        // 4. AdGuard + Hosts + Wildcard + Exception + Path-rule rejection parseri
        var parsed = DnsShieldEngine.ParseBlocklistText("""
            ! Comment line
            ||tracker.testsite.org^
            ||yandex.ru/ads^
            ||safe.example.com^
            @@||safe.example.com^
            *.popunder.cc
            0.0.0.0 ads.sample.net # inline comment
            127.0.0.1 localhost
            plain-ad.domain.io
            """);
        Assert.Contains("tracker.testsite.org", parsed);
        Assert.Contains("popunder.cc", parsed);
        Assert.Contains("ads.sample.net", parsed);
        Assert.Contains("plain-ad.domain.io", parsed);
        Assert.DoesNotContain("yandex.ru", parsed); // yo'l qoidasi butun saytni bloklamasligi shart!
        Assert.DoesNotContain("safe.example.com", parsed); // @@|| istisno qoidasi!
        Assert.DoesNotContain("localhost", parsed);

        // 4b. TCP RST generatori (HTTPS SNI tezkor bloklash uchun)
        byte[] tcpReq = new byte[45];
        tcpReq[0] = 0x45; tcpReq[3] = 45; tcpReq[8] = 64; tcpReq[9] = TlsSniParser.ProtoTcp;
        tcpReq[12] = 10; tcpReq[13] = 0; tcpReq[14] = 0; tcpReq[15] = 2;
        tcpReq[16] = 93; tcpReq[17] = 184; tcpReq[18] = 216; tcpReq[19] = 34;
        tcpReq[20] = 0xC3; tcpReq[21] = 0x50; // 50000
        tcpReq[22] = 0x01; tcpReq[23] = 0xBB; // 443
        tcpReq[32] = 0x50; // data offset = 5
        Assert.True(DnsPacketCodec.TryBuildTcpReset(tcpReq, out byte[] rstPkt));
        Assert.True(TlsSniParser.TryParsePacket(rstPkt, out var rstParsed));
        Assert.Equal("93.184.216.34", rstParsed.SrcIp);
        Assert.Equal("10.0.0.2", rstParsed.DstIp);
        Assert.Equal(443, rstParsed.SrcPort);
        Assert.Equal(50000, rstParsed.DstPort);
        Assert.Equal((byte)0x14, rstPkt[33]); // RST | ACK
        Assert.Equal((ushort)0, DnsPacketCodec.ComputeChecksum(rstPkt.AsSpan(0, 20)));

        // 5. SQLite saqlash va qayta yuklash
        shield.SaveStats();
        var shield2 = new DnsShieldEngine(db, Path.Combine(_tempDir, "shield-lists"));
        shield2.Load();
        var snap = shield2.GetSnapshot();
        Assert.True(snap.BlockedToday >= 3);
        Assert.Contains("banner.example.uz", snap.CustomBlock);
        Assert.Contains("doubleclick.net", snap.CustomAllow);

        // 6. Named Pipe IPC roundtrip (Shield)
        using var local = new LocalBackend(startLoops: false, db: db, settings: new AppSettings());
        string pipeName = "NetMeter.Shield.Pipe." + Guid.NewGuid().ToString("N");
        using var server = new IpcServer(local, pipeName);
        server.Start();
        using var client = new RemotePipeBackend(pipeName, connectTimeoutMs: 2000);
        client.AddShieldCustomRule("popups.badsite.com", isAllow: false);
        var remoteSnap = client.GetShieldSnapshot();
        Assert.Contains("popups.badsite.com", remoteSnap.CustomBlock);
        client.RemoveShieldCustomRule("popups.badsite.com");
        Assert.DoesNotContain("popups.badsite.com", client.GetShieldSnapshot().CustomBlock);

        // 7. Sandbox TestShieldDomain IPC orqali
        var testRes = client.TestShieldDomain("x9k2m7q1.streamcash.xyz");
        Assert.True(testRes.Blocked);
        Assert.True(testRes.Score >= 60);
    }

    [Fact]
    public void AdHunterTerminator_CnameCloaking_HttpHost_DoH_And_BrowserExtension_Work()
    {
        // 1. Ad-Hunter evristikasi (zero-day RTB/SSP/Popunder DGA va safe-list himoyasi)
        Assert.True(AdHunterHeuristics.Analyze("rtb-eu.unknown-dsp.net", ShieldMode.Strict).IsThreat);
        Assert.True(AdHunterHeuristics.Analyze("x9k2m7q1.streamcash.xyz", ShieldMode.Terminator).IsThreat);
        Assert.False(AdHunterHeuristics.Analyze("x9k2m7q1.streamcash.xyz", ShieldMode.Standard).IsThreat);
        Assert.False(AdHunterHeuristics.Analyze("github.com", ShieldMode.Terminator).IsThreat);
        Assert.False(AdHunterHeuristics.Analyze("youtube.com", ShieldMode.Terminator).IsThreat);
        Assert.False(AdHunterHeuristics.Analyze("avatars.mds.yandex.net", ShieldMode.Terminator).IsThreat);
        Assert.False(AdHunterHeuristics.Analyze("yastatic.net", ShieldMode.Terminator).IsThreat);
        Assert.False(AdHunterHeuristics.Analyze("payme.uz", ShieldMode.Terminator).IsThreat);
        Assert.False(AdHunterHeuristics.Analyze("downloads.example.org", ShieldMode.Terminator).IsThreat);

        // 2. DoH bypass & direct DoH IP detektori
        using var db = NewDb("terminator.db");
        var shield = new DnsShieldEngine(db, Path.Combine(_tempDir, "term-lists"));
        Assert.True(shield.CheckOnly("dns.yandex.ru").Blocked);
        Assert.True(shield.CheckOnly("cloudflare-dns.com").Blocked);
        Assert.True(DnsShieldEngine.IsDirectDohIp("8.8.8.8"));
        Assert.True(DnsShieldEngine.IsDirectDohIp("77.88.8.8"));
        Assert.False(DnsShieldEngine.IsDirectDohIp("192.168.1.1"));

        // 3. HTTP Host sarlavha parseri
        byte[] httpPayload = System.Text.Encoding.ASCII.GetBytes("GET /ad.js HTTP/1.1\r\nHost: banner.adnet.ru:80\r\nUser-Agent: Test\r\n\r\n");
        Assert.True(DnsPacketCodec.TryExtractHttpHost(httpPayload, out string httpHost));
        Assert.Equal("banner.adnet.ru", httpHost);

        // 4. CNAME Cloaking DNS javob parseri + NXDOMAIN rewrite + o'rganish
        // DNS javob: Question=m.shop.uz, Answer CNAME -> mc.yandex.ru
        byte[] q = DnsPacketCodec.BuildSimpleQuery("m.shop.uz", 0x4242);
        byte[] cnameRdata = new byte[] { 2, (byte)'m', (byte)'c', 6, (byte)'y', (byte)'a', (byte)'n', (byte)'d', (byte)'e', (byte)'x', 2, (byte)'r', (byte)'u', 0 };
        byte[] dnsResp = new byte[q.Length + 12 + cnameRdata.Length];
        q.CopyTo(dnsResp, 0);
        dnsResp[2] = 0x81; dnsResp[3] = 0x80; // QR=1, RD=1, RA=1
        dnsResp[7] = 1; // ANCOUNT=1
        int aOff = q.Length;
        dnsResp[aOff] = 0xC0; dnsResp[aOff + 1] = 0x0C; // pointer -> m.shop.uz
        dnsResp[aOff + 3] = 5; // TYPE=CNAME
        dnsResp[aOff + 5] = 1; // CLASS=IN
        dnsResp[aOff + 11] = (byte)cnameRdata.Length;
        cnameRdata.CopyTo(dnsResp, aOff + 12);

        Assert.True(DnsPacketCodec.TryExtractResponseCnames(dnsResp, out string qDom, out var cnames));
        Assert.Equal("m.shop.uz", qDom);
        Assert.Contains("mc.yandex.ru", cnames);

        // Kiruvchi IPv4+UDP:53 paketni NXDOMAIN ga qayta yozish
        int udpLen = 8 + dnsResp.Length;
        int totalLen = 20 + udpLen;
        byte[] inPkt = new byte[totalLen];
        inPkt[0] = 0x45; inPkt[2] = (byte)(totalLen >> 8); inPkt[3] = (byte)(totalLen & 0xFF);
        inPkt[8] = 64; inPkt[9] = TlsSniParser.ProtoUdp;
        inPkt[12] = 1; inPkt[13] = 1; inPkt[14] = 1; inPkt[15] = 1;
        inPkt[16] = 192; inPkt[17] = 168; inPkt[18] = 1; inPkt[19] = 5;
        inPkt[21] = 53; inPkt[22] = 0xC0; inPkt[23] = 0x01;
        inPkt[24] = (byte)(udpLen >> 8); inPkt[25] = (byte)(udpLen & 0xFF);
        dnsResp.CopyTo(inPkt, 28);

        Assert.True(DnsPacketCodec.TryRewriteInboundResponseToBlocked(inPkt, out byte[] rewritten));
        Assert.Equal((ushort)0, DnsPacketCodec.ComputeChecksum(rewritten.AsSpan(0, 20)));
        Assert.Equal((byte)0x83, rewritten[31]); // RCODE=3 (NXDOMAIN)

        shield.RecordCnameCloakBlock("m.shop.uz", "mc.yandex.ru", "browser");
        Assert.True(shield.CheckOnly("m.shop.uz").Blocked);

        // 5. Browser Ad-Terminator Manifest V3 kengaytma generatori
        string extDir = BrowserTerminatorService.EnsureExtensionGenerated(Path.Combine(_tempDir, "ext"));
        Assert.True(File.Exists(Path.Combine(extDir, "manifest.json")));
        Assert.True(File.Exists(Path.Combine(extDir, "rules.json")));
        Assert.True(File.Exists(Path.Combine(extDir, "cosmetic.css")));
        Assert.True(File.Exists(Path.Combine(extDir, "hunter.js")));
    }

    [Fact]
    public void AntiBanner_UrlFilter_CustomFilterUrls_SmartAntiPorn_And_Analytics_Work()
    {
        // 1. Aqlli Anti-Porn evristikasi (TLD + token + safe-word himoyasi)
        Assert.True(AdHunterHeuristics.AnalyzeAdult("supervideo.xxx").IsThreat);
        Assert.True(AdHunterHeuristics.AnalyzeAdult("new-pornhd-stream.net").IsThreat);
        Assert.True(AdHunterHeuristics.AnalyzeAdult("free-hentai-hub.org").IsThreat);
        Assert.False(AdHunterHeuristics.AnalyzeAdult("camera.example.com").IsThreat);
        Assert.False(AdHunterHeuristics.AnalyzeAdult("essex.ac.uk").IsThreat);
        Assert.False(AdHunterHeuristics.AnalyzeAdult("campus.edu.uz").IsThreat);

        // 2. Enforced SafeSearch DNS VIP javobi (www.google.com -> 216.239.38.120)
        using var db = NewDb("shield32.db");
        var shield = new DnsShieldEngine(db, Path.Combine(_tempDir, "lists32"));
        shield.Load();
        var cfg = shield.GetSnapshot().Config;
        cfg.SmartAntiPorn = true;
        cfg.EnforceSafeSearch = true;
        shield.UpdateConfig(cfg);

        Assert.True(shield.TryGetSafeSearchIp("www.google.com", out var vip));
        Assert.Equal((216, 239, 38, 120), ((int)vip.A, (int)vip.B, (int)vip.C, (int)vip.D));

        byte[] gq = DnsPacketCodec.BuildSimpleQuery("www.google.com", 0x7777);
        int udpLen = 8 + gq.Length;
        int totalLen = 20 + udpLen;
        byte[] reqPkt = new byte[totalLen];
        reqPkt[0] = 0x45; reqPkt[2] = (byte)(totalLen >> 8); reqPkt[3] = (byte)(totalLen & 0xFF);
        reqPkt[8] = 64; reqPkt[9] = TlsSniParser.ProtoUdp;
        reqPkt[12] = 192; reqPkt[13] = 168; reqPkt[14] = 0; reqPkt[15] = 2;
        reqPkt[16] = 1; reqPkt[17] = 1; reqPkt[18] = 1; reqPkt[19] = 1;
        reqPkt[20] = 0xD0; reqPkt[21] = 0x01; reqPkt[23] = 53;
        reqPkt[24] = (byte)(udpLen >> 8); reqPkt[25] = (byte)(udpLen & 0xFF);
        gq.CopyTo(reqPkt, 28);

        Assert.True(DnsPacketCodec.TryBuildSafeSearchResponse(reqPkt, vip.A, vip.B, vip.C, vip.D, out byte[] ssResp));
        Assert.Equal((ushort)0, DnsPacketCodec.ComputeChecksum(ssResp.AsSpan(0, 20)));
        Assert.Equal(216, ssResp[^4]);
        Assert.Equal(239, ssResp[^3]);
        Assert.Equal(38, ssResp[^2]);
        Assert.Equal(120, ssResp[^1]);

        // 3. URL-Filtr + HTTP request parser
        byte[] httpReq = System.Text.Encoding.ASCII.GetBytes("GET /promo/banner/top.js HTTP/1.1\r\nHost: news.example.uz\r\n\r\n");
        Assert.True(DnsPacketCodec.TryExtractHttpRequest(httpReq, out string host, out string path));
        Assert.Equal("news.example.uz", host);
        Assert.Equal("/promo/banner/top.js", path);

        var urlDec = shield.EvaluateUrl(host, path, "browser");
        Assert.True(urlDec.Blocked);
        Assert.Equal(ShieldCategory.UrlFilter, urlDec.Category);

        shield.UpsertUrlRule(new UrlFilterRule { Id = "u1", Pattern = "*special-promo.uz/popup*", Category = "CustomURL", Enabled = true });
        Assert.True(shield.EvaluateUrl("special-promo.uz", "/popup123.js", "browser").Blocked);
        shield.RemoveUrlRule("u1");

        // 4. Aqlli Anti-Porn + Ad-Hunter maxsus statistikasi + 7 kunlik grafik + Per-App
        Assert.True(shield.Evaluate("newsite.xxx", "browser", "A", "DNS").Blocked);
        Assert.True(shield.Evaluate("x9k2m7q1.streamcash.xyz", "chrome", "A", "DNS").Blocked);
        shield.SaveStats();

        var snap = shield.GetSnapshot();
        Assert.True(snap.UrlFilterBlockedToday >= 2);
        Assert.True(snap.AntiBannerBlockedToday >= 2);
        Assert.True(snap.AntiPornBlockedToday >= 1);
        Assert.True(snap.HunterBlockedToday >= 1);
        Assert.Equal(7, snap.Last7Days!.Count);
        Assert.Contains(snap.TopBlockedApps!, a => a.App == "browser");

        // 5. Custom Filter URL SQLite + IPC
        Assert.Null(shield.AddCustomFilterUrl("bad", "ftp://invalid", "Ads"));
        var added = shield.AddCustomFilterUrl("MyList", "https://example.com/list.txt", "Ads");
        Assert.NotNull(added);
        shield.ToggleCustomFilterUrl(added!.Id, false);
        Assert.Contains(shield.GetSnapshot().CustomFilters!, f => f.Id == added.Id && !f.Enabled);
        shield.RemoveCustomFilterUrl(added.Id);
        Assert.DoesNotContain(shield.GetSnapshot().CustomFilters!, f => f.Id == added.Id);

        // 6. Browser Extension dinamik SafeSearch + URL-rule sinxronizatsiyasi
        string extDir = BrowserTerminatorService.EnsureExtensionGenerated(
            Path.Combine(_tempDir, "ext32"), cfg,
            new List<UrlFilterRule> { new() { Pattern = "*/custom-banner/*", Enabled = true } });
        Assert.Contains("*/custom-banner/*", File.ReadAllText(Path.Combine(extDir, "rules.json")));
        Assert.Contains("NM_SAFE_SEARCH = true", File.ReadAllText(Path.Combine(extDir, "hunter.js")));
        Assert.True(File.Exists(Path.Combine(extDir, "main_hunter.js")));
        Assert.Contains("<VAST version=\"3.0\"></VAST>", File.ReadAllText(Path.Combine(extDir, "main_hunter.js")));

        // 7. 4 ta Himoya Darajasi (ProtectionLevel) + Modulli PacketPipeline testi
        var lvlCfg = new ShieldConfig();
        lvlCfg.ApplyLevel(ProtectionLevel.Light);
        Assert.False(lvlCfg.BlockQuic);
        Assert.False(lvlCfg.SmartAntiPorn);
        lvlCfg.ApplyLevel(ProtectionLevel.Family);
        Assert.True(lvlCfg.SmartAntiPorn);
        Assert.True(lvlCfg.BlockDohBypass);
        Assert.Equal(ShieldMode.Terminator, lvlCfg.Mode);

        // Pre-roll VAST URL-Filter testi
        Assert.True(shield.EvaluateUrl("stream.example.tv", "/player/preroll/vast.xml", "browser").Blocked);

        // PacketPipeline plagin konveyeri testi (DNS + HTTP:80)
        var pipe = new PacketPipeline();
        pipe.Register(new DnsShieldPacketInspector(shield));
        pipe.Register(new WebAdTerminatorInspector(shield, new DnsMap()));

        Assert.True(TlsSniParser.TryParsePacket(reqPkt, out var parsedG));
        var pCtx = new PacketContext
        {
            RawPacket = reqPkt,
            Parsed = parsedG,
            Payload = reqPkt.AsSpan(parsedG.PayloadOffset, parsedG.PayloadLength),
            Outbound = true,
            App = "browser"
        };
        var pAct = pipe.Execute(in pCtx);
        Assert.Equal(PacketActionKind.InjectReply, pAct.Kind);
        Assert.True(pipe.InspectedCount >= 1);
        Assert.True(pipe.RepliedCount >= 1);
    }

    [Fact]
    public void NetMeter40_LanRadar_GeoFirewall_NightWatch_And_Automation_Work()
    {
        using var db = NewDb("netmeter40.db");

        // 1. LAN Radar: OUI vendor lookup & SQLite trust persistence
        Assert.Equal("AA:BB:CC:DD:EE:FF", LanRadarService.NormalizeMac("aa-bb-cc-dd-ee-ff"));
        Assert.Equal("Apple", LanRadarService.LookupVendor("3C:15:C2:11:22:33"));
        Assert.Equal("TP-Link", LanRadarService.LookupVendor("50:C7:BF:00:01:02"));

        var lan = new LanRadarService(db);
        lan.Load();
        lan.SetDeviceTrust("3c-15-c2-11-22-33", "My MacBook", true);
        var lan2 = new LanRadarService(db);
        lan2.Load();
        // Reloaded successfully without throwing and persisted into SQLite
        int savedLan = db.Query(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM lan_devices WHERE mac = '3C:15:C2:11:22:33' AND trusted = 1;";
            return Convert.ToInt32(cmd.ExecuteScalar());
        });
        Assert.Equal(1, savedLan);

        // 2. GeoFirewall + PacketPipeline plugin
        var geo = new GeoFirewallService(db);
        geo.Load();
        geo.SetCountryBlocked("DE", true);
        Assert.True(geo.HasBlockedCountries);
        Assert.True(geo.IsIpBlocked("155.133.226.1")); // Valve DE prefix
        Assert.False(geo.IsIpBlocked("192.168.1.1"));  // Private LAN never blocked
        Assert.False(geo.IsIpBlocked("1.1.1.1"));      // US not blocked

        var geo2 = new GeoFirewallService(db);
        geo2.Load();
        Assert.Contains("DE", geo2.GetBlockedCountries());

        // PacketPipeline with GeoFirewallPacketInspector drops UDP packet to blocked country
        var pipe = new PacketPipeline();
        pipe.Register(new GeoFirewallPacketInspector(geo));
        byte[] udpPkt = new byte[28];
        udpPkt[0] = 0x45; udpPkt[3] = 28; udpPkt[8] = 64; udpPkt[9] = TlsSniParser.ProtoUdp;
        udpPkt[12] = 192; udpPkt[13] = 168; udpPkt[14] = 1; udpPkt[15] = 5;
        udpPkt[16] = 155; udpPkt[17] = 133; udpPkt[18] = 226; udpPkt[19] = 1; // DE
        udpPkt[20] = 0x10; udpPkt[22] = 0x01; udpPkt[23] = 0xBB; udpPkt[25] = 8;
        Assert.True(TlsSniParser.TryParsePacket(udpPkt, out var parsedUdp));
        var ctx = new PacketContext
        {
            RawPacket = udpPkt,
            Parsed = parsedUdp,
            Payload = ReadOnlySpan<byte>.Empty,
            Outbound = true,
            App = "testapp"
        };
        Assert.Equal(PacketActionKind.Drop, pipe.Execute(in ctx).Kind);
        geo.SetCountryBlocked("DE", false);
        Assert.Equal(PacketActionKind.Pass, pipe.Execute(in ctx).Kind);

        // 3. Night Watch AnomalyDetectorService
        var watch = new AnomalyDetectorService();
        var t0 = new DateTime(2026, 12, 17, 2, 30, 0); // 02:30 (night)
        // Seed initial known apps
        watch.Evaluate(new[] { ("chrome", (string?)"C:\\Program Files\\chrome.exe", 1000.0, 100.0) }, Array.Empty<ActiveConnection>(), t0);
        // Trigger TempExe, NightUpload, NewApp & SuspiciousPort
        watch.Evaluate(
            new[]
            {
                ("suspicious_tool", (string?)"C:\\Users\\user\\AppData\\Local\\Temp\\dropper.exe", 8000.0, 4_000_000.0)
            },
            new[]
            {
                new ActiveConnection("TCP", "suspicious_tool", 999, "192.168.1.5", 50000, "45.33.32.156", 4444, "ESTABLISHED")
            },
            t0.AddSeconds(5));
        var anomalies = watch.Recent(20);
        Assert.Contains(anomalies, a => a.Kind == "TempExe" && a.Severity == "Critical");
        Assert.Contains(anomalies, a => a.Kind == "NightUpload" && a.Severity == "Medium");
        Assert.Contains(anomalies, a => a.Kind == "SuspiciousPort" && a.Severity == "Critical");
        Assert.Contains(anomalies, a => a.Kind == "NewApp");

        // 4. AutomationEngine (IF -> THEN + Autopilot + VPN Kill Switch)
        var auto = new AutomationEngine(db);
        auto.Load();
        auto.ConfigureAutopilot(gamingAutopilot: true, ssidAutoProfile: true, vpnKillSwitch: true);
        auto.Upsert(new AutomationRule
        {
            Id = "plan80",
            Name = "Plan >= 80%",
            Trigger = AutomationTrigger.DataPlanPercent,
            Threshold = 80,
            Action = AutomationAction.ProfileStrict,
            Enabled = true
        });

        var auto2 = new AutomationEngine(db);
        auto2.Load();
        Assert.True(auto2.GetStatus().VpnKillSwitchEnabled);
        Assert.Single(auto2.Rules);

        var nowUtc = new DateTime(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc);
        // Step A: VPN connected, plan 50% -> nothing fires
        var f1 = auto2.Evaluate(100_000, 50, new VpnStatusInfo(true, "WireGuard", "10.0.0.2", false, "HomeWiFi"), nowUtc);
        Assert.Empty(f1);

        // Step B: VPN drops + plan hits 85% -> both VPN Kill Switch & DataPlanPercent fire!
        var f2 = auto2.Evaluate(100_000, 85, new VpnStatusInfo(false, "", "", false, "HomeWiFi"), nowUtc.AddSeconds(10));
        Assert.Contains(f2, x => x.Action == AutomationAction.EnableKillSwitch);
        Assert.Contains(f2, x => x.Action == AutomationAction.ProfileStrict && x.Rule.Id == "plan80");
    }

    [Fact]
    public void LocalBackend_LiveTrafficTable_TracksAppsPlatformsSites_PeakAndSession()
    {
        using var db = NewDb("livetable.db");
        using var backend = new LocalBackend(startLoops: false, db: db, settings: new AppSettings());

        // Simulyatsiya: System (pid=4) -> googlevideo.com (YouTube) ga real-vaqt trafik
        backend.Etw.Dns.Add("142.250.74.206", "rr1---sn.googlevideo.com");
        backend.Etw.Aggregator.Record(4, download: true, bytes: 500_000, remoteIp: "142.250.74.206");
        backend.Etw.Aggregator.Record(4, download: false, bytes: 50_000, remoteIp: "142.250.74.206");
        backend.TickOnce(DateTime.Now);

        var snap = backend.GetSnapshot();
        Assert.NotNull(snap.LiveApps);
        Assert.NotNull(snap.LivePlatforms);
        Assert.NotNull(snap.LiveSites);

        var app = snap.LiveApps!.FirstOrDefault(a => a.Name.Equals("System", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(app);
        Assert.True(app!.DownBps > 0);
        Assert.True(app.PeakBps >= app.DownBps);
        Assert.Equal(500_000, app.SessionDown);
        Assert.Equal(50_000, app.SessionUp);
        Assert.Equal("YouTube", app.Related);

        var yt = snap.LivePlatforms!.FirstOrDefault(p => p.Name.Equals("YouTube", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(yt);
        Assert.True(yt!.DownBps > 0);
        Assert.Equal(500_000, yt.SessionDown);
        Assert.Equal("System", yt.Related);

        var site = snap.LiveSites!.FirstOrDefault(s => s.Name.Contains("googlevideo.com", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(site);
        Assert.True(site!.DownBps > 0);
        Assert.Equal("System", site.Related);

        // Keyingi bo'sh soniyada tezlik pasayadi, lekin PeakBps va Session saqlanadi
        backend.TickOnce(DateTime.Now.AddSeconds(1));
        var snap2 = backend.GetSnapshot();
        var yt2 = snap2.LivePlatforms!.First(p => p.Name.Equals("YouTube", StringComparison.OrdinalIgnoreCase));
        Assert.True(yt2.DownBps < yt.DownBps);
        Assert.Equal(yt.PeakBps, yt2.PeakBps);
        Assert.Equal(500_000, yt2.SessionDown);
    }

    [Fact]
    public void AdvancedAnalytics_Categories_Cost_Stream_Isp_Html_And_EncryptedBackup()
    {
        // #11 Sunburst Categories
        var slices = AppCategoryCatalog.GroupForSunburst(new[]
        {
            new UsageItem("chrome", 500_000_000, 10_000_000),
            new UsageItem("telegram", 100_000_000, 20_000_000),
            new UsageItem("steam", 800_000_000, 5_000_000)
        });
        Assert.Equal(3, slices.Count);
        Assert.Equal("O'yinlar", slices[0].Category);

        // #12 Cost Calculator
        Assert.Equal(5000.0, TrafficCostCalculator.Calculate(2L * 1024 * 1024 * 1024, 2500.0), 1);
        Assert.Contains("UZS", TrafficCostCalculator.FormatCost(1024L * 1024 * 1024, 1500.0, "UZS"));

        // #14 Stream Readiness
        var sr = AdvancedAnalyticsService.EvaluateStreamReadiness(80, 30, 18);
        Assert.True(sr.Ready4kHdr && sr.Ready1080p60 && sr.ReadyZoomHd && sr.ReadyCloudGaming);

        // #17 Shield Savings
        var sav = AdvancedAnalyticsService.EstimateShieldSavings(1000);
        Assert.True(sav.SavedMb > 30 && sav.SavedMinutes > 2);

        // #37 ISP Passport & #36 HTML Report
        var isp = AdvancedAnalyticsService.BuildIspPassport("UzTelecom", 100, 50,
            new List<SpeedTestRecord> { new(1, DateTime.UtcNow, 15, 2, 95, 48, "Tashkent", "UzTelecom") }, 99.8, 0);
        Assert.Equal("A+", isp.Grade);
        string html = AdvancedAnalyticsService.GenerateHtmlReport(DateTime.Now,
            new List<UsageRow> { new(DateTime.Today, 1_000_000, 200_000) },
            new List<UsageItem> { new("chrome", 1_000_000, 200_000) },
            99.8, new(), sav, isp, new AppSettings());
        Assert.Contains("NetMeter Tarmoq Hisoboti", html);
        Assert.Contains("window.print()", html);

        // #39 Encrypted .nmbackup roundtrip + wrong password check
        var payload = new BackupBundlePayload
        {
            Settings = new AppSettings { PricePerGb = 1200, CurrencySymbol = "UZS", SoundAlertsEnabled = true },
            BlockedCountries = new List<string> { "KP", "IR" }
        };
        byte[] enc = BackupBundleService.Encrypt(payload, "SecretPass!2026");
        var dec = BackupBundleService.Decrypt(enc, "SecretPass!2026");
        Assert.Equal(1200, dec.Settings!.PricePerGb);
        Assert.Contains("KP", dec.BlockedCountries!);
        Assert.ThrowsAny<Exception>(() => BackupBundleService.Decrypt(enc, "WrongPassword"));
    }

    [Fact]
    public void DefenseExtras_EncryptionAudit_Quotas_Downloads_Idle_VpnCompare_And_WeeklyMatrix()
    {
        using var db = NewDb("extras42.db");

        // #19 Encryption Audit (HTTP:80 vs TLS:443)
        var audit = EncryptionAuditService.Evaluate(new[]
        {
            new ActiveConnection("TCP", "chrome", 100, "192.168.1.5", 50000, "93.184.216.34", 443, "ESTABLISHED"),
            new ActiveConnection("TCP", "legacy", 101, "192.168.1.5", 50001, "93.184.216.34", 80, "ESTABLISHED")
        });
        Assert.Equal(1, audit.EncryptedCount);
        Assert.Equal(1, audit.PlaintextCount);
        Assert.Equal(50, audit.HygieneScore);

        // #13 Download History (50 MB+ sustained)
        var dl = new DownloadHistoryStore(db);
        var t0 = DateTime.UtcNow;
        dl.TrackTick("steam", "steampowered.com", 30L * 1024 * 1024, t0);
        dl.TrackTick("steam", "steampowered.com", 30L * 1024 * 1024, t0.AddSeconds(1));
        var finished = dl.FlushCompleted(t0.AddSeconds(8));
        Assert.Single(finished);
        Assert.Single(dl.GetRecent(10));

        // #15 Idle Usage Store
        var idle = new IdleUsageStore(db);
        idle.Record(DateTime.Now, "OneDrive", 200_000_000, 50_000_000);
        Assert.Equal(250_000_000, idle.GetRange(DateTime.Today, DateTime.Today).First().Total);

        // #24 App Quota Store
        var qs = new AppQuotaStore(db);
        qs.Upsert(new AppQuotaRule("chrome", 2L * 1024 * 1024 * 1024, "Throttle", 262_144, true));
        var qs2 = new AppQuotaStore(db);
        qs2.Load();
        Assert.Equal(2L * 1024 * 1024 * 1024, qs2.Get("chrome")!.DailyLimitBytes);

        // #28 VPN Comparator
        var vc = new VpnCompareStore(db);
        vc.Save(false, "Direct", 100, 50, 15, "1.2.3.4");
        vc.Save(true, "WireGuard", 80, 40, 35, "5.6.7.8");
        var cmp = vc.GetLatestComparison();
        Assert.Equal(-20.0, cmp.DownDeltaPct);
        Assert.Equal(20.0, cmp.PingDeltaMs);

        // #9 7x24 Weekly Hour Matrix
        var usage = new UsageStore(db);
        usage.AddAt(new DateTime(DateTime.Today.Year, DateTime.Today.Month, DateTime.Today.Day, 14, 10, 0), 5_000_000, 1_000_000);
        var mat = usage.WeeklyHourMatrix(7);
        int dow = ((int)DateTime.Today.DayOfWeek + 6) % 7;
        Assert.True(mat[dow, 14] >= 6_000_000);
    }

    [Fact]
    public void ProEngineering_SimpleAdvanced_Protocols_Hosts_GeoWhitelist_Miner_Groups_Sessions_Budget()
    {
        using var db = NewDb("pro60.db");

        // Simple vs Advanced mode default + normalization
        var s = new AppSettings();
        Assert.Equal(UiExperienceMode.Simple, s.ExperienceMode);
        Assert.False(s.IsAdvanced);
        s.ExperienceMode = UiExperienceMode.Advanced;
        Assert.True(s.IsAdvanced);

        // #45 Protocol Mix Analyzer
        var proto = ProtocolMixAnalyzer.Analyze(new[]
        {
            new ActiveConnection("TCP", "chrome", 1, "192.168.1.2", 50000, "1.1.1.1", 443, "ESTABLISHED"),
            new ActiveConnection("UDP", "chrome", 1, "192.168.1.2", 50001, "1.1.1.1", 443, "OPEN"),
            new ActiveConnection("UDP", "zoom", 2, "192.168.1.2", 50002, "8.8.8.8", 3478, "OPEN")
        });
        Assert.Contains(proto, x => x.Protocol == "HTTPS/TLS");
        Assert.Contains(proto, x => x.Protocol == "QUIC/HTTP3");
        Assert.Contains(proto, x => x.Protocol == "Video/RTP");

        // #47 Hosts File Service (disposable temp file)
        string tmpHosts = Path.Combine(Path.GetDirectoryName(db.DbPath)!, "hosts.tmp");
        File.WriteAllText(tmpHosts, "127.0.0.1 localhost\n");
        var addRes = HostsFileService.AddEntry("0.0.0.0", "ads.test.local", "Test", tmpHosts);
        Assert.True(addRes.Ok);
        Assert.Contains(HostsFileService.ReadEntries(tmpHosts), e => e.Host == "ads.test.local");
        Assert.True(HostsFileService.RemoveEntry("ads.test.local", tmpHosts).Ok);
        Assert.DoesNotContain(HostsFileService.ReadEntries(tmpHosts), e => e.Host == "ads.test.local");

        // #48 GeoFirewall Whitelist Mode
        var geo = new GeoFirewallService(db);
        geo.RegisterIpCountry("1.1.1.1", "US");
        geo.RegisterIpCountry("9.9.9.9", "KP");
        geo.ConfigureWhitelist(true, "UZ,US");
        Assert.False(geo.IsIpBlocked("1.1.1.1"));
        Assert.True(geo.IsIpBlocked("9.9.9.9"));

        // #49 Crypto-Miner Detector
        var miners = MinerBeaconDetector.Scan(new[]
        {
            new ActiveConnection("TCP", "xmrig", 77, "192.168.1.2", 51000, "45.33.32.156", 3333, "ESTABLISHED")
        }, new[] { "pool.supportxmr.com" });
        Assert.True(miners.Count >= 2);

        // #53 App Groups & #54 Domain Throttles
        var grp = new AppGroupStore(db);
        grp.Upsert(new AppGroupRule("Brauzerlar", "chrome,msedge", 5_000_000, true));
        Assert.Single(grp.GetAll());
        var dom = new DomainThrottleStore(db);
        dom.Upsert(new DomainThrottleRule("youtube.com", 2_000_000, true));
        Assert.Single(dom.GetAll());

        // #59 Daily Allowance + #60 Weekly Trends + #61 Best Time + #62 Session Tagging
        var usage = new UsageStore(db);
        usage.AddAt(DateTime.Now, 2L * 1024 * 1024 * 1024, 0);
        s.DataPlanEnabled = true;
        s.PlanLimitBytes = 60L * 1024 * 1024 * 1024;
        var budget = ProAnalyticsExtras.ComputeDailyBudget(s, usage, DateTime.Now);
        Assert.True(budget.DailyAllowanceBytes > 0);

        var appUsage = new AppUsageStore(db);
        appUsage.Add(DateTime.Today.AddDays(-9), "chrome", null, 100_000_000, 0);
        appUsage.Add(DateTime.Today, "chrome", null, 200_000_000, 0);
        var trends = ProAnalyticsExtras.ComputeWeeklyTrends(appUsage, DateTime.Today);
        Assert.Equal(100.0, trends["chrome"]);

        var advice = ProAnalyticsExtras.RecommendBestSpeedWindow(new(), usage);
        Assert.False(string.IsNullOrWhiteSpace(advice.BestWindow));

        var sess = new SessionTagStore(db);
        sess.Save("Revit Upload", DateTime.UtcNow.AddMinutes(-10), DateTime.UtcNow, 50_000_000, 200_000_000, "revit");
        Assert.Single(sess.Recent(10));
    }

    [Fact]
    public async Task GeoMap_PerCountryAppSiteFlows_And_DoctorReport_Work()
    {
        using var db = NewDb("geomap_doctor.db");
        var geo = new GeoFirewallService(db);
        geo.RegisterIpCountry("142.250.185.78", "US");
        geo.RegisterIpCountry("149.154.167.50", "NL");
        geo.RegisterIpCountry("77.88.55.242", "RU");
        geo.SetCountryBlocked("FR", true);

        var conns = new List<ActiveConnection>
        {
            new("TCP", "chrome", 100, "192.168.1.5", 52001, "142.250.185.78", 443, "ESTABLISHED"),
            new("TCP", "Telegram", 200, "192.168.1.5", 52002, "149.154.167.50", 443, "ESTABLISHED"),
            new("UDP", "browser", 300, "192.168.1.5", 52003, "77.88.55.242", 443, "OPEN"),
            new("TCP", "localapp", 400, "192.168.1.5", 52004, "127.0.0.1", 8080, "ESTABLISHED")
        };

        var dns = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["142.250.185.78"] = "rr3---sn.googlevideo.com",
            ["149.154.167.50"] = "web.telegram.org",
            ["77.88.55.242"] = "ya.ru"
        };
        var bps = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
        {
            ["chrome"] = 2_400_000,
            ["Telegram"] = 180_000,
            ["browser"] = 500_000
        };

        var pts = await geo.BuildMapPointsAsync(
            conns,
            ip => dns.TryGetValue(ip, out var h) ? h : null,
            app => bps.TryGetValue(app, out var v) ? v : 0);

        Assert.Equal(4, pts.Count); // US, NL, RU + blocked FR

        var us = Assert.Single(pts, p => p.Code == "US");
        Assert.NotNull(us.Flows);
        Assert.NotNull(us.Sites);
        var usFlow = Assert.Single(us.Flows!);
        Assert.Equal("chrome", usFlow.App);
        Assert.Equal("YouTube", usFlow.Platform);
        Assert.Equal("googlevideo.com", usFlow.Site);
        Assert.Equal(443, usFlow.Port);
        Assert.Equal(2_400_000, usFlow.LiveBps);

        var nl = Assert.Single(pts, p => p.Code == "NL");
        Assert.Contains(nl.Flows!, f => f.App == "Telegram" && f.Platform == "Telegram");

        var fr = Assert.Single(pts, p => p.Code == "FR");
        Assert.True(fr.Blocked);

        // Net.Doctor text report formatting
        var report = new FullDoctorReport(
            DateTime.UtcNow, 88, "A",
            "Tarmog'ingiz to'liq sog'lom!",
            "Barcha tugunlar barqaror.",
            new List<FullDoctorCheck>
            {
                new("adapter", "Tarmoq Adapteri", "Ok", 0, "Wi-Fi · 866 Mbps", "Sog'lom", ""),
                new("dns", "DNS Tizimi", "Warn", 10, "180 ms", "Cloudflare 1.1.1.1 ga o'ting", "dns_cloudflare")
            },
            new List<DnsBenchmarkRow>
            {
                new("Cloudflare", "1.1.1.1", 14, true),
                new("Google DNS", "8.8.8.8", 22, true)
            },
            new TcpQualitySnapshot(0.2, 2, 24.5, "A'lo"),
            new ArpGuardStatus(true, "192.168.1.1", "aa:bb:cc:dd:ee:ff", "OfficeWiFi", "11:22:33", "Xavfsiz", DateTime.UtcNow),
            new EncryptionAuditReport(10, 10, 0, 100, new()),
            new GatewayRouterInfo(true, "192.168.1.1", "TP-Link Archer", "185.74.1.2", "Connected", 3600, new(), "OK")
        );

        string txt = DiagnosticsService.BuildDoctorTextReport(report);
        Assert.Contains("88/100 (A)", txt);
        Assert.Contains("Cloudflare (1.1.1.1): 14 ms", txt);
        Assert.Contains("[WARN] DNS Tizimi", txt);
        Assert.Contains("TP-Link Archer", txt);

        // HD country borders JSON integrity check
        string assetPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Assets", "world_countries_110m.json"));
        Assert.True(File.Exists(assetPath), $"Missing world map borders asset at {assetPath}");
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(assetPath));
        var codes = doc.RootElement.EnumerateArray().Select(e => e.GetProperty("c").GetString()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.True(codes.Count >= 200, $"Expected >=200 countries, got {codes.Count}");
        foreach (string must in new[] { "UZ", "US", "DE", "FR", "NL", "RU", "SG", "AE" })
            Assert.Contains(must, codes);
    }

    [Fact]
    public void RealHealthScore_ShieldTrustedPlatforms_GamblingBlock_StrictShaper_And_LanClassifier_Work()
    {
        // 1. Real NetworkHealthService: offline = 0 (NEVER fake 90!), 111ms ping penalized honestly
        var off = NetworkHealthService.EvaluateFromMetrics(isOnline: false, avgPingMs: -1, jitterMs: 0, packetLossPercent: 100, dnsMs: -1);
        Assert.Equal(0, off.Score);
        Assert.Equal("OFF", off.Grade);

        var highPing = NetworkHealthService.EvaluateFromMetrics(isOnline: true, avgPingMs: 111, jitterMs: 14, packetLossPercent: 0, dnsMs: 32);
        Assert.True(highPing.Score <= 75, $"111ms ping must not get fake 90, got {highPing.Score}");
        Assert.NotEmpty(highPing.Problems);

        var lossy = NetworkHealthService.EvaluateFromMetrics(isOnline: true, avgPingMs: 45, jitterMs: 30, packetLossPercent: 25, dnsMs: 40);
        Assert.True(lossy.Score <= 60, $"25% loss must heavily penalize, got {lossy.Score}");

        var ideal = NetworkHealthService.EvaluateFromMetrics(isOnline: true, avgPingMs: 18, jitterMs: 3, packetLossPercent: 0, dnsMs: 16);
        Assert.True(ideal.Score >= 95);
        Assert.Equal("A+", ideal.Grade);

        // 2. DNS Shield: Official platforms (YouTube/Google/Telegram) NEVER blocked in Family/Terminator unless user explicitly adds to CustomBlock;
        //    meanwhile Gambling/Betting/Scam sites ARE blocked!
        var shield = new DnsShieldEngine();
        var cfg = new ShieldConfig();
        cfg.ApplyLevel(ProtectionLevel.Family);
        shield.UpdateConfig(cfg);

        Assert.False(shield.CheckOnly("www.youtube.com").Blocked);
        Assert.False(shield.CheckOnly("youtube.com").Blocked);
        Assert.False(shield.CheckOnly("rr3---sn.googlevideo.com").Blocked);
        Assert.False(shield.CheckOnly("i.ytimg.com").Blocked);
        Assert.False(shield.CheckOnly("youtubei.googleapis.com").Blocked);
        Assert.False(shield.CheckOnly("web.telegram.org").Blocked);
        Assert.True(shield.CheckOnly("ads.youtube.com").Blocked); // Ad subdomain still blocked!

        Assert.True(shield.CheckOnly("1xbet.uz").Blocked);
        Assert.True(shield.CheckOnly("mostbet.com").Blocked);
        Assert.True(shield.CheckOnly("pin-up.casino").Blocked);
        Assert.True(shield.CheckOnly("azino777-mirror.xyz").Blocked);
        Assert.True(shield.CheckOnly("superlucky.bet").Blocked);

        // User explicit manual block overrides protection
        shield.AddCustomRule("youtube.com", isAllow: false);
        Assert.True(shield.CheckOnly("www.youtube.com").Blocked);
        shield.RemoveCustomRule("youtube.com");
        Assert.False(shield.CheckOnly("www.youtube.com").Blocked);

        // 3. Strict PacketShaper .exe normalization & cap enforcement
        var shaper = new PacketShaper();
        shaper.UpdateCaps(new Dictionary<string, (double, double)> { ["browser.exe"] = (100_000, 50_000) });
        // Small TCP ACK (54 bytes) passes so connection stays healthy
        Assert.Equal(PacketVerdict.Allow, shaper.EvaluatePaced("browser", "1.1.1.1", 443, "TCP", false, 54, 1.0).Verdict);
        // Oversized burst past token bucket drops cleanly without blocking loop
        int drops = 0;
        for (int i = 0; i < 30; i++)
            if (shaper.EvaluatePaced("browser", "1.1.1.1", 443, "TCP", false, 1460, 1.001).Verdict == PacketVerdict.Drop) drops++;
        Assert.True(drops > 10, $"Strict shaper should drop excess burst, drops={drops}");

        // 4. LAN Radar device classifier & private MAC detection
        Assert.Equal("Shaxsiy MAC (iOS/Android)", LanRadarService.LookupVendor("DA:A1:19:11:22:33"));
        var pc = new LanDeviceInfo { Ip = "192.168.1.10", Mac = "00:1B:21:AA:BB:CC", Vendor = "Intel", Ttl = 128 };
        LanRadarService.ClassifyDevice(pc);
        Assert.Equal("PC", pc.DeviceType);
        Assert.Equal("Windows", pc.OsGuess);
        Assert.Equal("Intel-BBCC", pc.AutoMacName);

        var hiddenPhone = new LanDeviceInfo { Ip = "192.168.1.55", Mac = "DA:A1:19:11:22:33", Vendor = "Shaxsiy MAC (iOS/Android)", IsStealthHidden = true };
        Assert.Equal("Mobile-2233", hiddenPhone.AutoMacName);
        Assert.Contains("Yashirin", hiddenPhone.BadgeLine);

        // 5. Universal Icon entity domain resolver (apps, platforms, orgs, hosts)
        Assert.Equal("telegram.org", IconRules.ResolveDomainForEntity("Telegram"));
        Assert.Equal("autodesk.com", IconRules.ResolveDomainForEntity("RevitAccelerator"));
        Assert.Equal("microsoft.com", IconRules.ResolveDomainForEntity("svchost.exe"));
        Assert.Equal("adguard.com", IconRules.ResolveDomainForEntity("AdGuard Software"));
        Assert.Equal("akamai.com", IconRules.ResolveDomainForEntity("Akamai Technologies"));
        Assert.Equal("digicert.com", IconRules.ResolveDomainForEntity("→ digicert.com"));
        Assert.Equal("youtube.com", IconRules.ResolveDomainForEntity("YouTube"));
        Assert.StartsWith("https://www.google.com/s2/favicons", IconRules.Candidates("youtube.com", useService: true).First());

        // 6. Extended real health metrics (weak Wi-Fi + slow TLS + TCP retransmit)
        var weakWifi = NetworkHealthService.EvaluateFromMetrics(
            isOnline: true, avgPingMs: 42, jitterMs: 12, packetLossPercent: 0, dnsMs: 30,
            tlsConnectMs: 210, wifiSignalPercent: 40, tcpRetransmitPct: 3.1);
        Assert.True(weakWifi.Score <= 60, $"Weak Wi-Fi + slow TLS + high retransmit should score <=60, got {weakWifi.Score}");
        Assert.True(weakWifi.Problems.Count >= 3);
    }

    [Fact]
    public void AdTerminatorV4_And_AdContentFilter_And_AppAds_WorkCorrectly()
    {
        // 1. Ad-Terminator v4 extension generation & valid JSON DNR ruleset
        var shield = new DnsShieldEngine();
        var cfg = new ShieldConfig();
        cfg.ApplyLevel(ProtectionLevel.Terminator);
        shield.UpdateConfig(cfg);

        string extDir = Path.Combine(_tempDir, "ext-v4");
        var extraDomains = shield.GetExtensionAdDomains(4500);
        BrowserTerminatorService.EnsureExtensionGenerated(extDir, cfg, customBlockedDomains: new() { "evil-ad.example" }, extraAdDomains: extraDomains);

        Assert.True(File.Exists(Path.Combine(extDir, "manifest.json")));
        Assert.True(File.Exists(Path.Combine(extDir, "bg.js")));
        Assert.True(File.Exists(Path.Combine(extDir, "popup.html")));
        Assert.True(File.Exists(Path.Combine(extDir, "popup.js")));
        Assert.True(File.Exists(Path.Combine(extDir, "main_hunter.js")));
        Assert.True(File.Exists(Path.Combine(extDir, "hunter.js")));

        string manifest = File.ReadAllText(Path.Combine(extDir, "manifest.json"));
        Assert.Contains("\"version\": \"4.0.0\"", manifest);
        Assert.Contains("bg.js", manifest);
        Assert.Contains("popup.html", manifest);

        string rulesJson = File.ReadAllText(Path.Combine(extDir, "rules.json"));
        using var rulesDoc = System.Text.Json.JsonDocument.Parse(rulesJson);
        Assert.True(rulesDoc.RootElement.GetArrayLength() >= 250, $"Expected >=250 DNR rules, got {rulesDoc.RootElement.GetArrayLength()}");

        string mainJs = File.ReadAllText(Path.Combine(extDir, "main_hunter.js"));
        Assert.Contains("ytInitialPlayerResponse", mainJs);
        Assert.Contains("scrubHlsPlaylist", mainJs);
        Assert.Contains("createImaStub", mainJs);
        Assert.Contains("AdvManager", mainJs);

        string hunterJs = File.ReadAllText(Path.Combine(extDir, "hunter.js"));
        Assert.Contains("NM_SPONSOR_QUERY", hunterJs);
        Assert.Contains("startZapper", hunterJs);

        // 2. Desktop App & Smart TV & CIS ad filtering (without breaking core platforms!)
        Assert.True(shield.CheckOnly("ads-fa.spotify.com").Blocked);
        Assert.True(shield.CheckOnly("samsungads.com").Blocked);
        Assert.True(shield.CheckOnly("ris.api.iris.microsoft.com").Blocked);
        Assert.True(shield.CheckOnly("sberads.ru").Blocked);
        Assert.True(shield.CheckOnly("ad.rutube.ru").Blocked);
        Assert.False(shield.CheckOnly("spotify.com").Blocked);
        Assert.False(shield.CheckOnly("windowsupdate.com").Blocked);

        // 3. AdContentFilter: Bank/Gov bypass, YouTube JSON, HLS .m3u8, DASH .mpd, HTML cosmetic
        Assert.True(AdContentFilter.IsBypassHost("payme.uz"));
        Assert.True(AdContentFilter.IsBypassHost("my.gov.uz"));
        Assert.True(AdContentFilter.IsBypassHost("click.uz"));
        Assert.True(AdContentFilter.IsBypassHost("kapitalbank.uz"));
        Assert.True(AdContentFilter.IsBypassHost("accounts.google.com"));
        Assert.True(AdContentFilter.IsBypassHost("telegram.org"));
        Assert.True(AdContentFilter.IsBypassHost("192.168.1.1"));
        Assert.False(AdContentFilter.IsBypassHost("www.youtube.com"));
        Assert.False(AdContentFilter.IsBypassHost("kinogo.biz"));

        string ytJson = """{"videoDetails":{"videoId":"abc123"},"adPlacements":[{"ad":1}],"playerAds":[{"p":2}],"adSlots":[{"s":3}]}""";
        var (ytClean, ytHits) = AdContentFilter.ScrubYouTubePlayerJson(ytJson);
        Assert.Equal(3, ytHits);
        Assert.Contains("abc123", ytClean);
        Assert.Contains("\"adPlacements\":[]", ytClean);

        string m3u8 = "#EXTM3U\n#EXTINF:4.0,\nseg01.ts\n#EXT-X-CUE-OUT:15\n#EXTINF:5.0,\nad_chunk.ts\n#EXT-X-CUE-IN\n#EXTINF:4.0,\nhttps://yabs.yandex.ru/ad_1.ts\n#EXTINF:4.0,\nseg02.ts";
        var (hlsClean, hlsHits) = AdContentFilter.ScrubHlsPlaylist(m3u8);
        Assert.True(hlsHits >= 2);
        Assert.Contains("seg01.ts", hlsClean);
        Assert.Contains("seg02.ts", hlsClean);
        Assert.DoesNotContain("ad_chunk.ts", hlsClean);
        Assert.DoesNotContain("yabs.yandex.ru", hlsClean);

        string mpd = "<MPD><Period id=\"preroll-ad-1\"><BaseURL>ad.mp4</BaseURL></Period><Period id=\"main-content\"><BaseURL>movie.mp4</BaseURL></Period></MPD>";
        var (mpdClean, mpdHits) = AdContentFilter.ScrubDashManifest(mpd);
        Assert.Equal(1, mpdHits);
        Assert.Contains("movie.mp4", mpdClean);
        Assert.DoesNotContain("ad.mp4", mpdClean);

        var (html1, mod1) = AdContentFilter.InjectCosmeticCssIntoHtml("<html><head><title>T</title></head><body>Hi</body></html>");
        Assert.True(mod1);
        Assert.Contains("data-nm-shield", html1);
        var (_, mod2) = AdContentFilter.InjectCosmeticCssIntoHtml(html1);
        Assert.False(mod2);
    }

    [Fact]
    public async Task HttpsAdFilterProxy_And_LanDnsServer_LiveLoopback()
    {
        var shield = new DnsShieldEngine();
        var cfg = new ShieldConfig();
        cfg.ApplyLevel(ProtectionLevel.Terminator);
        shield.UpdateConfig(cfg);

        // 1. Live loopback Local HTTPS Ad-Filter Proxy test (no Windows registry touched)
        using var proxy = new HttpsAdFilterProxyService(shield, Path.Combine(_tempDir, "certs"), port: 0)
        {
            SkipSystemProxy = true
        };
        var startRes = proxy.Start();
        Assert.True(startRes.Ok, startRes.Message);
        Assert.True(proxy.BoundPort > 0);

        // 1a) Blocked ad domain at CONNECT stage -> 403 Forbidden
        using (var tcp = new System.Net.Sockets.TcpClient())
        {
            await tcp.ConnectAsync(System.Net.IPAddress.Loopback, proxy.BoundPort);
            using var stream = tcp.GetStream();
            byte[] req = System.Text.Encoding.ASCII.GetBytes("CONNECT doubleclick.net:443 HTTP/1.1\r\nHost: doubleclick.net:443\r\n\r\n");
            await stream.WriteAsync(req);
            byte[] buf = new byte[512];
            int n = await stream.ReadAsync(buf);
            string resp = System.Text.Encoding.ASCII.GetString(buf, 0, n);
            Assert.StartsWith("HTTP/1.1 403", resp);
        }

        // 1b) Video VAST pre-roll endpoint -> instant synthetic empty VAST XML
        using (var tcp = new System.Net.Sockets.TcpClient())
        {
            await tcp.ConnectAsync(System.Net.IPAddress.Loopback, proxy.BoundPort);
            using var stream = tcp.GetStream();
            byte[] req = System.Text.Encoding.ASCII.GetBytes("GET http://example.com/vast/preroll.xml HTTP/1.1\r\nHost: example.com\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(req);
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            string resp = System.Text.Encoding.UTF8.GetString(ms.ToArray());
            Assert.StartsWith("HTTP/1.1 200 OK", resp);
            Assert.Contains("<VAST version=\"3.0\"></VAST>", resp);
        }

        var pStatus = proxy.GetStatus();
        Assert.True(pStatus.Running);
        Assert.True(pStatus.AdsBlocked >= 2);
        proxy.Stop();

        // 2. Live loopback Whole-Home LAN DNS Ad-Shield Server test (UDP)
        using var fakeUpstream = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
        int upstreamPort = ((System.Net.IPEndPoint)fakeUpstream.Client.LocalEndPoint!).Port;
        using var upCts = new CancellationTokenSource();
        var upTask = Task.Run(async () =>
        {
            while (!upCts.IsCancellationRequested)
            {
                try
                {
                    var r = await fakeUpstream.ReceiveAsync(upCts.Token);
                    if (DnsPacketCodec.TryBuildFixedIpv4DnsPayload(r.Buffer, 93, 184, 216, 34, isBlockMode: false, out byte[] okReply))
                        await fakeUpstream.SendAsync(okReply, r.RemoteEndPoint, upCts.Token);
                }
                catch { break; }
            }
        });

        using var lanDns = new LanDnsServerService(shield, port: 0)
        {
            SkipFirewallRule = true,
            UpstreamPrimary = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, upstreamPort),
            UpstreamFallback = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, upstreamPort)
        };
        var dnsStart = lanDns.Start();
        Assert.True(dnsStart.Ok, dnsStart.Message);

        static byte[] BuildRawDnsQuery(ushort txId, string domain)
        {
            using var ms = new MemoryStream();
            ms.Write(new byte[] { (byte)(txId >> 8), (byte)(txId & 0xFF), 0x01, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 });
            foreach (string lbl in domain.Split('.'))
            {
                ms.WriteByte((byte)lbl.Length);
                byte[] b = System.Text.Encoding.ASCII.GetBytes(lbl);
                ms.Write(b);
            }
            ms.Write(new byte[] { 0x00, 0x00, 0x01, 0x00, 0x01 }); // Type A, Class IN
            return ms.ToArray();
        }

        using var cli = new System.Net.Sockets.UdpClient();
        var serverEp = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, lanDns.BoundPort);

        // 2a) Smart TV ad domain -> blocked as 0.0.0.0 in <1ms!
        await cli.SendAsync(BuildRawDnsQuery(0x1234, "samsungads.com"), serverEp);
        var blkReply = (await cli.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(3))).Buffer;
        Assert.Equal(0x12, blkReply[0]);
        Assert.Equal(0x34, blkReply[1]);
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, blkReply[^4..]);

        // 2b) Clean domain -> forwarded to upstream (93.184.216.34) then served from cache!
        await cli.SendAsync(BuildRawDnsQuery(0x2222, "spotify.com"), serverEp);
        var ok1 = (await cli.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(3))).Buffer;
        Assert.Equal(new byte[] { 93, 184, 216, 34 }, ok1[^4..]);

        await cli.SendAsync(BuildRawDnsQuery(0x3333, "spotify.com"), serverEp);
        var ok2 = (await cli.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(3))).Buffer;
        Assert.Equal(0x33, ok2[0]);
        Assert.Equal(0x33, ok2[1]);
        Assert.Equal(new byte[] { 93, 184, 216, 34 }, ok2[^4..]);

        var dStatus = lanDns.GetStatus();
        Assert.True(dStatus.Running);
        Assert.True(dStatus.BlockedQueries >= 1);
        Assert.True(dStatus.CachedHits >= 1);
        Assert.NotEmpty(dStatus.Clients);

        upCts.Cancel();
        lanDns.Stop();
        try { await upTask; } catch { }
    }

    [Fact]
    public void YouTube_Unblock_SafeDefaults_And_DisabledExtension_Regression()
    {
        // 1. Fresh-PC safe default: QUIC (UDP:443) is NOT killed out-of-the-box so YouTube HTTP/3 never stalls
        var defCfg = new ShieldConfig();
        Assert.False(defCfg.BlockQuic);

        // 2. YouTube & Google core CNAMEs/APIs are always protected, while explicit ad hosts remain blocked
        var shield = new DnsShieldEngine();
        var termCfg = new ShieldConfig();
        termCfg.ApplyLevel(ProtectionLevel.Terminator);
        shield.UpdateConfig(termCfg);

        foreach (string safe in new[]
        {
            "youtube.com", "www.youtube.com", "m.youtube.com", "youtube-ui.l.google.com",
            "jnn-pa.googleapis.com", "youtubei.googleapis.com", "rr3---sn.googlevideo.com",
            "i.ytimg.com", "yt3.ggpht.com", "fonts.gstatic.com"
        })
        {
            Assert.True(DnsShieldEngine.IsOfficialProtectedDomain(safe), $"Expected protected: {safe}");
            Assert.False(shield.CheckOnly(safe).Blocked, $"Must NOT block {safe}");
        }

        foreach (string ad in new[] { "ads.youtube.com", "imasdk.googleapis.com", "partnerad.l.google.com", "doubleclick.net" })
        {
            Assert.False(DnsShieldEngine.IsOfficialProtectedDomain(ad), $"Ad host must not be protected: {ad}");
            Assert.True(shield.CheckOnly(ad).Blocked, $"Ad host must be blocked: {ad}");
        }

        // 3. Extension must NEVER emit ||youtube.com^ in rules.json and MUST write empty [] when Shield is disabled
        string extDir1 = Path.Combine(_tempDir, "ext-yt-safe");
        BrowserTerminatorService.EnsureExtensionGenerated(extDir1, termCfg, customBlockedDomains: new() { "youtube.com", "bad-ads.example" });
        string rulesOn = File.ReadAllText(Path.Combine(extDir1, "rules.json"));
        Assert.DoesNotContain("\"||youtube.com^\"", rulesOn);
        Assert.Contains("\"||bad-ads.example^\"", rulesOn);

        var offCfg = termCfg.Clone();
        offCfg.Enabled = false;
        string extDir2 = Path.Combine(_tempDir, "ext-off");
        BrowserTerminatorService.EnsureExtensionGenerated(extDir2, offCfg, customBlockedDomains: new() { "bad-ads.example" });
        Assert.Equal("[]", File.ReadAllText(Path.Combine(extDir2, "rules.json")).Trim());
        Assert.Contains("NM_MAIN_ACTIVE = false;", File.ReadAllText(Path.Combine(extDir2, "main_hunter.js")));
        Assert.Contains("NM_ANTI_BANNER = false;", File.ReadAllText(Path.Combine(extDir2, "hunter.js")));
    }

    [Fact]
    public void BackendHardening_BackupRestore_PerAppVpn_And_IspThrottling_Work()
    {
        // 1. Atomic SQLite Backup/Restore (.nmbackup) + SHA-256 tamper rejection
        using var srcDb = NewDb("backup_src.db");
        var u1 = new UsageStore(srcDb);
        u1.AddAt(new DateTime(2026, 12, 28, 12, 0, 0), 50_000_000, 10_000_000);
        u1.Save();
        srcDb.OptimizeAndCheckpoint();

        string srcSettings = Path.Combine(_tempDir, "src_settings.json");
        File.WriteAllText(srcSettings, """{"PricePerGb":1500,"CurrencySymbol":"UZS","VpnBoundAppsCsv":"qbittorrent,Telegram"}""");

        string backupZip = Path.Combine(_tempDir, "test_export.nmbackup");
        var expRes = BackupRestoreService.ExportBackup(backupZip, srcDb, srcSettings);
        Assert.True(expRes.Ok, expRes.Message);
        Assert.True(File.Exists(backupZip));

        string dstDbPath = Path.Combine(_tempDir, "restored.db");
        string dstSettings = Path.Combine(_tempDir, "restored_settings.json");
        var restRes = BackupRestoreService.RestoreBackup(backupZip, dstDbPath, dstSettings);
        Assert.True(restRes.Ok, restRes.Message);

        using var restoredDb = new NetMeterDb(dstDbPath);
        restoredDb.Initialize();
        var u2 = new UsageStore(restoredDb);
        u2.Load();
        var (rd, ru) = u2.Range(new DateTime(2026, 12, 28), new DateTime(2026, 12, 28));
        Assert.Equal(50_000_000, rd);
        Assert.Equal(10_000_000, ru);
        Assert.Contains("qbittorrent,Telegram", File.ReadAllText(dstSettings));

        // Tamper test: modify settings.json inside ZIP -> SHA-256 check MUST reject!
        string tamperedZip = Path.Combine(_tempDir, "tampered.nmbackup");
        File.Copy(backupZip, tamperedZip, overwrite: true);
        using (var za = System.IO.Compression.ZipFile.Open(tamperedZip, System.IO.Compression.ZipArchiveMode.Update))
        {
            var e = za.GetEntry("settings.json");
            e?.Delete();
            var ne = za.CreateEntry("settings.json");
            using var w = new StreamWriter(ne.Open());
            w.Write("{\"tampered\":true}");
        }
        var badRes = BackupRestoreService.RestoreBackup(tamperedZip, Path.Combine(_tempDir, "bad.db"), Path.Combine(_tempDir, "bad_set.json"));
        Assert.False(badRes.Ok);
        Assert.Contains("SHA-256", badRes.Message);

        // 2. Per-App VPN Kill Switch logic (blocks ONLY bound non-protected apps when VPN is down)
        var blockedOff = LocalBackend.GetPerAppVpnBlockedApps("qbittorrent, Telegram; svchost, System", vpnConnected: false);
        Assert.Contains("qbittorrent", blockedOff);
        Assert.Contains("Telegram", blockedOff);
        Assert.DoesNotContain("svchost", blockedOff);
        Assert.DoesNotContain("System", blockedOff);
        Assert.Empty(LocalBackend.GetPerAppVpnBlockedApps("qbittorrent,Telegram", vpnConnected: true));

        // 3. Net.Booster Before/After delta & ISP Throttling verdict
        var before = new QuickBenchSample(40.0, 45, DateTime.UtcNow.AddSeconds(-10));
        var after = new QuickBenchSample(60.0, 30, DateTime.UtcNow);
        var cmp = NetBoosterService.ComputeBeforeAfter(before, after);
        Assert.Equal(50.0, cmp.SpeedDeltaPct);
        Assert.Equal(-15, cmp.PingDeltaMs);
        Assert.Contains("+50%", cmp.Summary);

        var throttledRep = NetBoosterService.EvaluateThrottleReport(new()
        {
            ("Cloudflare", "speed.cloudflare.com", 95.0, 18),
            ("YouTube CDN", "i.ytimg.com", 82.0, 28),
            ("Telegram CDN", "telegram.org", 6.5, 420),
            ("GitHub CDN", "raw.githubusercontent.com", 70.0, 45)
        });
        Assert.True(throttledRep.AnyThrottlingDetected);
        Assert.True(throttledRep.Targets[2].Throttled);
        Assert.False(throttledRep.Targets[1].Throttled);

        var cleanRep = NetBoosterService.EvaluateThrottleReport(new()
        {
            ("Cloudflare", "speed.cloudflare.com", 80.0, 20),
            ("YouTube CDN", "i.ytimg.com", 75.0, 25),
            ("Telegram CDN", "telegram.org", 65.0, 40)
        });
        Assert.False(cleanRep.AnyThrottlingDetected);
    }

    [Fact]
    public void NetLimiter_InlineGraphMath_RollingHistory_And_ExclusiveFocusBooster_Work()
    {
        // 1. LimiterGraphMath: proportional red horizontal limiter line positioning & scale
        double cap1Mb = 1024 * 1024;
        double scaleIdle = LimiterGraphMath.ComputeGraphScale(0, cap1Mb);
        Assert.True(scaleIdle >= cap1Mb * 1.31);
        double yCap = LimiterGraphMath.ValueToY(cap1Mb, scaleIdle, topPad: 4, bottomY: 34);
        Assert.InRange(yCap, 9.0, 14.0); // ~75% height from bottom (red ceiling zone visibly above)
        Assert.Equal(34.0, LimiterGraphMath.ValueToY(0, scaleIdle, 4, 34), 3);
        Assert.Equal(4.0, LimiterGraphMath.ValueToY(scaleIdle, scaleIdle, 4, 34), 3);
        Assert.Equal(19.0, LimiterGraphMath.ValueToY(scaleIdle / 2.0, scaleIdle, 4, 34), 3);

        // When traffic peak exceeds cap, red limiter line moves down proportionally below peak
        double scalePeak = LimiterGraphMath.ComputeGraphScale(4 * cap1Mb, cap1Mb);
        double yCapUnderPeak = LimiterGraphMath.ValueToY(cap1Mb, scalePeak, 4, 34);
        Assert.True(yCapUnderPeak > 24.0 && yCapUnderPeak < 34.0);
        Assert.Equal("≤ 1 MB/s", LimiterGraphMath.FormatCapTag(cap1Mb, 0));
        Assert.Equal("▲ ≤ 512 KB/s", LimiterGraphMath.FormatCapTag(0, 512 * 1024));
        Assert.Equal("", LimiterGraphMath.FormatCapTag(0, 0));

        // 2. AppLiveRow 45-sample ring buffer wrap-around + TrafficHub Snapshot sync
        var row = new AppLiveRow("Telegram", @"C:\Apps\Telegram.exe");
        for (int i = 1; i <= 60; i++)
            row.SetRatesDirect(i * 10_000, i * 2_000);
        Assert.Equal(AppLiveRow.HistoryCapacity, row.HistoryCount);
        var dBuf = new double[AppLiveRow.HistoryCapacity];
        var uBuf = new double[AppLiveRow.HistoryCapacity];
        int n = row.CopyHistory(dBuf, uBuf);
        Assert.Equal(AppLiveRow.HistoryCapacity, n);
        Assert.Equal(16 * 10_000, dBuf[0], 1);
        Assert.Equal(60 * 10_000, dBuf[n - 1], 1);
        Assert.Equal(60 * 2_000, uBuf[n - 1], 1);

        using var db = NewDb("limiter_boost_test.db");
        using var local = new LocalBackend(startLoops: false, db: db, settings: new AppSettings());

        // Pre-existing user rules: Telegram capped at 512 KB/s, chrome capped at 2 MB/s, badapp manually blocked
        local.UpsertRule(new LimitRule { App = "Telegram", DownloadCapBps = 512 * 1024, Enabled = true });
        local.UpsertRule(new LimitRule { App = "chrome", DownloadCapBps = 2 * 1024 * 1024, Enabled = true });
        local.UpsertRule(new LimitRule { App = "badapp", ManualBlock = true, Enabled = true });

        string dscpApplied = "";
        int dscpClearedCount = 0;
        var booster = new FocusBoostEngine(
            local,
            app => { dscpApplied = app; return (true, "QoS OK " + app); },
            () => { dscpApplied = ""; dscpClearedCount++; });

        var liveRows = new List<FocusBoostSnapshot>
        {
            new("Telegram", @"C:\Apps\Telegram.exe", 500_000, 100_000),
            new("chrome", @"C:\Apps\chrome.exe", 800_000, 50_000),
            new("steam", @"C:\Apps\steam.exe", 300_000, 10_000),
            new("badapp", @"C:\Apps\badapp.exe", 0, 0),
            new("System", null, 200_000, 20_000)
        };

        // 3. Boost Telegram: removes Telegram cap, throttles chrome & steam to 12 KB/s, skips System & badapp
        var r1 = booster.ToggleBoost("Telegram", liveRows, local.GetSnapshot().Rules);
        Assert.True(r1.Active);
        Assert.Equal("Telegram", booster.ActiveApp);
        Assert.Equal("Telegram", dscpApplied);
        var rulesAfter1 = local.GetSnapshot().Rules;
        Assert.DoesNotContain(rulesAfter1, r => r.App.Equals("Telegram", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(FocusBoostEngine.BackgroundCapBps, rulesAfter1.Single(r => r.App == "chrome").DownloadCapBps);
        Assert.Equal(FocusBoostEngine.BackgroundCapBps, rulesAfter1.Single(r => r.App == "steam").DownloadCapBps);
        Assert.True(rulesAfter1.Single(r => r.App == "badapp").ManualBlock);
        Assert.DoesNotContain(rulesAfter1, r => r.App.Equals("System", StringComparison.OrdinalIgnoreCase));

        // 4. Sustain watchdog catches newly active background hog ("obs")
        var withObs = new List<FocusBoostSnapshot>(liveRows) { new("obs", @"C:\obs.exe", 400_000, 200_000) };
        Assert.Equal(1, booster.SustainTick(withObs, local.GetSnapshot().Rules));
        Assert.Equal(FocusBoostEngine.BackgroundCapBps, local.GetSnapshot().Rules.Single(r => r.App == "obs").DownloadCapBps);

        // 5. Exclusive switch directly to chrome: restores Telegram's original 512 KB/s, frees chrome, throttles Telegram to 12 KB/s
        var r2 = booster.ToggleBoost("chrome", liveRows, local.GetSnapshot().Rules);
        Assert.True(r2.Active);
        Assert.Equal("chrome", booster.ActiveApp);
        Assert.Equal("chrome", dscpApplied);
        var rulesAfter2 = local.GetSnapshot().Rules;
        Assert.DoesNotContain(rulesAfter2, r => r.App.Equals("chrome", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(FocusBoostEngine.BackgroundCapBps, rulesAfter2.Single(r => r.App == "Telegram").DownloadCapBps);

        // 6. Toggle chrome OFF: restores EVERY original rule (chrome = 2 MB/s, Telegram = 512 KB/s, badapp = blocked; steam & obs removed!)
        var r3 = booster.ToggleBoost("chrome", liveRows, local.GetSnapshot().Rules);
        Assert.False(r3.Active);
        Assert.Null(booster.ActiveApp);
        Assert.Equal("", dscpApplied);
        Assert.True(dscpClearedCount >= 2);
        var rulesRestored = local.GetSnapshot().Rules;
        Assert.Equal(2 * 1024 * 1024, rulesRestored.Single(r => r.App == "chrome").DownloadCapBps);
        Assert.Equal(512 * 1024, rulesRestored.Single(r => r.App == "Telegram").DownloadCapBps);
        Assert.True(rulesRestored.Single(r => r.App == "badapp").ManualBlock);
        Assert.DoesNotContain(rulesRestored, r => r.App.Equals("steam", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(rulesRestored, r => r.App.Equals("obs", StringComparison.OrdinalIgnoreCase));

        // 7. TrafficHub exclusivity & pinning boosted row to top
        var hub = new TrafficHub(local.Etw.Aggregator, new AppUsageStore(db), local.Limits);
        hub.SyncFromSnapshot(local.GetSnapshot());
        hub.SetBoostedApp("Telegram");
        Assert.Single(hub.Rows, x => x.IsBoosted);
        Assert.Equal("Telegram", hub.Rows[0].Name);
        Assert.Equal(512 * 1024, hub.Rows[0].DownloadCapBps);
        hub.SetBoostedApp("chrome");
        Assert.Single(hub.Rows, x => x.IsBoosted);
        Assert.Equal("chrome", hub.Rows[0].Name);
    }

    [Fact]
    public void MaintenanceService_ScansCleansLegacyLogs_And_PrunesDbWithVacuum()
    {
        using var db = NewDb("maint70.db");
        string fakeLocal = Path.Combine(_tempDir, "fake_local");
        string fakeTm = Path.Combine(_tempDir, "fake_tm");
        string fakeData = Path.Combine(_tempDir, "fake_data");
        Directory.CreateDirectory(fakeLocal);
        Directory.CreateDirectory(fakeTm);
        Directory.CreateDirectory(fakeData);

        string bigLog = Path.Combine(fakeLocal, "error.log");
        File.WriteAllBytes(bigLog, new byte[4096]);
        File.WriteAllText(Path.Combine(fakeTm, "settings.json"), "{}");

        // Insert old alert & recent alert
        db.Execute((conn, tx) =>
        {
            using var c = conn.CreateCommand();
            c.Transaction = tx;
            c.CommandText = """
                INSERT INTO alerts (created_utc, kind, title, message, acknowledged) VALUES ($old, 'Info', 'Old', 'msg', 1);
                INSERT INTO alerts (created_utc, kind, title, message, acknowledged) VALUES ($new, 'Info', 'New', 'msg', 0);
                """;
            c.Parameters.AddWithValue("$old", DateTime.UtcNow.AddDays(-250).ToString("O"));
            c.Parameters.AddWithValue("$new", DateTime.UtcNow.ToString("O"));
            c.ExecuteNonQuery();
        });

        var scan = MaintenanceService.Scan(db.DbPath, fakeLocal, fakeTm, fakeData);
        Assert.True(scan.LegacyBytes >= 4096);
        Assert.Equal(2, scan.Items.Count);

        var cleaned = MaintenanceService.CleanLegacyFiles(scan);
        Assert.True(cleaned.Ok);
        Assert.False(File.Exists(bigLog));

        var pruned = MaintenanceService.OptimizeAndPruneDb(db, retentionDays: 180);
        Assert.True(pruned.Ok);
        Assert.Equal(1, pruned.PrunedRows);

        int remaining = db.Query(conn =>
        {
            using var c = conn.CreateCommand();
            c.CommandText = "SELECT COUNT(*) FROM alerts;";
            return Convert.ToInt32(c.ExecuteScalar());
        });
        Assert.Equal(1, remaining);
    }

    [Fact]
    public void PresetPackService_AppliesAndRevertsWithoutTouchingUserRules()
    {
        using var db = NewDb("preset70.db");
        // Add a custom user schedule rule
        var sched = new ScheduleEngine(db);
        sched.Upsert(new ScheduleRule { Id = "user_custom", StartHour = 8, StartMinute = 0, EndHour = 12, EndMinute = 0, Profile = LimiterProfile.Work });

        var res = PresetPackService.Apply("gaming", db);
        Assert.True(res.Ok);
        Assert.True(res.AppliedCount >= 5);

        sched.Load();
        Assert.Contains(sched.Rules, r => r.Id == "user_custom");
        Assert.Contains(sched.Rules, r => r.Id.StartsWith(PresetPackService.Prefix));

        int cleared = PresetPackService.ClearAllPresets(db);
        Assert.True(cleared >= 3);
        sched.Load();
        Assert.Single(sched.Rules);
        Assert.Equal("user_custom", sched.Rules[0].Id);
        Assert.False(PresetPackService.Apply("unknown_pack", db).Ok);
    }

    [Fact]
    public void NetworkSnapshotService_CreatesRestoresAndDeletesSnapshot()
    {
        using var db = NewDb("snap70.db");
        string settingsFile = Path.Combine(_tempDir, "snap_settings.json");
        File.WriteAllText(settingsFile, "{\"Theme\":\"Dark\"}");

        var svc = new NetworkSnapshotService(db, settingsFile);
        var created = svc.CreateSnapshot("Before Tweak");
        Assert.True(created.Ok);
        Assert.NotNull(created.SnapshotId);

        File.WriteAllText(settingsFile, "{\"Theme\":\"Light\"}");
        var restored = svc.RestoreSnapshot(created.SnapshotId!, applySystemChanges: false);
        Assert.True(restored.Ok);
        Assert.Contains("Dark", File.ReadAllText(settingsFile));

        Assert.Single(svc.List());
        svc.Delete(created.SnapshotId!);
        Assert.Empty(svc.List());
    }

    [Fact]
    public void SplitTunnelProxyService_CrudExportAndLaunchArgWork()
    {
        using var db = NewDb("proxy70.db");
        var svc = new SplitTunnelProxyService(db);
        svc.Load();
        svc.Upsert(new ProxyRouteRule { Id = "p1", App = "chrome", Mode = ProxyRouteMode.Socks5, Host = "127.0.0.1", Port = 10808, Enabled = true });
        svc.Upsert(new ProxyRouteRule { Id = "p2", App = "edge", Mode = ProxyRouteMode.HttpProxy, Host = "10.0.0.2", Port = 8080, Enabled = true });

        var reloaded = new SplitTunnelProxyService(db);
        reloaded.Load();
        Assert.Equal(2, reloaded.Rules.Count);
        Assert.Equal("--proxy-server=\"socks5://127.0.0.1:10808\"", SplitTunnelProxyService.BuildLaunchArg(reloaded.Rules.Single(x => x.App == "chrome")));
        Assert.Contains("edge = HTTPPROXY 10.0.0.2:8080", reloaded.ExportRulesText());

        reloaded.Remove("p1");
        Assert.Single(reloaded.Rules);
    }

    [Fact]
    public void WifiQrService_EscapesSpecialChars_And_WifiSignalHistoryPersists()
    {
        string payload = WifiQrService.BuildWifiQrPayload("Home;WiFi:5G", "p@ss\\word,123", "WPA", hidden: true);
        Assert.Equal(@"WIFI:T:WPA;S:Home\;WiFi\:5G;P:p@ss\\word\,123;H:true;;", payload);
        Assert.Equal("WIFI:T:nopass;S:Guest;P:;H:false;;", WifiQrService.BuildWifiQrPayload("Guest", ""));

        using var db = NewDb("wifi70.db");
        var hist = new WifiSignalHistory(db);
        hist.Record(82, "Office-5G", true, DateTime.UtcNow.AddMinutes(-10));
        hist.Record(0, "Office-5G", false, DateTime.UtcNow.AddMinutes(-5));
        hist.Record(90, "Office-5G", true, DateTime.UtcNow);

        var hist2 = new WifiSignalHistory(db);
        hist2.Load();
        var pts = hist2.Recent(10);
        Assert.Equal(3, pts.Count);
        Assert.False(pts[1].Connected);
        Assert.Equal(90, pts[2].SignalPercent);
    }

    [Fact]
    public void LanFleetSyncService_MergesAndDeduplicatesPeers()
    {
        var t1 = new DateTime(2027, 1, 1, 8, 0, 0, DateTimeKind.Utc);
        var t2 = t1.AddHours(2);
        var agg = LanFleetSyncService.AggregatePeers(new[]
        {
            new FleetPeerSummary("PC-1", t1, 100, 50, 1000, 500, 10),
            new FleetPeerSummary("PC-1", t2, 300, 100, 1200, 600, 25),
            new FleetPeerSummary("LAPTOP-2", t2, 200, 50, 800, 200, 15),
        });
        Assert.Equal(2, agg.PeerCount);
        Assert.Equal(650, agg.TotalToday);
        Assert.Equal(2800, agg.TotalMonth);
        Assert.Equal(40, agg.TotalBlocked);
    }

    [Fact]
    public void BrowserTerminator_CheckExtensionStatus_DetectsMissingCurrentAndOutdated()
    {
        string dir = Path.Combine(_tempDir, "ext_ver_check");
        Assert.False(BrowserTerminatorService.CheckExtensionStatus(dir).Exists);

        BrowserTerminatorService.EnsureExtensionGenerated(dir);
        var cur = BrowserTerminatorService.CheckExtensionStatus(dir);
        Assert.True(cur.Exists);
        Assert.Equal(BrowserTerminatorService.ExtensionVersion, cur.InstalledVersion);
        Assert.False(cur.UpdateAvailable);

        File.WriteAllText(Path.Combine(dir, "manifest.json"), "{\"version\":\"1.0.0\"}");
        var old = BrowserTerminatorService.CheckExtensionStatus(dir);
        Assert.True(old.UpdateAvailable);
        Assert.Equal("1.0.0", old.InstalledVersion);
    }

    [Fact]
    public void BackupRestoreService_RoundTripAndTamperDetection_Work()
    {
        using var db = NewDb("backup_src.db");
        db.Execute((conn, tx) =>
        {
            using var c = conn.CreateCommand();
            c.Transaction = tx;
            c.CommandText = "INSERT INTO daily_usage (day, down_bytes, up_bytes) VALUES ('2027-01-01', 123456, 7890);";
            c.ExecuteNonQuery();
        });
        string srcSet = Path.Combine(_tempDir, "src_settings.json");
        File.WriteAllText(srcSet, "{\"CurrencySymbol\":\"USD\"}");
        string zipPath = Path.Combine(_tempDir, "test.nmbackup");

        var exp = BackupRestoreService.ExportBackup(zipPath, db, srcSet);
        Assert.True(exp.Ok);
        Assert.True(File.Exists(zipPath));

        string dstDb = Path.Combine(_tempDir, "restored.db");
        string dstSet = Path.Combine(_tempDir, "restored_settings.json");
        var res = BackupRestoreService.RestoreBackup(zipPath, dstDb, dstSet);
        Assert.True(res.Ok);
        Assert.Contains("USD", File.ReadAllText(dstSet));

        using var rdb = new NetMeterDb(dstDb);
        rdb.Initialize();
        long down = rdb.Query(conn =>
        {
            using var c = conn.CreateCommand();
            c.CommandText = "SELECT down_bytes FROM daily_usage WHERE day = '2027-01-01';";
            return Convert.ToInt64(c.ExecuteScalar());
        });
        Assert.Equal(123456, down);
    }

    [Fact]
    public void DnsShield_ProtectsOfficialYouTubeAndGoogle_EvenUnderFamilyMode()
    {
        using var db = NewDb("yt_protect70.db");
        var shield = new DnsShieldEngine(db, Path.Combine(_tempDir, "yt_lists"));
        shield.Load();
        var cfg = shield.GetSnapshot().Config.Clone();
        cfg.ApplyLevel(ProtectionLevel.Family);
        shield.UpdateConfig(cfg);

        Assert.False(shield.CheckOnly("www.youtube.com").Blocked);
        Assert.False(shield.CheckOnly("rr1---sn-test.googlevideo.com").Blocked);
        Assert.False(shield.CheckOnly("i.ytimg.com").Blocked);
        Assert.False(shield.CheckOnly("youtubei.googleapis.com").Blocked);
        Assert.False(shield.CheckOnly("telegram.org").Blocked);
        Assert.False(shield.CheckOnly("github.com").Blocked);
    }

    [Fact]
    public void IpcProtocol_SerializesAndDeserializesNew70Contracts()
    {
        var route = new ProxyRouteRule { Id = "r1", App = "telegram", Mode = ProxyRouteMode.Socks5, Host = "127.0.0.1", Port = 9050, Enabled = true };
        var req = new IpcRequest("proxy_upsert", System.Text.Json.JsonSerializer.Serialize(route, IpcProtocol.Json));
        string wire = System.Text.Json.JsonSerializer.Serialize(req, IpcProtocol.Json);
        var back = System.Text.Json.JsonSerializer.Deserialize<IpcRequest>(wire, IpcProtocol.Json);
        Assert.NotNull(back);
        Assert.Equal("proxy_upsert", back!.Method);
        var backRoute = System.Text.Json.JsonSerializer.Deserialize<ProxyRouteRule>(back.Payload!, IpcProtocol.Json);
        Assert.Equal("telegram", backRoute!.App);
        Assert.Equal(ProxyRouteMode.Socks5, backRoute.Mode);
        Assert.Equal(9050, backRoute.Port);

        var snap = new NetworkSnapshotSummary("s1", "Before", DateTime.UtcNow, 2, true);
        string snapJson = System.Text.Json.JsonSerializer.Serialize(snap, IpcProtocol.Json);
        var backSnap = System.Text.Json.JsonSerializer.Deserialize<NetworkSnapshotSummary>(snapJson, IpcProtocol.Json);
        Assert.Equal("Before", backSnap!.Label);
        Assert.Equal(2, backSnap.DnsAdapterCount);
    }

    [Fact]
    public void PresetPackService_CleanlyRemovesQuotasAndDomainThrottles_PreservingUserRules()
    {
        using var db = NewDb("preset71_rollback.db");
        var quotas = new AppQuotaStore(db);
        var doms = new DomainThrottleStore(db);

        // Foydalanuvchining shaxsiy qoidalari (hatto hotspot ichida ham uchraydigan 'chrome'!)
        quotas.Upsert(new AppQuotaRule("customapp", 1024 * 1024 * 500, "Block", 0, true));
        quotas.Upsert(new AppQuotaRule("chrome", 1024L * 1024 * 1024 * 5, "Throttle", 1024 * 1024, true));
        doms.Upsert(new DomainThrottleRule("custom.org", 512 * 1024, true));

        // Hotspot presetini qo'llash -> steampowered.com / windowsupdate.com qo'shiladi, chrome esa foydalanuvchiniki qoladi
        var res = PresetPackService.Apply("hotspot", db);
        Assert.True(res.Ok);
        quotas.Load();
        Assert.Contains(doms.GetAll(), d => d.Domain == "steampowered.com");
        Assert.Contains(doms.GetAll(), d => d.Domain == "custom.org");
        Assert.Equal(1024L * 1024 * 1024 * 5, quotas.GetAll().Single(q => q.App == "chrome").DailyLimitBytes);

        // Presetni bekor qilish -> steampowered.com / windowsupdate.com o'chadi, foydalanuvchi qoidalari to'liq saqlanadi!
        int cleared = PresetPackService.ClearAllPresets(db);
        Assert.True(cleared >= 4);
        quotas.Load();
        Assert.DoesNotContain(doms.GetAll(), d => d.Domain == "steampowered.com");
        Assert.DoesNotContain(doms.GetAll(), d => d.Domain == "windowsupdate.com");
        Assert.Contains(doms.GetAll(), d => d.Domain == "custom.org");
        Assert.Contains(quotas.GetAll(), q => q.App == "customapp");
        Assert.Contains(quotas.GetAll(), q => q.App == "chrome");

        // Family presetida qbittorrent kvotasi qo'shilib, Clear da toza o'chishi shart
        Assert.True(PresetPackService.Apply("family", db).Ok);
        quotas.Load();
        Assert.Contains(quotas.GetAll(), q => q.App == "qbittorrent");
        PresetPackService.ClearAllPresets(db);
        quotas.Load();
        Assert.DoesNotContain(quotas.GetAll(), q => q.App == "qbittorrent");
    }

    [Fact]
    public async Task SplitTunnelProxy_BlockEnforcement_PacServer_And_Socks5Handshake_Work()
    {
        using var db = NewDb("proxy71.db");
        using var svc = new SplitTunnelProxyService(db);
        svc.Load();
        svc.Upsert(new ProxyRouteRule { Id = "r_blk", App = "badapp", Mode = ProxyRouteMode.Block, Enabled = true });
        svc.Upsert(new ProxyRouteRule { Id = "r_s5", App = "chrome", Mode = ProxyRouteMode.Socks5, Host = "127.0.0.1", Port = 10808, Enabled = true });

        var blocked = svc.GetBlockedApps();
        Assert.Single(blocked);
        Assert.Equal("badapp", blocked[0]);

        string pac = svc.BuildPacScript();
        Assert.Contains("FindProxyForURL", pac);
        Assert.Contains("SOCKS5 127.0.0.1:10808", pac);
        Assert.Contains("192.168.0.0", pac);

        // Haqiqiy lokal SOCKS5 RFC-1928 handshake testi
        using var mockSocks = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        mockSocks.Start();
        int socksPort = ((System.Net.IPEndPoint)mockSocks.LocalEndpoint).Port;
        var acceptTask = Task.Run(async () =>
        {
            using var cli = await mockSocks.AcceptTcpClientAsync();
            var ns = cli.GetStream();
            byte[] buf = new byte[3];
            int n = await ns.ReadAsync(buf);
            if (n == 3 && buf[0] == 0x05)
                await ns.WriteAsync(new byte[] { 0x05, 0x00 });
        });
        var testRes = await SplitTunnelProxyService.TestProxyAsync("127.0.0.1", socksPort, 2000, ProxyRouteMode.Socks5);
        await acceptTask;
        Assert.True(testRes.Ok);
        Assert.Contains("SOCKS5", testRes.Message);
        Assert.Contains("NoAuth", testRes.Message);

        // Lokal HTTP PAC serveri roundtrip testi
        int pacPort;
        using (var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0))
        {
            probe.Start();
            pacPort = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        }
        var pacSt = svc.StartPacServer(pacPort);
        Assert.True(pacSt.Running, pacSt.LastError);
        using var http = new System.Net.Http.HttpClient();
        string servedPac = await http.GetStringAsync(pacSt.PacUrl);
        Assert.Contains("FindProxyForURL", servedPac);
        Assert.False(svc.StopPacServer().Running);
    }

    [Fact]
    public void LanDnsServer_DoHDoTConfig_MaintenanceLogRotation_And_WifiPruning_Work()
    {
        using var db = NewDb("maint71.db");
        var shield = new DnsShieldEngine(db, Path.Combine(_tempDir, "lists71"));
        using var lanDns = new LanDnsServerService(shield, port: 0) { SkipFirewallRule = true };

        lanDns.ConfigureUpstream("DoH", LanDnsServerService.AdGuardDohUrl);
        var st1 = lanDns.GetStatus();
        Assert.Equal("DoH", st1.UpstreamMode);
        Assert.Contains("adguard", st1.UpstreamDns, StringComparison.OrdinalIgnoreCase);

        lanDns.ConfigureUpstream("DoT");
        var st2 = lanDns.GetStatus();
        Assert.Equal("DoT", st2.UpstreamMode);
        Assert.Contains("853", st2.UpstreamDns);

        // Log rotation (256 KB -> <= 128 KB)
        string fakeData = Path.Combine(_tempDir, "rot_data");
        Directory.CreateDirectory(fakeData);
        string bigLog = Path.Combine(fakeData, "error.log");
        File.WriteAllBytes(bigLog, new byte[256 * 1024]);
        Assert.True(MaintenanceService.RotateErrorLogIfNeeded(fakeData, maxBytes: 150 * 1024));
        Assert.True(new FileInfo(bigLog).Length <= 128 * 1024);

        // Wi-Fi signal history 30-day retention inside OptimizeAndPruneDb
        var wifi = new WifiSignalHistory(db);
        wifi.Record(75, "OldWiFi", true, DateTime.UtcNow.AddDays(-45));
        wifi.Record(92, "NowWiFi", true, DateTime.UtcNow);
        var pruneRes = MaintenanceService.OptimizeAndPruneDb(db, retentionDays: 180);
        Assert.True(pruneRes.Ok);
        Assert.True(pruneRes.PrunedRows >= 1);
        wifi.Load();
        var rem = wifi.Recent(10);
        Assert.Single(rem);
        Assert.Equal("NowWiFi", rem[0].Ssid);
    }

    [Fact]
    public void IpcServer_And_RemotePipeBackend_LivePipeRoundtrip_V70_And_V71_Work()
    {
        using var db = NewDb("ipc71.db");
        using var local = new LocalBackend(startLoops: false, db: db, settings: new AppSettings { LanFleetAutoDiscovery = false });
        string pipeName = "NetMeter.Test71.Pipe." + Guid.NewGuid().ToString("N");
        using var server = new IpcServer(local, pipeName);
        server.Start();

        using var client = new RemotePipeBackend(pipeName, connectTimeoutMs: 2500);
        Assert.True(client.TryPing());

        // 1. Maintenance & Self-Check over live pipe
        var scan = client.ScanMaintenance();
        Assert.NotNull(scan);
        var sc = client.RunSelfCheck();
        Assert.NotNull(sc);
        Assert.True(client.OptimizeAndPruneDb(180).Ok);

        // 2. Preset Apply & Clear over live pipe
        var presetRes = client.ApplyPresetPack("gaming");
        Assert.True(presetRes.Ok);
        Assert.True(client.ClearPresetPacks() >= 3);

        // 3. Network Snapshot Create / List / Delete over live pipe
        var created = client.CreateNetworkSnapshot("PipeTestSnap");
        Assert.True(created.Ok);
        Assert.Contains(client.ListNetworkSnapshots(), s => s.Id == created.SnapshotId);
        client.DeleteNetworkSnapshot(created.SnapshotId!);
        Assert.DoesNotContain(client.ListNetworkSnapshots(), s => s.Id == created.SnapshotId);

        // 4. Split-Tunnel Proxy CRUD + PAC Status over live pipe
        client.UpsertProxyRoute(new ProxyRouteRule { Id = "p_ipc", App = "telegram", Mode = ProxyRouteMode.Socks5, Host = "127.0.0.1", Port = 1080, Enabled = true });
        Assert.Contains(client.GetProxyRoutes(), r => r.Id == "p_ipc" && r.App == "telegram");
        var pacSt = client.GetProxyPacStatus();
        Assert.Equal(1, pacSt.ActiveRuleCount);
        client.RemoveProxyRoute("p_ipc");
        Assert.DoesNotContain(client.GetProxyRoutes(), r => r.Id == "p_ipc");

        // 5. DoH / DoT LAN DNS Upstream config over live pipe
        var dnsSt = client.SetLanDnsUpstream("DoH", LanDnsServerService.Quad9DohUrl);
        Assert.Equal("DoH", dnsSt.UpstreamMode);
        Assert.Contains("quad9", dnsSt.UpstreamDns, StringComparison.OrdinalIgnoreCase);

        // 6. Wi-Fi Signal History & LAN Fleet Export/Import over live pipe
        Assert.NotNull(client.GetWifiSignalHistory());
        string fleetDir = Path.Combine(_tempDir, "fleet_ipc");
        string selfFile = Path.Combine(fleetDir, "self.nmfleet.json");
        Assert.True(client.ExportLanFleetSummary(selfFile));
        Assert.True(File.Exists(selfFile));
        LanFleetSyncService.SaveSummaryToFile(Path.Combine(fleetDir, "peer2.nmfleet.json"),
            new FleetPeerSummary("REMOTE-PC-71", DateTime.UtcNow, 5000, 1000, 9000, 2000, 42));
        var fleet = client.ImportLanFleetDirectory(fleetDir);
        Assert.True(fleet.PeerCount >= 2);
        Assert.Contains(fleet.Peers, p => p.MachineName == "REMOTE-PC-71");
    }
}
