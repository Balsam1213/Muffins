using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;

partial class Muffins
{
    [DllImport("user32.dll")]
    static extern bool SetWindowCompositionAttribute(nint window, ref AttributeData data);
    [DllImport("user32.dll")]
    static extern int SetWindowRgn(nint window, nint region, bool redraw);
    [DllImport("gdi32.dll")]
    static extern nint CreateRoundRectRgn(int left, int top, int right, int bottom, int widthEllipse, int heightEllipse);
    [DllImport("gdi32.dll")]
    static extern bool DeleteObject(nint obj);
    [StructLayout(LayoutKind.Sequential)]
    struct AttributeData { public int Attribute; public nint Data; public nuint Size; }
    [StructLayout(LayoutKind.Sequential)]
    struct AccentPolicy { public int State, Flags; public uint Tint; public int Animation; }
    static bool SetBlur(nint hwnd, bool enabled)
    {
        // WCA_ACCENT_POLICY with ACCENT_ENABLE_BLURBEHIND. Keep WPF alpha
        // independent so an unavailable compositor effect still allows transparency.
        var policy = new AccentPolicy { State = enabled ? 3 : 0 };
        int size = Marshal.SizeOf<AccentPolicy>();
        var data = new AttributeData { Attribute = 19, Data = Marshal.AllocHGlobal(size), Size = (nuint)size };
        try
        {
            Marshal.StructureToPtr(policy, data.Data, false);
            return SetWindowCompositionAttribute(hwnd, ref data) && enabled;
        }
        catch (EntryPointNotFoundException) { return false; }
        finally { Marshal.FreeHGlobal(data.Data); }
    }

    bool compact, preview, acrylic, moving;
    bool Motion => !prefs.ReduceMotion && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
    readonly StackPanel couplet = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock current = new() { FontWeight = FontWeights.SemiBold }, upcoming = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    readonly DispatcherTimer hover = new() { Interval = TimeSpan.FromMilliseconds(300) };
    readonly DispatcherTimer leave = new() { Interval = TimeSpan.FromMilliseconds(450) };
    readonly TranslateTransform pan = new(), barPan = new();
    (int Width, int Height, int Diameter) panelRegion;
    HwndSource? backdrop;
    bool useBackdrop;

    void SyncBackdrop()
    {
        if (!useBackdrop || !panel.IsVisible)
        {
            if (backdrop != null) Dock.HideBackdrop(backdrop.Handle);
            acrylic = false;
            return;
        }
        if (backdrop == null)
        {
            var source = new HwndSourceParameters("Muffins backdrop", 1, 1)
            {
                WindowStyle = unchecked((int)0x80000000), // WS_POPUP
                ExtendedWindowStyle = 0x080000A0, // No activation, tool window, mouse-transparent
                UsesPerPixelOpacity = true
            };
            backdrop = new HwndSource(source);
            backdrop.RootVisual = new Border { Background = Brush("#01000000") };
            if (!SetBlur(backdrop.Handle, true))
            {
                backdrop.Dispose();
                backdrop = null;
                useBackdrop = false;
                return;
            }
        }
        var r = Dock.Bounds(panel);
        // The compositor paints a rectangle even outside SetWindowRgn. Keep
        // its four corners inside the card's rounded arc.
        double inset = Math.Ceiling(card.CornerRadius.TopLeft * Dock.Scale(panel) * .30) + 1;
        r.Inflate(-inset, -inset);
        if (r.IsEmpty) { Dock.HideBackdrop(backdrop.Handle); acrylic = false; return; }
        Dock.PlaceBackdrop(backdrop.Handle, panel, r);
        acrylic = true;
    }

    void UpdatePanelRegion()
    {
        var hwnd = new WindowInteropHelper(panel).Handle;
        if (hwnd == 0) return;
        var bounds = Dock.Bounds(panel);
        int diameter = (int)Math.Round(2 * card.CornerRadius.TopLeft * Dock.Scale(panel));
        var size = (Width: (int)bounds.Width, Height: (int)bounds.Height, Diameter: diameter);
        if (size == panelRegion || size.Width <= 0 || size.Height <= 0) return;
        var region = CreateRoundRectRgn(0, 0, size.Width, size.Height, diameter, diameter);
        if (region == 0) return;
        // Windows takes ownership only on success. Clipping the card alone leaves the native blur visible.
        if (SetWindowRgn(hwnd, region, panel.IsVisible) != 0) panelRegion = size;
        else DeleteObject(region);
    }

    void Glass()
    {
        bool contrast = SystemParameters.HighContrast;
        bool translucent = !contrast && Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 1) is 1;
        var hwnd = new WindowInteropHelper(panel).Handle;
        useBackdrop = translucent && prefs.Opacity < 1;
        if (hwnd != 0) SyncBackdrop();
        if (contrast)
        {
            ink.Color = muted.Color = SystemColors.WindowTextColor;
            surface.Color = SystemColors.WindowColor;
            accent.Color = SystemColors.HotTrackColor;
        }
        double alpha = Math.Clamp(prefs.Opacity, .5, 1);
        Brush Fill(double opacity) => new SolidColorBrush(surface.Color) { Opacity = opacity };
        card.Background = Fill(translucent ? alpha : 1);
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
        panel.SourceInitialized += (_, _) => { UpdatePanelRegion(); Theme(); };
        panel.SizeChanged += (_, _) => { UpdatePanelRegion(); SyncBackdrop(); };
        panel.LocationChanged += (_, _) => SyncBackdrop();
        panel.IsVisibleChanged += (_, _) => SyncBackdrop();
        panel.Activated += (_, _) => SyncBackdrop();
        panel.Closed += (_, _) =>
        {
            useBackdrop = false;
            backdrop?.Dispose();
            backdrop = null;
        };
        panel.DpiChanged += (_, _) => panel.Dispatcher.BeginInvoke(() =>
        {
            if (panel.IsVisible && !prefs.Floating && !dialog) PlaceDockedPanel();
            UpdatePanelRegion();
            SyncBackdrop();
        });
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
        UpdatePanelRegion();
        SyncBackdrop();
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
