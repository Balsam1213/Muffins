using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;

partial class Muffins
{
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(nint window, int key, ref int value, int size);
    [DllImport("dwmapi.dll")]
    static extern int DwmExtendFrameIntoClientArea(nint window, ref Margins margins);
    [StructLayout(LayoutKind.Sequential)]
    struct Margins { public int Left, Right, Top, Bottom; }

    bool compact, preview, acrylic, moving;
    bool Motion => !prefs.ReduceMotion && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
    readonly StackPanel couplet = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock current = new() { FontWeight = FontWeights.SemiBold }, upcoming = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    readonly DispatcherTimer hover = new() { Interval = TimeSpan.FromMilliseconds(300) };
    readonly DispatcherTimer leave = new() { Interval = TimeSpan.FromMilliseconds(450) };
    readonly TranslateTransform pan = new(), barPan = new();

    void Glass(bool light)
    {
        bool contrast = SystemParameters.HighContrast;
        bool translucent = !contrast && Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 1) is 1;
        var hwnd = new WindowInteropHelper(panel).Handle;
        if (hwnd != 0)
        {
            // Windows 11 transient backdrop on a non-layered HWND.
            int dark = light ? 0 : 1, corner = 2, backdrop = translucent ? 3 : 1;
            var margins = new Margins { Left = -1 };
            DwmSetWindowAttribute(hwnd, 20, ref dark, 4);
            DwmSetWindowAttribute(hwnd, 33, ref corner, 4);
            acrylic = DwmExtendFrameIntoClientArea(hwnd, ref margins) == 0 &&
                DwmSetWindowAttribute(hwnd, 38, ref backdrop, 4) == 0 && translucent;
            HwndSource.FromHwnd(hwnd)!.CompositionTarget.BackgroundColor = acrylic ? Colors.Transparent : surface.Color;
        }
        if (contrast)
        {
            ink.Color = muted.Color = SystemColors.WindowTextColor;
            surface.Color = SystemColors.WindowColor;
            accent.Color = SystemColors.HotTrackColor;
        }
        double alpha = Math.Clamp(prefs.Opacity, .5, 1);
        Brush Fill(double opacity) => new SolidColorBrush(surface.Color) { Opacity = opacity };
        card.Background = Fill(acrylic ? alpha : 1);
        strip.Background = Fill(translucent ? alpha : 1);
        card.BorderThickness = strip.BorderThickness = new(1);
        card.BorderBrush = strip.BorderBrush = contrast ? ink :
            new LinearGradientBrush(new GradientStopCollection {
                new( Color.FromArgb(188,255,255,255), 0), new(Color.FromArgb(30,255,255,255), .42),
                new(Color.FromArgb(94,170,201,244), .8), new(Color.FromArgb(170,255,255,255), 1)
            }, 57);
        slider.Foreground = accent;
    }

    void SetupGlass()
    {
        panel.AllowsTransparency = false;
        panel.SourceInitialized += (_, _) => Theme();
        card.CornerRadius = new(8);
        current.Foreground = ink;
        upcoming.Foreground = muted;
        upcoming.Margin = new(0, 4, 0, 0);
        current.RenderTransform = pan;
        caption.RenderTransform = barPan;
        var clip = new Grid { ClipToBounds = true };
        var wide = new Canvas { Height = 38 };
        wide.Children.Add(current);
        clip.Children.Add(wide);
        Add(couplet, clip, upcoming);
        couplet.Cursor = Cursors.SizeAll;
        couplet.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) { ShowPanel(false); return; }
            moving = true;
            hover.Stop();
            try { panel.DragMove(); Snap(); }
            finally { moving = false; }
        };
        hover.Tick += (_, _) =>
        {
            hover.Stop();
            if (compact && panel.IsMouseOver && !moving) ShowPanel(false, true);
        };
        leave.Tick += (_, _) =>
        {
            leave.Stop();
            if (preview && !panel.IsMouseOver && !dragging) CollapseLyrics();
        };
        bar.IsVisibleChanged += (_, _) =>
        {
            if (bar.IsVisible) { active = -2; Tick(); }
            else barPan.BeginAnimation(TranslateTransform.XProperty, null);
        };
        panel.MouseEnter += (_, _) => { leave.Stop(); if (compact) hover.Start(); };
        panel.MouseLeave += (_, _) => { hover.Stop(); if (preview) leave.Start(); };
        panel.PreviewMouseDown += (_, _) => preview = false;
        panel.Deactivated += (_, _) =>
        {
            if (dialog || moving || !panel.IsVisible) return;
            if (!prefs.Floating) panel.Hide();
            else if (prefs.Pinned && player.Track != null) CollapseLyrics();
        };
    }

    void ResizePanel(bool small)
    {
        if (small == compact) return;
        var area = Forms.Screen.FromHandle(Dock.Handle(panel)).WorkingArea;
        var r = Dock.Bounds(panel);
        double scale = VisualTreeHelper.GetDpi(panel).DpiScaleY;
        bool bottom = Math.Abs(r.Bottom - area.Bottom) <= 12 * scale;
        if (!small) pan.BeginAnimation(TranslateTransform.XProperty, null);
        compact = small;
        card.Child = small ? couplet : body;
        panel.Height = small ? 100 : 452;
        double height = Math.Round(panel.Height * scale);
        r.Y = bottom ? area.Bottom - height : Math.Clamp(r.Y, area.Top, Math.Max(area.Top,area.Bottom-height));
        r.Height = height;
        Dock.Move(panel, r);
        if (Motion) card.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(.55, 1, TimeSpan.FromMilliseconds(180)));
    }
    void CollapseLyrics()
    {
        if (!prefs.Floating || !panel.IsVisible || player.Track == null) return;
        config = preview = false;
        ResizePanel(true);
        lines.Children.Clear();
        active = -2;
        Tick();
    }
    void Fold()
    {
        if (prefs.Floating && player.Track != null) CollapseLyrics();
        else panel.Hide();
    }

    void Follow(TextBlock block, TranslateTransform transform, string value, double width, double seconds, double span)
    {
        if (block.Text != value) block.Text = value;
        block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double distance = Math.Max(0, block.DesiredSize.Width - width);
        double travel = Math.Max(.3, span - 1.25);
        double fraction = Math.Clamp((seconds - .65) / travel, 0, 1);
        transform.BeginAnimation(TranslateTransform.XProperty, null);
        transform.X = Motion ? -distance * fraction : 0;
        if (!block.IsVisible || !Motion || distance == 0 || fraction >= 1 || dragging || !player.Playing || span <= 0) return;
        var move = new DoubleAnimation(transform.X, -distance, TimeSpan.FromSeconds(travel * (1 - fraction)))
        { BeginTime = TimeSpan.FromSeconds(Math.Max(0,.65-seconds)) };
        transform.BeginAnimation(TranslateTransform.XProperty, move);
    }
}
