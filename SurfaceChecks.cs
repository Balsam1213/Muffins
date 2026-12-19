using System.Runtime.InteropServices;
using System.Windows.Input;

partial class Muffins
{
    [DllImport("user32.dll")] static extern nint GetDC(nint window);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] static extern uint GetPixel(nint dc, int x, int y);

    async Task CheckGlass(List<string> result)
    {
        var back = new Window { WindowStyle = WindowStyle.None, ShowInTaskbar = false,
            Topmost = true, Width = 420, Height = 520, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        back.Show();
        panel.Owner = back;
        panel.Show();
        var r = Dock.Bounds(back);
        var p = Dock.Bounds(panel);
        p.X = r.X + (r.Width-p.Width)/2;
        p.Y = r.Y + (r.Height-p.Height)/2;
        Dock.Move(panel,p);
        dialog = true;
        try
        {
            async Task<int> Sample(Brush color)
            {
                back.Background = color;
                await Task.Delay(550);
                // Sample only the test panel's empty margin above our own solid test surface.
                var rect = Dock.Bounds(panel);
                var dc = GetDC(0);
                try
                {
                    uint pixel = GetPixel(dc,(int)(rect.X+rect.Width*.03),(int)(rect.Y+rect.Height*.55));
                    return (int)(pixel&255) - (int)((pixel>>16)&255);
                }
                finally { ReleaseDC(0,dc); }
            }
            int red = await Sample(Brushes.Red), blue = await Sample(Brushes.Blue);
            result.Add($"Backdrop response={red-blue}, red={red}, blue={blue}, enabled={acrylic}, opacity={prefs.Opacity}");
            var stripes = new LinearGradientBrush(Brushes.Red.Color, Brushes.Blue.Color, 0);
            stripes.GradientStops.Add(new GradientStop(Colors.Red,.499));
            stripes.GradientStops.Add(new GradientStop(Colors.Blue,.501));
            stripes.MappingMode = BrushMappingMode.Absolute;
            stripes.StartPoint = new Point(0,0);
            stripes.EndPoint = new Point(12,0);
            stripes.SpreadMethod = GradientSpreadMethod.Repeat;
            await Sample(stripes);
            var bounds = Dock.Bounds(panel);
            var screen = GetDC(0);
            try
            {
                var samples = Enumerable.Range(0,48).Select(i =>
                {
                    uint pixel = GetPixel(screen,(int)bounds.X+55+i,(int)(bounds.Y+bounds.Height*.55));
                    return (int)(pixel&255) - (int)((pixel>>16)&255);
                }).ToArray();
                int contrast = samples.Max()-samples.Min();
                result.Add($"Fine stripe contrast={contrast}");
                if (acrylic && prefs.Opacity < .9 && (red-blue < 20 || contrast > (red-blue)*.5))
                    throw new Exception("Expected a translucent, blurred backdrop");
            }
            finally { ReleaseDC(0,screen); }
        }
        finally { dialog = false; panel.Hide(); panel.Owner = null; back.Close(); }
    }
    async Task CheckJump(List<string> result)
    {
        await player.Refresh();
        var track = player.Track;
        double original = player.Position;
        bool playing = player.Playing;
        double target = player.Duration * (original < player.Duration/2 ? .7 : .3);
        var watch = Stopwatch.StartNew();
        try
        {
            int id = seekId;
            var down = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent };
            slider.RaiseEvent(down);
            if (!dragging) throw new Exception("Track press did not start seeking");
            PreviewSeek(6 + target/player.Duration*(slider.ActualWidth-12));
            var up = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent };
            slider.RaiseEvent(up);
            await Task.Delay(950);
            await player.Refresh();
            result.Add($"Track click {original:F1} -> {target:F1}, actual={player.Position:F1}, playing={playing}->{player.Playing}");
            if (seekId != id+1 || Math.Abs(player.Position-target)>2 || playing!=player.Playing)
                throw new Exception("Seek did not reach target");
        }
        finally
        {
            if (track == player.Track && player.CanSeek && playing == player.Playing)
            {
                double restore = original + (playing ? watch.Elapsed.TotalSeconds : 0);
                if (!await player.Seek(Math.Min(restore, player.Duration-.1))) throw new Exception("Position restore rejected");
                await Task.Delay(550);
                await player.Refresh();
                result.Add($"Restored {restore:F1}, actual={player.Position:F1}");
                if (Math.Abs(player.Position-restore)>2) throw new Exception("Position not restored");
            }
        }
    }
}
