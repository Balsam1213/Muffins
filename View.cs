using System.Windows.Media.Imaging;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Animation;

partial class Muffins
{
    static SolidColorBrush Brush(string hex) => new((Color)ColorConverter.ConvertFromString(hex));
    readonly SolidColorBrush ink = Brush("#FFFFFF"), muted = Brush("#BAC2CE"), accent = Brush("#8DE8BF"), surface = Brush("#192123");
    readonly Window bar = WindowFor(304, 48), panel = WindowFor(356, 452);
    readonly TextBlock title = new(), artist = new(), caption = new(), elapsed = new(), total = new(), offset = new();
    readonly Border card = new() { CornerRadius = new(21), Padding = new(20, 14, 20, 16) }, strip = new() { CornerRadius = new(9) };
    readonly Border cover = new(), mini = new(), progress = new() { Height = 2, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom };
    readonly StackPanel lines = new(), settings = new(), main = new(), adjust = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
    readonly ScrollViewer scroll = new() { Height = 163, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };
    readonly Slider slider = new() { Minimum = 0, Maximum = 1, IsMoveToPointEnabled = true, Height = 22 };
    readonly List<Button> transport = new();
    Button pin = null!, pop = null!, open = null!;
    bool dragging, config, dialog;
    static Window WindowFor(double w, double h) => new()
    {
        Width = w,
        Height = h,
        WindowStyle = WindowStyle.None,
        ResizeMode = ResizeMode.NoResize,
        AllowsTransparency = true,
        Background = Brushes.Transparent,
        ShowInTaskbar = false,
        Topmost = true,
        FontFamily = new("Segoe UI Variable Text, Microsoft YaHei UI"),
        UseLayoutRounding = true
    };
    static void Add(Panel p, params UIElement[] items) { foreach (var item in items) p.Children.Add(item); }
    Button Btn(string text, string hint, Action action, bool glyph = true, double w = 32)
    {
        var b = new Button
        {
            Content = text,
            ToolTip = hint,
            Width = w,
            Height = 32,
            Foreground = ink,
            FontSize = glyph ? 15 : 13,
            FontFamily = glyph ? new FontFamily("Segoe Fluent Icons") : panel.FontFamily,
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent
        };
        System.Windows.Automation.AutomationProperties.SetName(b, hint);
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(content);
        b.Template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        b.MouseEnter += (_, _) => b.Background = Brush("#20888888");
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        b.Click += (_, _) => action();
        return b;
    }
    StackPanel Controls(bool small)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        foreach (var (key, glyph, hint) in new[] { ("previous", "\uE892", "上一首"), ("play", "\uE768", "播放或暂停"), ("next", "\uE893", "下一首") })
        {
            var b = Btn(glyph, hint, () => player.Control(key), true, small ? 30 : 54);
            if (key == "play") { b.Foreground = accent; b.FontSize = small ? 19 : 24; }
            transport.Add(b);
            p.Children.Add(b);
        }
        return p;
    }
    void Build()
    {
        bar.Title = "Muffins · 任务栏";
        panel.Title = "Muffins";
        bar.ShowActivated = false;
        Dock.Passive(bar);
        bar.Content = strip;
        var grid = new Grid { Margin = new(6, 0, 4, 0) };
        strip.Child = grid;
        var row = new DockPanel();
        var controls = Controls(true);
        DockPanel.SetDock(controls, System.Windows.Controls.Dock.Right);
        mini.Width = mini.Height = 30;
        mini.CornerRadius = new(6);
        caption.FontWeight = FontWeights.SemiBold;
        caption.FontSize = 13;
        caption.Margin = new(9, 0, 6, 0);
        caption.VerticalAlignment = VerticalAlignment.Center;
        caption.TextTrimming = TextTrimming.CharacterEllipsis;
        var target = new DockPanel { Cursor = Cursors.Hand, Background = Brushes.Transparent };
        target.MouseLeftButtonUp += (_, _) => ShowPanel(false);
        Add(target, mini, caption);
        Add(row, controls, target);
        progress.Background = accent;
        Add(grid, row, progress);
        panel.Content = card;
        panel.Deactivated += (_, _) => { if (!prefs.Floating && !dialog) panel.Hide(); };
        panel.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { if (config) ShowPanel(false); else panel.Hide(); } };
        var body = new StackPanel();
        card.Child = body;
        var head = new DockPanel { Background = Brushes.Transparent };
        head.MouseLeftButtonDown += (_, e) =>
        {
            if (!prefs.Floating || e.Handled) return;
            panel.DragMove();
            Snap();
        };
        var brand = new TextBlock { Text = "Muffins", FontSize = 15, FontWeight = FontWeights.Bold, Foreground = accent, VerticalAlignment = VerticalAlignment.Center };
        pin = Btn("\uE718", "切换置顶", () => { prefs.Pinned = !prefs.Pinned; UpdateMode(); prefs.Save(); });
        pop = Btn("弹出浮窗", "切换窗口模式", ToggleMode, false, 78);
        var tools = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(tools, System.Windows.Controls.Dock.Right);
        Add(tools, pop, pin, Btn("\uE713", "设置 / 返回", () => ShowPanel(!config)), Btn("\uE711", "收起", () => panel.Hide()));
        Add(head, tools, brand);
        Add(body, head, main, settings);
        var track = new DockPanel { Margin = new(0, 16, 0, 13) };
        cover.Width = cover.Height = 66;
        cover.CornerRadius = new(12);
        cover.Margin = new(0, 0, 15, 0);
        title.FontSize = 19;
        title.FontWeight = FontWeights.SemiBold;
        artist.Foreground = muted;
        artist.FontSize = 13;
        artist.Margin = new(0, 4, 0, 0);
        title.TextTrimming = artist.TextTrimming = TextTrimming.CharacterEllipsis;
        var details = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        Add(details, title, artist);
        Add(track, cover, details);
        scroll.Content = lines;
        open = Btn("打开 Spotify", "打开 Spotify", Launch, false, 144);
        open.Foreground = accent;
        offset.VerticalAlignment = VerticalAlignment.Center;
        offset.Foreground = muted;
        offset.TextAlignment = TextAlignment.Center;
        offset.Width = 94;
        Add(adjust, Btn("−", "歌词延后 0.2 秒", () => Shift(-200), false), offset, Btn("+", "歌词提前 0.2 秒", () => Shift(200), false));
        elapsed.Foreground = total.Foreground = muted;
        total.HorizontalAlignment = HorizontalAlignment.Right;
        var times = new Grid();
        Add(times, elapsed, total);
        slider.PreviewMouseLeftButtonDown += (_, _) => dragging = true;
        slider.AddHandler(UIElement.MouseLeftButtonUpEvent, new MouseButtonEventHandler((_, _) =>
        {
            if (dragging) player.Control("seek", slider.Value);
            dragging = false;
        }), true);
        slider.LostMouseCapture += (_, _) => panel.Dispatcher.BeginInvoke(() =>
        {
            if (dragging && Mouse.LeftButton == MouseButtonState.Released) player.Control("seek", slider.Value);
            dragging = false;
        });
        slider.PreviewKeyUp += (_, _) => player.Control("seek", slider.Value);
        Add(main, track, scroll, open, adjust, slider, times, Controls(false));
        panel.IsVisibleChanged += (_, _) =>
        {
            if (panel.IsVisible) return;
            lines.Children.Clear();
            if (!panelInitialized)
            {
                panelInitialized = true;
                _ = ReleaseInitializationPages();
            }
        };
        Theme();
        UpdateMode();
    }
    void Theme()
    {
        bool light = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 1) is 1;
        var c = light ? Color.FromRgb(13, 111, 83) : Color.FromRgb(126, 235, 190);
        if (prefs.Tint && player.Cover is { } image)
        {
            var bmp = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
            var pixels = new byte[bmp.PixelWidth * bmp.PixelHeight * 4];
            bmp.CopyPixels(pixels, bmp.PixelWidth * 4, 0);
            double r = 0, g = 0, b = 0, weight = 0;
            for (int i = 0; i < pixels.Length; i += 28)
            {
                var col = System.Drawing.Color.FromArgb(pixels[i + 2], pixels[i + 1], pixels[i]);
                double w = Math.Pow(col.GetSaturation(), 2);
                r += w * col.R; g += w * col.G; b += w * col.B; weight += w;
            }
            if (weight > 1)
            {
                byte Channel(double x) => (byte)(light ? x / weight * .49 : 127 + x / weight * .5);
                c = Color.FromRgb(Channel(r), Channel(g), Channel(b));
            }
        }
        accent.Color = c;
        ink.Color = light ? Color.FromRgb(26, 30, 34) : Colors.White;
        muted.Color = light ? Color.FromRgb(78, 85, 92) : Color.FromRgb(182, 189, 196);
        byte Shade(byte x) => (byte)(light ? 232 + x * .13 : 16 + x * .08);
        surface.Color = Color.FromRgb(Shade(c.R), Shade(c.G), Shade(c.B));
        card.Background = strip.Background = surface;
        bar.Foreground = panel.Foreground = ink;
        mini.Background = cover.Background = player.Cover == null ? accent : new ImageBrush(player.Cover) { Stretch = Stretch.UniformToFill };
        mini.Child = cover.Child = null;
        if (player.Cover == null)
            foreach (var box in new[] { mini, cover })
                box.Child = new TextBlock { Text = "♫", FontSize = box.Width * .55, Foreground = surface, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        panel.Opacity = bar.Opacity = Math.Clamp(prefs.Opacity, .5, 1);
    }
}
