partial class Muffins
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    readonly ResourceDictionary styles = new() { Source = new Uri("/Muffins;component/Styles.xaml", UriKind.Relative) };
    void StyleRange(Slider range)
    {
        range.Template = (ControlTemplate)styles["Range"];
        range.Foreground = accent;
    }
    void BuildSettings()
    {
        settings.Margin = new(0, 12, 0, 0);
        void Option(string name, bool value, Action<bool> apply)
        {
            var check = new CheckBox { Content = name, IsChecked = value, Foreground = ink, FontSize = 14, Margin = new(1, 6, 0, 6) };
            check.Template = (ControlTemplate)styles["Switch"];
            check.Background = accent;
            check.BorderBrush = surface;
            check.Click += (_, _) =>
            {
                try { apply(check.IsChecked == true); prefs.Save(); }
                catch (Exception e) { check.IsChecked = !check.IsChecked; MessageBox.Show(e.Message, "Muffins"); }
            };
            settings.Children.Add(check);
        }
        Option("减少动态效果", prefs.ReduceMotion, v => { prefs.ReduceMotion = v; active = -2; Tick(); });
        Option("从封面取色", prefs.Tint, v => { prefs.Tint = v; Theme(); });
        Option("联网查询歌词 · LRCLIB", prefs.Online, v => { prefs.Online = v; Reload(); });
        Option("登录 Windows 时启动", Registry.CurrentUser.OpenSubKey(RunKey)?.GetValue("Muffins") != null, v =>
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (v) key.SetValue("Muffins", $"\"{Environment.ProcessPath}\"");
            else key.DeleteValue("Muffins", false);
        });
        void Range(string name, double min, double max, double value, Action<int> apply)
        {
            var label = new TextBlock { Foreground = muted, Margin = new(0, 9, 0, 4) };
            var range = new Slider { Minimum = min, Maximum = max, Value = value, IsSnapToTickEnabled = true };
            StyleRange(range);
            label.Text = name + "  " + Math.Round(value);
            range.ValueChanged += (_, _) =>
            {
                label.Text = name + "  " + (int)range.Value;
                apply((int)range.Value);
                prefs.Save();
            };
            Add(settings, label, range);
        }
        Range("背景不透明度 (%)", 50, 100, prefs.Opacity * 100, v => { prefs.Opacity = v / 100d; Theme(); });
        Range("歌词字号", 12, 28, prefs.Font, v => { prefs.Font = v; RenderLyrics(); });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 13, 0, 0) };
        Add(actions, Btn("导入本曲 LRC", "导入歌词", Import, false, 112),
            Btn("重新读取", "重新读取歌词", () => { Reload(); ShowPanel(false); }, false, 90),
            Btn("返回", "返回播放", () => ShowPanel(false), false, 76));
        Add(settings, actions, new TextBlock { Text = "联网时会向 LRCLIB 发送歌名、歌手、专辑和可用时长。", Foreground = muted, TextWrapping = TextWrapping.Wrap, Margin = new(0, 10, 0, 0) });
    }
    void Import()
    {
        if (player.Track is not { } song) { MessageBox.Show(panel, "请先在 Spotify 中播放歌曲。", "Muffins"); return; }
        dialog = true;
        try
        {
            var picker = new OpenFileDialog { Filter = "LRC 歌词|*.lrc" };
            if (picker.ShowDialog(panel) != true) return;
            var data = File.ReadAllText(picker.FileName);
            if (string.IsNullOrWhiteSpace(data)) throw new InvalidDataException("歌词文件为空");
            File.WriteAllText(Lyrics.Local(song), data);
            Reload();
            ShowPanel(false);
        }
        catch (Exception e) { MessageBox.Show(panel, e.Message, "Muffins"); }
        finally { dialog = false; }
    }
    void UpdateMode()
    {
        panel.Topmost = !prefs.Floating || prefs.Pinned;
        pin.Visibility = prefs.Floating ? Visibility.Visible : Visibility.Collapsed;
        pin.Foreground = prefs.Pinned ? accent : muted;
        pop.Content = prefs.Floating ? "回任务栏" : "弹出浮窗";
    }
    void ToggleMode()
    {
        prefs.Floating = !prefs.Floating;
        UpdateMode();
        prefs.Save();
        if (prefs.Floating) { bar.Hide(); ShowPanel(false); }
        else { panel.Hide(); _ = Locate(); }
    }
    void Snap()
    {
        var a = Forms.Screen.FromHandle(Dock.Handle(panel)).WorkingArea;
        var r = SnapToArea(Dock.Bounds(panel), a, VisualTreeHelper.GetDpi(panel).DpiScaleX);
        Dock.Move(panel, r);
        if (profiling) return;
        prefs.X = (int)r.X;
        prefs.Y = (int)r.Y;
        prefs.Save();
    }
    internal static Rect SnapToArea(Rect r, System.Drawing.Rectangle a, double scale)
    {
        double edge = 12 * scale;
        if (Math.Abs(r.Left - a.Left) < edge) r.X = a.Left;
        if (Math.Abs(r.Right - a.Right) < edge) r.X = a.Right - r.Width;
        if (Math.Abs(r.Top - a.Top) < edge) r.Y = a.Top;
        if (Math.Abs(r.Bottom - a.Bottom) < edge) r.Y = a.Bottom - r.Height;
        r.X = Math.Clamp(r.X, a.Left, Math.Max(a.Left, a.Right - r.Width));
        r.Y = Math.Clamp(r.Y, a.Top, Math.Max(a.Top, a.Bottom - r.Height));
        return r;
    }
    void ShowPanel(bool options, bool peek = false)
    {
        Build();
        hover.Stop(); leave.Stop();
        preview = peek;
        ResizePanel(false);
        config = options;
        if (config && settings.Children.Count == 0) BuildSettings();
        settings.Visibility = options ? Visibility.Visible : Visibility.Collapsed;
        main.Visibility = options ? Visibility.Collapsed : Visibility.Visible;
        bool restore = !panel.IsVisible || !prefs.Floating;
        if (!panel.IsVisible) panel.Show();
        if (!options && lines.Children.Count == 0) RenderLyrics();
        if (restore)
        {
            var a = Forms.Screen.PrimaryScreen!.WorkingArea;
            var r = Dock.Bounds(panel);
            var right = bar.IsVisible ? Dock.Bounds(bar).Right : a.Right - 16;
            r.X = Math.Max(a.Left, right - r.Width);
            r.Y = Math.Max(a.Top, a.Bottom - r.Height - 12);
            if (prefs.Floating && prefs.X is int x && prefs.Y is int y) { r.X = x; r.Y = y; }
            Dock.Move(panel, r);
            if (prefs.Floating) Snap();
        }
        if (!peek) { panel.Activate(); panel.Focus(); }
        if (Motion)
        {
            var glide = new TranslateTransform();
            body.RenderTransform = glide;
            glide.BeginAnimation(TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(10,0,TimeSpan.FromMilliseconds(185))
                { EasingFunction = new System.Windows.Media.Animation.QuadraticEase() });
        }
        active = -2;
        Tick();
    }
}
