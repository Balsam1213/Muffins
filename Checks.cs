using System.Net.Http;

static class Checks
{
    sealed class Response(Func<HttpRequestMessage, string> content) : HttpMessageHandler
    {
        public int Requests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Requests++;
            string body = content(request);
            if (body == "offline") throw new HttpRequestException();
            if (body == "limited")
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.TooManyRequests)
                {
                    Headers = { RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(1)) }
                });
            return Task.FromResult(new HttpResponseMessage(body == "" ? System.Net.HttpStatusCode.NotFound : System.Net.HttpStatusCode.OK)
            { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") });
        }
    }
    static async Task CheckLyrics()
    {
        var dir = Directory.CreateTempSubdirectory("muffins-tests-");
        var song = new Song("Test", "Artist", "Album", 120);
        async Task<Lyrics> Load(string response, bool online = true)
        {
            using var client = new HttpClient(new Response(_ => response));
            return await Lyrics.Load(song, online, CancellationToken.None, dir.FullName, client);
        }
        try
        {
            const string meta = """{"trackName":"Test","artistName":"Artist","albumName":"Album","duration":120,""";
            var missing = await Load("");
            if (missing.Plain != "暂无匹配歌词" || !missing.CanRetry) throw new Exception("404");
            if (!(await Load("offline")).Plain.StartsWith("无法连接")) throw new Exception("Connection");
            if ((await Load(meta + """ "syncedLyrics":"[00:02]Line"}""")).Lines.Length != 1) throw new Exception("Sync");
            if ((await Load("offline", false)).Lines.Length != 1) throw new Exception("Cache");
            File.WriteAllText(Path.Combine(dir.FullName, song.Key + ".lrc"), "[00:03.5]Local");
            if ((await Load("offline", false)).Lines.Single().Text != "Local") throw new Exception("Override");
            song = song with { Seconds = 121 };
            var text = await Load(meta + """ "plainLyrics":"Text"}""");
            if (text.Plain != "Text" || text.CanRetry) throw new Exception("Plain");
            song = song with { Seconds = 122 };
            if ((await Load(meta + """ "instrumental":true}""")).Plain != "纯音乐") throw new Exception("Instrumental");

            var duet = new Song("Test！", "Artist, Guest", "Compilation", 120);
            const string match = """{"trackName":"Test","artistName":"Artist","albumName":"Original","duration":120,"syncedLyrics":"[00:02]Online"}""";
            const string wrong = """{"trackName":"Test - Live","artistName":"Artist","albumName":"Compilation","duration":120,"syncedLyrics":"[00:02]Wrong"}""";
            var fixture = new Response(req => req.RequestUri!.AbsolutePath.EndsWith("get") ? "" : $"[{match},{wrong}]");
            using var simulated = new HttpClient(fixture);
            var fallback = await Lyrics.Load(duet, true, CancellationToken.None, dir.FullName, simulated);
            if (fallback.Lines.Single().Text != "Online" || fixture.Requests != 2) throw new Exception("Version fallback");
            int queries = fixture.Requests;
            var offline = await Lyrics.Load(duet, false, CancellationToken.None, dir.FullName, simulated, refresh: true);
            if (offline.Lines.Single().Text != "Online" || fixture.Requests != queries) throw new Exception("Offline requery");
            var updated = new Response(req => req.RequestUri!.AbsolutePath.EndsWith("get") ? "" : $"[{match.Replace("Online", "Updated")}]");
            using var updateClient = new HttpClient(updated);
            if ((await Lyrics.Load(duet, true, CancellationToken.None, dir.FullName, updateClient, refresh: true))
                .Lines.Single().Text != "Updated") throw new Exception("Refresh online cache");
            File.WriteAllText(Path.Combine(dir.FullName, duet.LocalLyricsKey + ".lrc"), "[00:03]Import");
            if ((await Lyrics.Load(duet with { Seconds = 0 }, true, CancellationToken.None, dir.FullName, simulated, refresh: true))
                .Lines.Single().Text != "Import" || fixture.Requests != queries) throw new Exception("Local LRC before duration");

            var ambiguous = new Response(req => req.RequestUri!.Host != "lrclib.net" || req.RequestUri.AbsolutePath.EndsWith("get") ? "" :
                $"[{match},{match.Replace("Online", "Different recording")}]");
            using var ambiguousClient = new HttpClient(ambiguous);
            var undecided = await Lyrics.Load(duet with { Album = "Different compilation" }, true, CancellationToken.None, dir.FullName, ambiguousClient);
            if (!undecided.Plain.StartsWith("找到多个")) throw new Exception("Ambiguous search");

            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            try
            {
                await Lyrics.Load(song with { Album = "Cancelled" }, true, cancelled.Token, dir.FullName, simulated);
                throw new Exception("Expected cancellation");
            }
            catch (OperationCanceledException) { }

            var aliasSong = new Song("絕", "傅又宣-傅珮嘉", "傅珮嘉", 222);
            const string studio = """{"trackName":"絕","artistName":"Maggie Fu","albumName":"傅珮嘉","duration":222,"syncedLyrics":"[00:01.2]Studio"}""";
            const string live = """{"trackName":"絕","artistName":"傅珮嘉","albumName":"Concert YY","duration":222,"syncedLyrics":"[00:02.4]Live"}""";
            const string wrongArtist = """{"trackName":"絕","artistName":"張敬軒","albumName":"傅珮嘉","duration":222,"syncedLyrics":"[00:03]Other artist"}""";
            var aliasResponse = new Response(req => req.RequestUri!.AbsolutePath.EndsWith("get") ? "" :
                req.RequestUri.Query.Contains("artist_name=") ? $"[{live}]" : $"[{studio},{live},{wrongArtist}]");
            using var aliasClient = new HttpClient(aliasResponse);
            var resolvedAlias = await Lyrics.Load(aliasSong, true, CancellationToken.None, dir.FullName, aliasClient);
            if (resolvedAlias.Lines.Length != 1 || resolvedAlias.Lines[0].Text != "Studio")
                throw new Exception("Artist aliases across Spotify and LRCLIB did not resolve the matching album");
            var translatedCredit = new Song("我要快樂", "張惠妹", "我要快樂 (Deluxe Version)", 251);
            const string collection = """{"trackName":"我要快樂","artistName":"A-Mei (張惠妹)","albumName":"國語情歌","duration":251,"syncedLyrics":"[00:01]Collection"}""";
            const string deluxe = """{"trackName":"我要快樂","artistName":"A-Mei Chang","albumName":"我要快樂 (Deluxe Version)","duration":251,"syncedLyrics":"[00:02]Deluxe"}""";
            using var languageClient = new HttpClient(new Response(req => req.RequestUri!.AbsolutePath.EndsWith("get") ? "" :
                req.RequestUri.Query.Contains("artist_name=") ? $"[{collection}]" : $"[{deluxe},{collection}]"));
            var resolvedTranslation = await Lyrics.Load(translatedCredit, true, CancellationToken.None, dir.FullName, languageClient);
            if (resolvedTranslation.Lines.Length != 1 || resolvedTranslation.Lines[0].Text != "Deluxe")
                throw new Exception("Translated artist credit did not resolve the matching album");

            await CheckEmptyLyrics(dir.FullName);
            await CheckBackup(dir.FullName);
        }
        finally { dir.Delete(true); }
    }

    static async Task CheckEmptyLyrics(string folder)
    {
        var song = new Song("想着你的感觉", "陳偉聯", "新謠", 239);
        const string credits = "[00:00.00-1] 作词 : 梁文福\n[00:00.00-1] 作曲 : 梁文福";
        const string plain = """{"trackName":"想着你的感觉","artistName":"陳偉聯","albumName":"新謠","duration":239,"plainLyrics":"第一句\n第二句"}""";
        var cache = Path.Combine(folder, song.Key + ".txt");
        File.WriteAllText(cache, credits);
        var withCredits = plain.Replace("\"plainLyrics\"", "\"syncedLyrics\":\"[00:00]作词：某人\",\"plainLyrics\"");
        using var client = new HttpClient(new Response(req => req.RequestUri!.Host == "lrclib.net" ? withCredits : ""));
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var lyrics = await Lyrics.Load(song, true, CancellationToken.None, folder, client);
            if (lyrics.Plain != "第一句\n第二句")
                throw new Exception("Credits-only LRC bypassed usable lyrics");
        }
        const string candidates = """
            {"code":200,"result":{"songs":[
              {"id":11,"name":"想着你的感觉","artists":[{"name":"陈伟联"}],"album":{"name":"新謠"},"duration":239213},
              {"id":12,"name":"想着你的感觉","artists":[{"name":"陈伟联"}],"album":{"name":"新谣"},"duration":239255}
            ]}}
            """;
        string other = """{"code":200,"lrc":{"lyric":"[00:00]作詞：某人\n[00:00.43]作曲：某人"}}""";
        var attempts = new List<long>();
        using var fallback = new HttpClient(new Response(req =>
        {
            var uri = req.RequestUri!;
            if (uri.Host == "lrclib.net") return "";
            if (uri.AbsolutePath.EndsWith("/web")) return candidates;
            bool first = uri.Query.StartsWith("?id=11&");
            attempts.Add(first ? 11 : 12);
            return first ? System.Text.Json.JsonSerializer.Serialize(new { code = 200, lrc = new { lyric = credits } }) : other;
        }));
        var kept = await Lyrics.Load(song, true, CancellationToken.None, folder, fallback, refresh: true);
        if (!kept.RetainedCache || kept.Plain != "第一句\n第二句" || File.ReadAllText(cache) != kept.Plain)
            throw new Exception("Credits replaced usable cached lyrics");
        File.WriteAllText(cache, credits);
        if (!(await Lyrics.Load(song, false, CancellationToken.None, folder, fallback)).CanRetry)
            throw new Exception("Offline credits displayed as lyrics");
        if (!(await Lyrics.Load(song, true, CancellationToken.None, folder, fallback)).CanRetry)
            throw new Exception("All credits must leave retry available");
        attempts.Clear();
        other = """{"code":200,"lrc":{"lyric":"[00:00]作词：某人\n[00:08]第一句\n[00:12]第二句"}}""";
        var repaired = await Lyrics.Load(song, true, CancellationToken.None, folder, fallback);
        if (!attempts.SequenceEqual(new long[] { 11, 12 }) || repaired.Lines.Last().Text != "第二句" ||
            !File.ReadAllText(cache).Contains("第二句")) throw new Exception("Second NetEase recording skipped");
        var import = Path.Combine(folder, song.LocalLyricsKey + ".lrc");
        File.WriteAllText(import, credits);
        var local = await Lyrics.Load(song, false, CancellationToken.None, folder, fallback);
        if (local.Plain != repaired.Plain || File.ReadAllText(import) != credits)
            throw new Exception("Invalid import obscured valid cache or was modified");
    }

    static async Task CheckBackup(string folder)
    {
        var song = new Song("月光", "張惠妹", "原聲", 120);
        const string primary = """{"trackName":"月光","artistName":"張惠妹","albumName":"原聲","duration":120,"plainLyrics":"Plain"}""";
        const string search = """
            {"code":200,"result":{"songs":[
              {"id":1,"name":"月光","artists":[{"name":"其他"}],"album":{"name":"原声"},"duration":120000},
              {"id":2,"name":"月光 (Live)","artists":[{"name":"张惠妹"}],"album":{"name":"原声"},"duration":120000},
              {"id":3,"name":"月光","artists":[{"name":"张惠妹"}],"album":{"name":"原声"},"duration":122001},
              {"id":4,"name":"月光","artists":[{"name":"张惠妹"}],"album":{"name":"精选"},"duration":120000},
              {"id":5,"name":"月光","artists":[{"name":"张惠妹"}],"album":{"name":"原声"},"duration":120250}
            ]}}
            """;
        const string original = """{"code":200,"lrc":{"lyric":"[00:02]原文"},"tlyric":{"lyric":"[00:02]Translation"}}""";
        string first = "", second = original, candidates = search;
        int primaryRequests = 0, backupRequests = 0;
        using var cancel = new CancellationTokenSource();
        var handler = new Response(req =>
        {
            var uri = req.RequestUri!;
            if (uri.Host == "lrclib.net") { primaryRequests++; return first; }
            if (uri.Host != "music.163.com") throw new Exception("Unexpected service");
            backupRequests++;
            if (uri.AbsolutePath == "/api/search/get/web")
                return second == "limited" ? second : candidates;
            if (uri.AbsolutePath != "/api/song/lyric" || !uri.Query.StartsWith("?id=5&"))
                throw new Exception("Wrong NetEase recording");
            if (second == "cancel") cancel.Cancel();
            return second;
        });
        using var client = new HttpClient(handler);
        var stages = new List<string>();
        Task<Lyrics> Refresh() => Lyrics.Load(song, true, CancellationToken.None, folder, client, true, stages.Add);
        if ((await Refresh()).Lines.Single().Text != "原文" || backupRequests != 2 ||
            !stages.SequenceEqual(new[] { "正在查询 LRCLIB…", "正在查询网易云音乐…" }))
            throw new Exception("NetEase fallback or progress");
        int before = handler.Requests;
        if ((await Lyrics.Load(song, true, CancellationToken.None, folder, client)).Plain != "原文" || handler.Requests != before)
            throw new Exception("NetEase cache");
        var noDuration = song with { Seconds = 0 };
        if (!(await Lyrics.Load(noDuration, true, CancellationToken.None, folder, client)).CanRetry)
            throw new Exception("Ambiguous NetEase versions without duration");
        candidates = search.Replace("\"id\":3", "\"id\":0");
        var untimed = await Lyrics.Load(noDuration, true, CancellationToken.None, folder, client);
        if (untimed.Plain != "原文" || untimed.Lines.Length != 0) throw new Exception("Backup without duration");
        candidates = search.Replace("120250", "119750").Replace("精选", "原声").Replace("120000", "120250");
        var ambiguous = await Lyrics.Load(song, true, CancellationToken.None, folder, client, true);
        if (!ambiguous.RetainedCache) throw new Exception("Equidistant NetEase versions");
        candidates = search;
        first = primary;
        second = original.Replace("原文", "新同步");
        if ((await Refresh()).Lines.Single().Text != "新同步") throw new Exception("Plain to sync");
        second = """{"code":200,"uncollected":true}""";
        var retained = await Refresh();
        if (!retained.RetainedCache || retained.Lines.Single().Text != "新同步") throw new Exception("Cache downgrade");
        first = second = "offline";
        if (!(await Refresh()).RetainedCache) throw new Exception("Failed refresh");
        second = "cancel";
        try
        {
            await Lyrics.Load(song, true, cancel.Token, folder, client, true);
            throw new Exception("Expected backup cancellation");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        if ((await Lyrics.Load(song, false, CancellationToken.None, folder, client)).Plain != "新同步")
            throw new Exception("Cache overwritten");

        var alias = new Song("絕", "傅又宣-傅珮嘉", "傅珮嘉", 222);
        candidates = """
            {"code":200,"result":{"songs":[
              {"id":5,"name":"绝","artists":[{"name":"傅佩嘉"}],"album":{"name":"高雪岚"},"duration":221626}
            ]}}
            """;
        second = original;
        if ((await Lyrics.Load(alias, true, CancellationToken.None, folder, client, true)).Plain != "原文")
            throw new Exception("NetEase alias conversion after primary network error");
        candidates = search.Replace("""[{"name":"张惠妹"}]""", """[{"name":"合唱者"},{"name":"张惠妹"}]""");
        if ((await Refresh()).Plain != "原文") throw new Exception("Second singer on matching album");
        var wrongAlbum = song with { Album = "Other" };
        if (!(await Lyrics.Load(wrongAlbum, true, CancellationToken.None, folder, client)).CanRetry)
            throw new Exception("Partial credit must require the same album");
        candidates = search;
        first = "limited";
        before = primaryRequests;
        for (int i = 0; i < 2; i++)
            if (await Refresh() is not { Plain: "原文", RetainedCache: false })
                throw new Exception("Primary throttling blocked NetEase");
        if (primaryRequests != before + 1) throw new Exception("LRCLIB throttle");
        second = "limited";
        before = backupRequests;
        var unknown = song with { Album = "Uncached" };
        for (int i = 0; i < 2; i++)
            if (!(await Lyrics.Load(unknown, true, CancellationToken.None, folder, client)).Plain.Contains("服务繁忙"))
                throw new Exception("Throttle status");
        if (backupRequests != before + 1 || File.Exists(Path.Combine(folder, unknown.Key + ".txt")))
            throw new Exception("NetEase throttle or cached failure");
    }
    public static int Run(bool verifyPosition)
    {
        var result = new List<string>();
        foreach (var scale in new[] { 1, 1.25, 1.5, 1.75, 2 })
        {
            var bounds = new Rect(0, 960 * scale, 1600 * scale, 48 * scale);
            foreach (int x in new[] { 300, 1000, 1320 })
            {
                var r = Dock.Fit(bounds, x * scale, 1400 * scale, scale);
                if (x == 1320 ? !r.IsEmpty : r.IsEmpty || r.Left < x * scale || r.Right > 1400 * scale) return 1;
            }
        }
        foreach (var scale in new[] { 1, 1.25, 1.5, 1.75, 2 })
        foreach (var height in new[] { 32, 40, 48, 49, 56 })
        {
            var bounds = new Rect(0, 960, 1600 * scale, Math.Ceiling(height * scale));
            var r = Dock.Fit(bounds, 300, 1400 * scale, scale);
            double above = r.Top - bounds.Top, below = bounds.Bottom - r.Bottom;
            if (r.IsEmpty || Math.Min(above,below) < 4 * scale || Math.Abs(above-below) > 1 ||
                r.Height > 40 * scale) return 5;
        }
        result.Add("15 horizontal and 25 vertical layout tests passed");
        foreach (var scale in new[] { 1, 1.25, 1.5, 1.75, 2 })
        {
            var area = new System.Drawing.Rectangle(-1920, 35, 1920, 1200);
            var panel = Muffins.PanelAtBottomRight(area, new Size(356, 452), scale);
            double gap = Math.Round(12 * scale);
            if (panel.Right != area.Right - gap || panel.Bottom != area.Bottom - gap ||
                panel.Width != Math.Round(356 * scale) || panel.Height != Math.Round(452 * scale)) return 6;
        }
        if (!Player.RestartedAtBeginning(33, 0, true) || Player.RestartedAtBeginning(33, 0, false)
            || Player.RestartedAtBeginning(2, 0, true) || Player.RestartedAtBeginning(33, 15, true)) return 7;
        result.Add("5 panel anchor scales and previous restart evidence passed");
        var left = new System.Drawing.Rectangle(-1920, 0, 1920, 1040);
        var primary = new System.Drawing.Rectangle(0, 0, 2560, 1528);
        var floating = Muffins.SnapToArea(new Rect(-1910, 6, 356, 452), left, 1);
        if (floating.Left != left.Left || floating.Top != 0) return 4;
        var restored = Muffins.SnapToArea(floating, primary, 1.5);
        if (restored.Left != 0 || restored.Top != 0) return 4;
        var smaller = Muffins.SnapToArea(new Rect(2000, 900, 534, 678), new(0, 0, 1440, 900), 1.5);
        if (smaller.Right != 1440 || smaller.Bottom != 900) return 4;
        result.Add("Secondary screen, removal and smaller work area simulations passed");
        var lyric = Lyrics.Parse("[offset:100]\n[00:01.23][01:20.5]A\n[00:02.100]B");
        if (!lyric.Lines.Select(l => l.Ms).SequenceEqual(new[] { 1130, 2000, 80400 }) || Lyrics.Parse("plain").Lines.Length != 0) return 2;
        result.Add("LRC and plain text passed");
        try { CheckLyrics().GetAwaiter().GetResult(); }
        catch (Exception e)
        {
            result.Add(e.ToString());
            File.WriteAllLines(Path.Combine(Path.GetTempPath(), "Muffins-check.txt"), result);
            return 8;
        }
        result.Add("Lyrics: sync, plain, instrumental, missing, offline, import, artist aliases and ambiguity passed");
        result.Add("Credits-only LRC rejected for imports, cache and both services; alternate recording and retry passed");
        result.Add("NetEase fallback, original LRC, plain upgrade, refresh, cache preservation, cancellation and independent throttles passed");
        result.Add("Taskbar: " + Dock.Read());
        return Muffins.CheckWindows(result, verifyPosition);
    }
}
partial class Muffins
{
    sealed class NetEaseOnly() : DelegatingHandler(new HttpClientHandler())
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            request.RequestUri!.Host == "lrclib.net"
                ? Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound))
                : base.SendAsync(request, token);
    }

    static async Task CheckOnlineLyrics(List<string> result)
    {
        var folder = Directory.CreateTempSubdirectory("muffins-lyrics-");
        try
        {
            var song = new Song("Never Gonna Give You Up", "Rick Astley", "Whenever You Need Somebody", 213);
            Song[] tracks = [
                song,
                new Song("絕", "傅又宣-傅珮嘉", "傅珮嘉", 222),
                new Song("我要快樂", "張惠妹", "我要快樂 (Deluxe Version)", 251)
            ];
            bool failed = false;
            foreach (var track in tracks.Append(song with { Album = "Muffins verification compilation" }))
            {
                var stages = new List<string>();
                var lyrics = await Lyrics.Load(track, true, CancellationToken.None, folder.FullName, progress: stages.Add);
                result.Add($"LRCLIB {track.Title} ({track.Album}): {lyrics.Lines.Length} synced lines, {string.Join(" / ", stages)}");
                if (stages.Count != 1 || lyrics.Lines.Length == 0) failed = true;
            }
            var duet = new Song("又是艷陽天", "韋禮安", "陪著我的時候想著她", 282);
            var stagesDuet = new List<string>();
            var live = await Lyrics.Load(duet, true, CancellationToken.None, folder.FullName, progress: stagesDuet.Add);
            result.Add($"Live duet: {live.Lines.Length} synced lines, {string.Join(" / ", stagesDuet)}");
            if (live.Lines.Length == 0) failed = true;
            using var backup = new HttpClient(new NetEaseOnly());
            var creditsOnly = new Song("想着你的感觉", "陳偉聯", "新謠", 239);
            foreach (var track in tracks.Append(duet).Append(creditsOnly))
            {
                var lyrics = await Lyrics.Load(track, true, CancellationToken.None, folder.FullName, backup, refresh: true);
                bool ok = !lyrics.RetainedCache && lyrics.Lines.Length > 0 &&
                    (track != creditsOnly || lyrics.Lines.Any(l => l.Ms > 60000 && l.Text.Length > 0));
                result.Add($"NetEase after simulated LRCLIB miss: {track.Title} " +
                    (ok ? $"{lyrics.Lines.Length} synced lines" : lyrics.RetainedCache ? "old cache retained" : lyrics.Plain));
                if (!ok) failed = true;
            }
            if (failed) throw new Exception("Live lyrics check failed, see provider results");
        }
        finally { folder.Delete(true); }
    }
    internal static int CheckWindows(List<string> result, bool verifyPosition)
    {
        var app = new Muffins { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                app.profiling = true;
                app.prefs.Floating = false;
                app.Build();
                if (app.syncAdjust.Visibility != Visibility.Collapsed || app.refreshLyrics.Visibility != Visibility.Collapsed)
                    throw new Exception("Lyrics controls should be hidden without a track");
                if (app.slider.IsMoveToPointEnabled) throw new Exception("Native slider consumes track clicks");
                await app.Locate();
                if (app.bar.IsVisible || app.transport.Count != 3) throw new Exception("Idle or dock controls");
                result.Add("No song: hidden strip; transport controls only in panel");
                var slot = await Task.Run(Dock.Read);
                if (!slot.IsEmpty && Dock.Available(out _))
                {
                    app.PlaceStrip(slot);
                    await Task.Delay(350);
                    var actual = Dock.Bounds(app.bar);
                    var area = Forms.Screen.PrimaryScreen!;
                    result.Add($"Live strip={actual}, work bottom={area.WorkingArea.Bottom}, screen bottom={area.Bounds.Bottom}");
                    app.bar.Hide();
                    if (actual != slot) throw new Exception($"Unexpected strip bounds, expected {slot}");
                }
                app.player.Changed += app.Reload;
                app.player.Artwork += app.Theme;
                app.player.State += app.Update;
                app.prefs.Online = false;
                await app.player.Refresh();
                if (Environment.GetCommandLineArgs().Contains("--verify-current-lyrics"))
                {
                    var song = app.player.Track ?? throw new Exception("No Spotify track");
                    var folder = Directory.CreateTempSubdirectory("muffins-current-lyrics-");
                    try
                    {
                        result.Add($"Current metadata: {song.Title} | {song.Artist} | {song.Album} | {song.Seconds}s");
                        var current = await Lyrics.Load(song, true, CancellationToken.None, folder.FullName);
                        result.Add($"Current live lyrics: {current.Lines.Length} timed lines");
                        if (current.Lines.Length == 0 &&
                            !File.Exists(Path.Combine(folder.FullName, song.Key + ".txt")))
                            throw new Exception(current.Plain);
                    }
                    finally { folder.Delete(true); }
                }
                if (Environment.GetCommandLineArgs().Contains("--check-glass"))
                    await app.CheckGlass(result);
                if (Environment.GetCommandLineArgs().Contains("--verify-lyrics"))
                    await CheckOnlineLyrics(result);
                if (Environment.GetCommandLineArgs().Contains("--verify-previous"))
                    await app.CheckPrevious(result);
                if (!slot.IsEmpty && Dock.Available(out _)) app.PlaceStrip(slot);
                app.ShowPanel(false);
                await Task.Delay(1100);
                app.Tick();
                var docked = Dock.Bounds(app.panel);
                var expected = PanelAtBottomRight(Forms.Screen.PrimaryScreen!.WorkingArea,
                    new Size(app.panel.Width, app.panel.Height), Dock.PrimaryScale(app.panel));
                if (docked != expected) throw new Exception($"Docked panel {docked}, expected {expected}");
                var stripWasVisible = app.bar.IsVisible;
                app.bar.Hide();
                app.ShowPanel(true);
                if (Dock.Bounds(app.panel) != docked) throw new Exception("Panel shifted when the strip was hidden");
                app.ShowPanel(false);
                if (stripWasVisible && !slot.IsEmpty) app.PlaceStrip(slot);
                result.Add($"Right-bottom panel={docked}, same through settings and hidden strip; strip initially visible={stripWasVisible}");
                if (app.player.Track is { } s)
                {
                    if (app.lyrics.Lines.Length == 0 && Preferences.Load().Online)
                    {
                        try
                        {
                            var online = await Lyrics.Load(s, true, CancellationToken.None);
                            result.Add(online.Lines.Length > 0 ? "Downloaded synchronized lyrics" :
                                online.Plain.StartsWith("暂无") ? online.Plain : "Plain or instrumental");
                            app.lyrics = await Lyrics.Load(s, false, CancellationToken.None);
                            app.RenderLyrics();
                            app.Tick();
                        }
                        catch (Exception e) { result.Add(e.GetType().Name); }
                    }
                }
                result.Add($"Session={app.player.Track != null} art={app.player.Cover != null} seek={app.player.CanSeek} length={app.player.Duration} cached synced lines={app.lyrics.Lines.Length}");
                if (app.player.Track != null)
                {
                    var originalLyrics = app.lyrics;
                    foreach (var state in new[] { "正在读取歌词…", "纯音乐", "纯文本歌词", "[00:02]同步歌词" })
                    {
                        app.lyrics = Lyrics.Parse(state);
                        app.RenderLyrics();
                        if (app.refreshLyrics.IsVisible || app.lyricStatus.IsVisible)
                            throw new Exception("Refresh should only be visible after an unsuccessful lookup");
                    }
                    app.lyrics = Lyrics.Unavailable("暂无匹配歌词");
                    app.RenderLyrics();
                    app.panel.UpdateLayout();
                    var center = app.refreshLyrics.TranslatePoint(
                        new Point(app.refreshLyrics.ActualWidth / 2, app.refreshLyrics.ActualHeight / 2), app.lyricArea);
                    if (!app.refreshLyrics.IsVisible || !app.refreshLyrics.IsEnabled || app.syncAdjust.IsVisible ||
                        (string?)app.refreshLyrics.Content != "\uE72C" ||
                        Math.Abs(center.X - app.lyricArea.ActualWidth / 2) > 1 ||
                        Math.Abs(center.Y - app.lyricArea.ActualHeight / 2) > 1)
                        throw new Exception("Expected an icon-only refresh button centered in the empty lyrics area");
                    var previousLookup = app.lookup;
                    app.refreshLyrics.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if (app.lookup == previousLookup) throw new Exception("Refresh did not start a new lookup");
                    app.lookup?.Cancel();
                    app.lyrics = originalLyrics;
                    app.RenderLyrics();
                    result.Add($"Lyrics refresh icon centered at {center.X:F1},{center.Y:F1}; click starts lookup; hidden for loading, plain, synced and instrumental lyrics");
                }
                if (app.player.Track != null && app.player.Duration > 6)
                {
                    if (app.player.CanSeek && Environment.GetCommandLineArgs().Contains("--verify-jump"))
                        await app.CheckJump(result);
                    else if (verifyPosition && app.player.CanSeek)
                    {
                        await app.player.Refresh();
                        double original = app.player.Position;
                        bool playing = app.player.Playing;
                        bool accepted = await app.player.Seek(original);
                        await Task.Delay(500);
                        await app.player.Refresh();
                        result.Add($"Same-position seek accepted={accepted}, delta={app.player.Position-original:F2}s, playing={playing}->{app.player.Playing}");
                    }
                    if (app.player.Track == null) throw new Exception("Session changed during preview test");
                    app.lyrics = Lyrics.Parse("[00:00]起点\n[00:02]中间句\n[00:04]最后一句很长很长很长很长很长很长很长很长很长很长很长");
                    app.prefs.Offsets.Clear();
                    app.RenderLyrics();
                    app.dragging = true;
                    foreach (int pos in new[] { 0, 2, 5, 2, 0 })
                    {
                        app.slider.Value = pos;
                        app.Tick();
                        if (app.active != pos / 2 || app.caption.Text != app.lyrics.Lines[pos/2].Text ||
                            ((TextBlock)((Border)app.lines.Children[1]).Child).Text != app.caption.Text)
                            throw new Exception("Scrub mismatch");
                    }
                    app.prefs.Offsets[app.player.Track.Key] = 2200;
                    app.Tick();
                    if (app.active != 1) throw new Exception("Seek offset");
                    app.prefs.Offsets.Clear();
                    app.EndSeek(false);
                    app.prefs.Floating = true;
                    app.prefs.Pinned = true;
                    app.CollapseLyrics();
                    app.panel.UpdateLayout();
                    if (!app.compact || app.current.Text != app.caption.Text || app.lines.Children.Count != 0)
                        throw new Exception("Compact view");
                    await Task.Delay(300);
                    app.ShowPanel(false,true);
                    if (app.compact || app.lines.Children.Count != 3) throw new Exception("Expand");
                    app.prefs.Floating = false;
                    result.Add("Synthetic lyrics forward/back/abort + two-line compact/reopen passed");
                }
                else
                {
                    await app.Locate();
                    if (app.player.Track == null && app.bar.IsVisible) throw new Exception("Idle bar");
                }
                app.ShowPanel(true);
                app.panel.UpdateLayout();
                await Task.Delay(300);
                result.Add($"Settings height={app.settings.ActualHeight} panel={app.panel.ActualHeight}");
                if (app.settings.TranslatePoint(new Point(0, app.settings.ActualHeight), app.card).Y >
                    app.card.ActualHeight - app.card.Padding.Bottom + 1) throw new Exception("Settings clipped");
                app.ShowPanel(false);
                app.panel.UpdateLayout();
                result.Add($"Main height={app.main.ActualHeight} panel={app.panel.ActualHeight}");
                app.panel.Hide();
                if (app.lines.Children.Count != 0) throw new Exception("Hidden lyrics retained");
                app.ShowPanel(false);
                if (app.lines.Children.Count == 0 && !app.refreshLyrics.IsVisible)
                    throw new Exception("Lyrics or retry action not recreated");
                app.panel.Hide();
                result.Add("Panel hide/reopen passed");
                app.Shutdown(0);
            }
            catch (Exception e) { result.Add(e.ToString()); app.Shutdown(3); }
        };
        var status = app.Run();
        File.WriteAllLines(Path.Combine(Path.GetTempPath(), "Muffins-check.txt"), result);
        return status;
    }
}
