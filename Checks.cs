using System.Net.Http;

static class Checks
{
    sealed class Response(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (body == "offline") throw new HttpRequestException();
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
            using var client = new HttpClient(new Response(response));
            return await Lyrics.Load(song, online, CancellationToken.None, dir.FullName, client);
        }
        try
        {
            const string meta = """{"trackName":"Test","artistName":"Artist","albumName":"Album","duration":120,""";
            if ((await Load("")).Plain != "暂无匹配歌词") throw new Exception("404");
            try { await Load("offline"); throw new Exception("Connection"); } catch (HttpRequestException) { }
            if ((await Load(meta + """ "syncedLyrics":"[00:02]Line"}""")).Lines.Length != 1) throw new Exception("Sync");
            if ((await Load("offline", false)).Lines.Length != 1) throw new Exception("Cache");
            File.WriteAllText(Path.Combine(dir.FullName, song.Key + ".lrc"), "[00:03.5]Local");
            if ((await Load("offline", false)).Lines.Single().Text != "Local") throw new Exception("Override");
            song = song with { Seconds = 121 };
            if ((await Load(meta + """ "plainLyrics":"Text"}""")).Plain != "Text") throw new Exception("Plain");
            song = song with { Seconds = 122 };
            if ((await Load(meta + """ "instrumental":true}""")).Plain != "纯音乐") throw new Exception("Instrumental");
        }
        finally { dir.Delete(true); }
    }
    public static int Run()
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
        result.Add("15 layout tests passed");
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
        CheckLyrics().GetAwaiter().GetResult();
        result.Add("Sync, plain, instrumental, missing, offline, cache and override passed");
        result.Add("Taskbar: " + Dock.Read());
        return Muffins.CheckWindows(result);
    }
}
partial class Muffins
{
    internal static int CheckWindows(List<string> result)
    {
        var app = new Muffins { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                app.Build();
                app.player.Changed += app.Reload;
                app.player.Artwork += app.Theme;
                app.player.State += app.Update;
                app.prefs.Online = false;
                await app.player.Refresh();
                app.ShowPanel(false);
                await Task.Delay(1100);
                app.Tick();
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
                app.ShowPanel(true);
                app.panel.UpdateLayout();
                result.Add($"Settings height={app.settings.ActualHeight} panel={app.panel.ActualHeight}");
                app.ShowPanel(false);
                app.panel.UpdateLayout();
                result.Add($"Main height={app.main.ActualHeight} panel={app.panel.ActualHeight}");
                app.panel.Hide();
                if (app.lines.Children.Count != 0) throw new Exception("Hidden lyrics retained");
                app.ShowPanel(false);
                if (app.lines.Children.Count == 0) throw new Exception("Lyrics not recreated");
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
