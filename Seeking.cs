using System.Windows.Input;

partial class Muffins
{
    double? pending;
    long until;
    int seekId;
    double DisplayPosition()
    {
        if (dragging) return slider.Value;
        double actual = player.Position;
        if (pending is double target)
        {
            if (clock.ElapsedMilliseconds < until && Math.Abs(actual - target) > .65) return target;
            pending = null;
            active = -2;
        }
        return actual;
    }
    async void CommitSeek(double seconds)
    {
        if (!player.CanSeek) return;
        int id = ++seekId;
        until = clock.ElapsedMilliseconds + 1600;
        pending = seconds;
        active = -2;
        Tick();
        bool ok = await player.Seek(seconds);
        if (id != seekId) return;
        if (!ok) pending = null;
        await player.Refresh();
        Tick();
    }
    void EndSeek(bool commit)
    {
        if (!dragging) return;
        dragging = false;
        double target = slider.Value;
        if (slider.IsMouseCaptured) slider.ReleaseMouseCapture();
        if (commit && player.CanSeek) CommitSeek(target);
        else { active = -2; Tick(); }
    }
    void PreviewSeek(double x)
    {
        slider.Value = Math.Clamp((x-6)/Math.Max(1,slider.ActualWidth-12),0,1)*slider.Maximum;
        Tick();
    }
    void BindSeek()
    {
        slider.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (!player.CanSeek) return;
            e.Handled = true;
            slider.Focus();
            dragging = slider.CaptureMouse();
            if (dragging) PreviewSeek(e.GetPosition(slider).X);
        };
        slider.PreviewMouseMove += (_, e) => { if (dragging) PreviewSeek(e.GetPosition(slider).X); };
        slider.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (!dragging) return;
            e.Handled = true;
            // Press and move have already established the preview position.
            EndSeek(true);
        };
        slider.LostMouseCapture += (_, _) => EndSeek(false);
        slider.PreviewKeyDown += (_, e) =>
        {
            if (!player.CanSeek) return;
            double? next = e.Key switch {
                Key.Left or Key.Down => slider.Value - 5, Key.Right or Key.Up => slider.Value + 5,
                Key.Home => 0, Key.End => slider.Maximum, _ => null };
            if (next == null) return;
            e.Handled = true;
            CommitSeek(Math.Clamp(next.Value, 0, slider.Maximum));
        };
    }
}
