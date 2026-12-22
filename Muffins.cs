using System.Windows.Threading;
using System.Windows.Media.Animation;
using System.Runtime.InteropServices;

partial class Muffins : Application
{
    readonly Preferences prefs = Preferences.Load();
    readonly Player player = new();
    readonly Forms.NotifyIcon tray = new();
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    static readonly Stopwatch clock = Stopwatch.StartNew();
    readonly string log = Path.Combine(Preferences.Folder, "status.log");
    CancellationTokenSource? lookup;
    Lyrics lyrics = Lyrics.Parse("");
    Song? lyricSong;
    int active = -2;
    long last;
    bool locating;
    int generation;
    [STAThread]
    static int Main(string[] args)
    {
        // Avoid a dedicated GPU surface for two small windows.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        if (args.Contains("--profile")) return Profile(args.Contains("--early"));
        if (args.Contains("--test")) return Checks.Run(args.Contains("--verify-position"));
        using var mutex = new Mutex(true, @"Local\Muffins.Player", out bool first);
        if (!first)
        {
            for (int i = 0; i < 10; i++)
            {
                if (EventWaitHandle.TryOpenExisting(@"Local\Muffins.Show", out var existing))
                {
                    using (existing) existing.Set();
                    break;
                }
                Thread.Sleep(50);
            }
            return 0;
        }
        using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Muffins.Show");
        var app = new Muffins { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var wait = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) => app.Dispatcher.BeginInvoke(() => app.ShowPanel(false)), null, -1, false);
        app.Startup += (_, _) => app.Start();
        app.Exit += (_, _) => { wait.Unregister(null); app.tray.Dispose(); app.prefs.Save(); };
        return app.Run();
    }
    bool quitting;
    void Quit() { quitting = true; Shutdown(); }
    void Start()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("打开面板", null, (_, _) => { if (player.Track == null) Launch(); else ShowPanel(false); });
        menu.Items.Add("设置", null, (_, _) => ShowPanel(true));
        menu.Items.Add("退出 Muffins", null, (_, _) => Quit());
        menu.Opening += (_, _) => menu.Items[0].Text = player.Track == null ? "打开 Spotify" : "打开面板";
        tray.ContextMenuStrip = menu;
        tray.Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? System.Drawing.SystemIcons.Application;
        tray.Text = "Muffins";
        tray.MouseClick += (_, e) =>
        {
            if (e.Button != Forms.MouseButtons.Left) return;
            if (player.Track == null) menu.Show(Forms.Cursor.Position);
            else ShowPanel(false);
        };
        tray.Visible = true;
        File.WriteAllText(log, $"Tray ready {(DateTime.Now-Process.GetCurrentProcess().StartTime).TotalMilliseconds:0} ms\n");
        SystemEvents.UserPreferenceChanged += (_, _) => Dispatcher.BeginInvoke(() => { if (built) Theme(); });
        SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            generation++;
            if (built) bar.Hide();
            if (!panel.IsVisible) return;
            if (prefs.Floating) Snap();
            else PlaceDockedPanel();
        });
        player.Changed += Reload;
        player.Artwork += () => { if (built) Theme(); };
        player.State += Update;
        player.Wake += () => Dispatcher.BeginInvoke(() => _ = player.Refresh());
        timer.Interval = TimeSpan.FromSeconds(5);
        _ = player.Refresh();
        timer.Tick += (_, _) =>
        {
            _ = player.Refresh();
            if (player.Track == null) return;
            if (bar.IsVisible && !Dock.Available(out _)) { generation++; bar.Hide(); }
            if (clock.ElapsedMilliseconds - last > 2000) _ = Locate();
            Tick();
        };
        timer.Start();
        _ = ReleaseInitializationPages();
    }

    [DllImport("kernel32.dll")]
    static extern bool K32EmptyWorkingSet(nint process);

    bool panelInitialized;
    async Task ReleaseInitializationPages()
    {
        // Only after startup and the first use of the full panel. Never trim on a timer.
        await Task.Delay(5000);
        // A pinned or immediately opened panel can stay active for hours.
        // Defer while the thumb is down, but don't miss the one startup cleanup.
        for (int i = 0; dragging && i < 10; i++) await Task.Delay(500);
        await Dispatcher.InvokeAsync(() =>
        {
            if (!dragging && Environment.WorkingSet > 85L * 1024 * 1024)
                K32EmptyWorkingSet(-1);
        }, DispatcherPriority.ApplicationIdle);
    }
    nint Messages(nint hwnd, int msg, nint wp, nint lp, ref bool handled)
    {
        if (msg == Dock.Restart)
        {
            generation++;
            bar.Hide();
            tray.Visible = false;
            tray.Visible = true;
            Dock.Passive(bar);
            last = -2001;
        }
        if (msg == Dock.ShellChange && (wp == 1 || wp == 2) && lp != hwnd)
        {
            last = -2001;
        }
        return 0;
    }
    async Task Locate()
    {
        if (!built || player.Track == null || locating || prefs.Floating) return;
        locating = true;
        int id = generation;
        var r = await Task.Run(Dock.Read);
        last = clock.ElapsedMilliseconds;
        locating = false;
        if (player.Track == null || id != generation || prefs.Floating || r.IsEmpty || !Dock.Available(out _)) { bar.Hide(); return; }
        PlaceStrip(r);
    }
    void PlaceStrip(Rect r)
    {
        double scale = VisualTreeHelper.GetDpi(bar).DpiScaleY;
        mini.Width = mini.Height = Math.Min(30, r.Height / scale - 4);
        if (!bar.IsVisible)
        {
            Dock.Move(bar, r);
            bar.Show();
        }
        Dock.Move(bar, r);
    }
    void Launch()
    {
        try
        {
            string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Spotify", "Spotify.exe");
            Process.Start(new ProcessStartInfo(File.Exists(exe) ? exe : "spotify:") { UseShellExecute = true });
        }
        catch (Exception e) { MessageBox.Show(e.Message, "Spotify"); }
    }
    void Update()
    {
        if (!built) return;
        bool idle = player.Track == null;
        foreach (UIElement child in main.Children)
            if (child != main.Children[0] && child != syncAdjust && child != open)
                child.Visibility = idle ? Visibility.Collapsed : Visibility.Visible;
        title.Text = player.Track?.Title ?? "等待 Spotify";
        caption.ToolTip = player.Track is { } s ? s.Title + " · " + s.Artist : "点击打开 Muffins";
        artist.Text = player.Track?.Artist ?? "播放一首歌后自动连接";
        open.Visibility = idle ? Visibility.Visible : Visibility.Collapsed;
        syncAdjust.Visibility = !idle && Synced ? Visibility.Visible : Visibility.Collapsed;
        if (!player.CanSeek && dragging) EndSeek(false);
        slider.IsEnabled = player.CanSeek;
        slider.Maximum = Math.Max(1, player.Duration);
        for (int i = 0; i < transport.Count; i++)
        {
            var b = transport[i];
            b.IsEnabled = (i % 3) switch { 0 => player.Previous, 1 => player.Toggle, _ => player.Next };
            b.Opacity = b.IsEnabled ? 1 : .35;
            if (i % 3 == 1) b.Content = player.Playing ? "\uE769" : "\uE768";
        }
        if (Synced != lastSynced) { lastSynced = Synced; RenderLyrics(); }
        if (lastPlaying != player.Playing) { lastPlaying = player.Playing; active = -2; }
        Tick();
    }
    bool lastPlaying, lastSynced;
    void Reload()
    {
        if (!built && player.Track == null) return;
        if (player.Track is { } track && track.SameRecording(lyricSong) &&
            (track.Seconds == 0 || (lyricSong!.Seconds > 0 && Math.Abs(track.Seconds - lyricSong.Seconds) <= 2)))
            return;
        Build();
        pending = null;
        seekId++;
        EndSeek(false);
        generation++;
        bool idle = player.Track == null;
        timer.Interval = idle ? TimeSpan.FromSeconds(5) : TimeSpan.FromMilliseconds(200);
        if (idle)
        {
            bar.Hide();
            if (!config) panel.Hide();
            barPan.BeginAnimation(TranslateTransform.XProperty, null);
            pan.BeginAnimation(TranslateTransform.XProperty, null);
            current.Text = upcoming.Text = "";
        }
        else if (prefs.Floating && !panel.IsVisible) ShowPanel(false);
        else if (!prefs.Floating) _ = Locate();
        LoadLyrics();
    }
    async void LoadLyrics(bool refresh = false)
    {
        lookup?.Cancel();
        lookup?.Dispose();
        var song = player.Track;
        lookup = song == null ? null : new();
        bool keepVisibleLyrics = song?.SameRecording(lyricSong) == true &&
            (lyrics.Lines.Length > 0 || refresh && !lyrics.CanRetry && lyrics.Plain.Length > 0);
        lookupStatus.Visibility = Visibility.Collapsed;
        lyricSong = song;
        if (!keepVisibleLyrics)
        {
            lyrics = Lyrics.Parse(song == null ? "" : "正在读取歌词…");
            RenderLyrics();
        }
        if (song == null || lookup == null) return;
        var token = lookup.Token;
        try
        {
            var result = await Lyrics.Load(song, prefs.Online, token, refresh: refresh, progress: message =>
            {
                if (token.IsCancellationRequested) return;
                if (keepVisibleLyrics)
                {
                    lookupStatus.Text = message;
                    lookupStatus.Visibility = Visibility.Visible;
                }
                else
                {
                    lyrics = Lyrics.Parse(message);
                    RenderLyrics();
                }
            });
            if (token.IsCancellationRequested) return;
            lyrics = result;
        }
        catch (Exception e)
        {
            if (token.IsCancellationRequested) return;
            Trace.WriteLine(e);
            if (!keepVisibleLyrics) lyrics = Lyrics.Unavailable("歌词读取失败");
        }
        lookupStatus.Visibility = Visibility.Collapsed;
        RenderLyrics();
        if (refresh && lyrics.RetainedCache)
        {
            lookupStatus.Text = "未获取新版本，已保留原歌词";
            lookupStatus.Visibility = Visibility.Visible;
            await Task.Delay(3000);
            if (!token.IsCancellationRequested) lookupStatus.Visibility = Visibility.Collapsed;
        }
    }
    int Offset => player.Track is { } s
        ? prefs.Offsets.GetValueOrDefault(s.LocalLyricsKey, prefs.Offsets.GetValueOrDefault(s.Key)) : 0;
    void Shift(int delta)
    {
        if (player.Track is not { } s) return;
        prefs.Offsets[s.LocalLyricsKey] = Offset + delta;
        prefs.Save();
        active = -2;
        Tick();
    }
    bool Synced => lyrics.Lines.Length > 0 && player.Duration > 0;
    void RenderLyrics()
    {
        lines.Children.Clear();
        active = -2;
        if (!panel.IsVisible || config || compact) { Tick(); return; }
        bool retry = lyrics.CanRetry && player.Track != null;
        refreshLyrics.Visibility = lyricStatus.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
        lyricStatus.Text = retry ? lyrics.Plain : "";
        scroll.Visibility = retry ? Visibility.Collapsed : Visibility.Visible;
        syncAdjust.Visibility = player.Track != null && Synced ? Visibility.Visible : Visibility.Collapsed;
        scroll.ScrollToTop();
        if (retry)
        {
            Tick();
            return;
        }
        if (!Synced)
        {
            lines.Margin = new(0, 6, 0, 6);
            lines.Children.Add(new TextBlock { Text = lyrics.Plain, TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center, FontSize = prefs.Font, Foreground = muted });
        }
        else
        {
            lines.Margin = new(0);
            // Reuse three rows even for very long LRC files.
            for (int i = -1; i <= 1; i++)
            {
                var row = new TextBlock {
                    VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center,
                    TextWrapping = i == 0 ? TextWrapping.Wrap : TextWrapping.NoWrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    FontSize = i == 0 ? prefs.Font : prefs.Font * .79,
                    FontWeight = i == 0 ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = i == 0 ? ink : muted, Tag = i
                };
                row.MouseLeftButtonUp += (_, _) =>
                {
                    int at = active + (int)row.Tag;
                    if (player.CanSeek && at >= 0 && at < lyrics.Lines.Length)
                        CommitSeek(Math.Clamp((lyrics.Lines[at].Ms - Offset)/1000d, 0, player.Duration));
                };
                lines.Children.Add(new Border { Height = i == 0 ? 77 : 43, Child = row, ClipToBounds = true });
            }
        }
        Tick();
    }
    void Tick()
    {
        double pos = DisplayPosition();
        double ms = pos * 1000 + Offset;
        int index = Synced ? Array.FindLastIndex(lyrics.Lines, l => l.Ms <= ms) : -1;
        string At(int i) => i >= 0 && i < lyrics.Lines.Length ? lyrics.Lines[i].Text.Replace('\n',' ') : "";
        string value = At(index);
        if (string.IsNullOrWhiteSpace(value)) value = title.Text;
        if (panel.IsVisible && !config && !compact)
        {
            if (!dragging) slider.Value = pos;
            static string Stamp(double s) => $"{(int)s / 60}:{(int)s % 60:00}";
            elapsed.Text = player.Duration > 0 ? Stamp(slider.Value) : "–:––";
            total.Text = player.Duration > 0 ? Stamp(player.Duration) : "–:––";
        }
        if (index == active && caption.Text == value && !dragging) return;
        bool changed = index != active;
        active = index;
        double start = index >= 0 ? lyrics.Lines[index].Ms : ms;
        double end = index + 1 < lyrics.Lines.Length ? lyrics.Lines[index+1].Ms : player.Duration*1000;
        double span = index < 0 ? 0 : (end-start)/1000;
        Follow(caption, barPan, value, Math.Max(0,strip.ActualWidth - 57), (ms-start)/1000, span);
        if (!panel.IsVisible || config) return;
        if (compact)
        {
            current.FontSize = prefs.Font;
            upcoming.FontSize = Math.Min(18,prefs.Font * .79);
            upcoming.Text = Synced ? At(index + 1) : artist.Text;
            Follow(current, pan, value, panel.Width-44, (ms-start)/1000, span);
            return;
        }
        offset.Text = $"{Offset / 1000d:+0.0;-0.0;0.0} 秒";
        if (!changed || !Synced || lines.Children.Count != 3) return;
        for (int i = 0; i < 3; i++)
        {
            var block = (TextBlock)((Border)lines.Children[i]).Child;
            block.Text = At(index + i - 1);
            var shift = new TranslateTransform();
            block.RenderTransform = shift;
            if (!dragging && Motion && pending == null)
                shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(9,0,TimeSpan.FromMilliseconds(200)));
        }
    }
}
