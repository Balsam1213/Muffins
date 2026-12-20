using System.Runtime.InteropServices;
using System.Windows.Input;

partial class Muffins
{
    [DllImport("user32.dll")] static extern nint GetDC(nint window);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] static extern uint GetPixel(nint dc, int x, int y);

    void CheckCornerPixels(List<string> result, string mode)
    {
        var bounds = Dock.Bounds(panel);
        var dc = GetDC(0);
        try
        {
            var pixels = new[] { (bounds.Left+1,bounds.Top+1), (bounds.Right-2,bounds.Top+1),
                (bounds.Left+1,bounds.Bottom-2), (bounds.Right-2,bounds.Bottom-2) }
                .Select(p => GetPixel(dc, (int)p.Item1, (int)p.Item2)).ToArray();
            bool clear = pixels.All(p => p == 0x00FF00FF);
            result.Add($"Backdrop outer corners ({mode}) clear={clear}, actual={string.Join(", ", pixels.Select(c => c.ToString("X8")))}");
            if (!clear) throw new Exception("Window blur paints outside its rounded corners");
        }
        finally { ReleaseDC(0,dc); }
    }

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
            await Sample(Brushes.Fuchsia);
            CheckCornerPixels(result, "expanded");
            ResizePanel(true);
            await Task.Delay(400);
            CheckCornerPixels(result, "two lines");
            ResizePanel(false);
            await Task.Delay(400);
            CheckCornerPixels(result, "expanded again");
        }
        finally { dialog = false; panel.Hide(); panel.Owner = null; back.Close(); }
    }
    async Task CheckPrevious(List<string> result)
    {
        await player.Refresh();
        if (player.Track is not { } original || player.Playing || !player.Next || !player.CanSeek)
        {
            result.Add("Previous skipped: needs a paused, seekable Spotify track with a successor");
            return;
        }
        double originalPosition = player.Position;
        async Task<bool> WaitFor(Func<bool> predicate)
        {
            for (int i = 0; i < 28; i++)
            {
                await Task.Delay(75);
                await player.Refresh();
                if (predicate()) return true;
            }
            return false;
        }
        async Task PauseIfNeeded()
        {
            if (!player.Playing) return;
            player.Control("play");
            if (!await WaitFor(() => !player.Playing)) throw new Exception("Could not pause verification track");
        }
        try
        {
            player.Control("next");
            if (!await WaitFor(() => player.Track != null && !original.SameRecording(player.Track)))
                throw new Exception("No distinct successor");
            await PauseIfNeeded();
            if (player.Duration < 50 || !await player.Seek(30) || !await WaitFor(() => Math.Abs(player.Position - 30) < 2))
                throw new Exception("Could not seed the middle-of-track previous test");
            var firstPress = player.SkipPrevious();
            await player.SkipPrevious(); // An overlapping press must not send a third skip.
            bool retried = await firstPress;
            if (!await WaitFor(() => original.SameRecording(player.Track)))
                throw new Exception("One click from 30s did not return to the preceding track");
            await PauseIfNeeded();
            result.Add($"Spotify previous from 30s: returned only one track despite overlapping press; retry={retried}");

            player.Control("next");
            if (!await WaitFor(() => player.Track != null && !original.SameRecording(player.Track)))
                throw new Exception("Could not seed the start-of-track previous test");
            await PauseIfNeeded();
            if (player.Position > 2 && (!await player.Seek(0) || !await WaitFor(() => player.Position < 2)))
                throw new Exception("Could not establish track start");
            retried = await player.SkipPrevious();
            if (!await WaitFor(() => original.SameRecording(player.Track)))
                throw new Exception("One click at track start did not return to preceding track");
            result.Add($"Spotify previous at track start: one action returned to preceding track; retry={retried}");

            player.Control("next");
            if (!await WaitFor(() => player.Track != null && !original.SameRecording(player.Track)))
                throw new Exception("Could not start playing previous check");
            if (!player.Playing)
            {
                player.Control("play");
                if (!await WaitFor(() => player.Playing)) throw new Exception("Could not resume verification track");
            }
            if (!await player.Seek(30) || !await WaitFor(() => player.Position >= 29 && player.Position < 34))
                throw new Exception("Could not establish playing position");
            retried = await player.SkipPrevious();
            if (!await WaitFor(() => original.SameRecording(player.Track) && player.Playing))
                throw new Exception("One click during playback did not return to the preceding track");
            result.Add($"Spotify previous during playback returned to preceding track; retry={retried}");
        }
        finally
        {
            await PauseIfNeeded();
            if (original.SameRecording(player.Track))
            {
                await player.Seek(originalPosition);
                bool restored = await WaitFor(() => Math.Abs(player.Position-originalPosition) < 2 && !player.Playing);
                result.Add($"Spotify original position and pause restored={restored}");
            }
            else
            {
                await player.SkipPrevious();
                if (await WaitFor(() => original.SameRecording(player.Track)))
                {
                    await PauseIfNeeded();
                    await player.Seek(originalPosition);
                }
            }
        }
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
