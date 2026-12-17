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
    int active = -2;
    long last;
    bool locating;
    int generation;
    [STAThread]
    static int Main(string[] args)
    {
        // Both surfaces are small and update at most five times per second.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        if (args.Contains("--test")) return Checks.Run();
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
    void Start()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("打开面板", null, (_, _) => ShowPanel(false));
        menu.Items.Add("设置", null, (_, _) => ShowPanel(true));
        menu.Items.Add("退出 Muffins", null, (_, _) => Shutdown());
        tray.ContextMenuStrip = menu;
        tray.Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? System.Drawing.SystemIcons.Application;
        tray.Text = "Muffins";
        tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) ShowPanel(false); };
        tray.Visible = true;
        File.WriteAllText(log, $"Tray ready {(DateTime.Now-Process.GetCurrentProcess().StartTime).TotalMilliseconds:0} ms\n");
        Build();
        HwndSource.FromHwnd(Dock.Handle(bar))!.AddHook(Messages);
        SystemEvents.UserPreferenceChanged += (_, _) => Dispatcher.BeginInvoke(Theme);
        SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            generation++; bar.Hide(); if (panel.IsVisible && prefs.Floating) Snap();
        });
        player.Changed += Reload;
        player.Artwork += Theme;
        player.State += Update;
        Reload();
        Update();
        if (prefs.Floating) ShowPanel(false);
        _ = Locate();
        _ = player.Refresh();
        timer.Tick += (_, _) =>
        {
            _ = player.Refresh();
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
        if (dragging || panel.IsMouseOver || panel.IsActive) return;
        await Dispatcher.InvokeAsync(() =>
        {
            if (!dragging && !panel.IsActive && !panel.IsMouseOver && Environment.WorkingSet > 85L * 1024 * 1024)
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
        if (locating || prefs.Floating) return;
        locating = true;
        int id = generation;
        var r = await Task.Run(Dock.Read);
        last = clock.ElapsedMilliseconds;
        locating = false;
        if (id != generation || prefs.Floating || r.IsEmpty || !Dock.Available(out _)) { bar.Hide(); return; }
        if (!bar.IsVisible) bar.Show();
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
        bool idle = player.Track == null;
        title.Text = player.Track?.Title ?? "等待 Spotify";
        caption.ToolTip = player.Track is { } s ? s.Title + " · " + s.Artist : "点击打开 Muffins";
        artist.Text = player.Track?.Artist ?? "播放一首歌后自动连接";
        open.Visibility = idle ? Visibility.Visible : Visibility.Collapsed;
        slider.IsEnabled = player.CanSeek;
        slider.Maximum = Math.Max(1, player.Duration);
        for (int i = 0; i < transport.Count; i++)
        {
            var b = transport[i];
            b.IsEnabled = (i % 3) switch { 0 => player.Previous, 1 => player.Toggle, _ => player.Next };
            b.Opacity = b.IsEnabled ? 1 : .35;
            if (i % 3 == 1) b.Content = player.Playing ? "\uE769" : "\uE768";
        }
        Tick();
    }
    async void Reload()
    {
        dragging = false;
        lookup?.Cancel();
        lookup?.Dispose();
        lookup = new();
        var token = lookup.Token;
        lyrics = Lyrics.Parse(player.Track == null ? "" : "正在读取歌词…");
        RenderLyrics();
        if (player.Track is not { } song) return;
        try
        {
            var result = await Lyrics.Load(song, prefs.Online, token);
            if (token.IsCancellationRequested) return;
            lyrics = result;
        }
        catch (Exception e)
        {
            if (token.IsCancellationRequested) return;
            Trace.WriteLine(e);
            lyrics = Lyrics.Parse("歌词读取失败，可在设置中重试");
        }
        RenderLyrics();
    }
    int Offset => player.Track is { } s ? prefs.Offsets.GetValueOrDefault(s.Key) : 0;
    void Shift(int delta)
    {
        if (player.Track is not { } s) return;
        prefs.Offsets[s.Key] = Offset + delta;
        prefs.Save();
        active = -2;
        Tick();
    }
    bool Synced => lyrics.Lines.Length > 0 && player.Duration > 0;
    void RenderLyrics()
    {
        lines.Children.Clear();
        active = -2;
        if (!panel.IsVisible || config) return;
        scroll.ScrollToTop();
        adjust.Visibility = Synced ? Visibility.Visible : Visibility.Collapsed;
        lines.Margin = new Thickness(0, Synced ? 65 : 6, 0, Synced ? 65 : 6);
        foreach (string line in Synced ? lyrics.Lines.Select(l => l.Text) : new[] { lyrics.Plain })
            lines.Children.Add(new TextBlock
            {
                Text = line,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                FontSize = prefs.Font,
                Foreground = muted,
                Margin = new(0, 4, 0, 4)
            });
    }
    void Tick()
    {
        double pos = player.Position;
        int index = -1;
        if (Synced && (prefs.ShowLine || panel.IsVisible))
        {
            double time = pos * 1000 + Offset;
            index = Array.FindLastIndex(lyrics.Lines, l => l.Ms <= time);
        }
        string? line = index >= 0 ? lyrics.Lines[index].Text : null;
        caption.Text = prefs.ShowLine && !string.IsNullOrWhiteSpace(line) ? line.Replace('\n', ' ') : title.Text;
        progress.Width = player.Duration > 0 ? Math.Max(0, strip.ActualWidth - 12) * pos / player.Duration : 0;
        if (!panel.IsVisible || config) return;
        if (!dragging) slider.Value = pos;
        static string Stamp(double s) => $"{(int)s / 60}:{(int)s % 60:00}";
        elapsed.Text = player.Duration > 0 ? Stamp(slider.Value) : "–:––";
        total.Text = player.Duration > 0 ? Stamp(player.Duration) : "–:––";
        if (index == active) return;
        offset.Text = $"{Offset / 1000d:+0.0;-0.0;0.0} 秒";
        active = index;
        for (int i = 0; i < lines.Children.Count; i++)
        {
            var block = (TextBlock)lines.Children[i];
            block.Foreground = i == index ? accent : muted;
            block.FontWeight = i == index ? FontWeights.Bold : FontWeights.Normal;
            if (i != index) continue;
            scroll.UpdateLayout();
            var y = block.TranslatePoint(new Point(), scroll).Y;
            scroll.ScrollToVerticalOffset(scroll.VerticalOffset + y + (block.ActualHeight - scroll.ViewportHeight) / 2);
            block.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(.6, 1, TimeSpan.FromMilliseconds(180)));
        }
        if (index < 0) scroll.ScrollToTop();
    }
}
