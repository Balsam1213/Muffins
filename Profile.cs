partial class Muffins
{
    bool profiling;
    // Exercise the release UI without issuing media commands or saving test positions.
    static int Profile(bool early)
    {
        var app = new Muffins { ShutdownMode = ShutdownMode.OnExplicitShutdown, profiling = true };
        app.Startup += async (_, _) =>
        {
            try { await app.Sample(early); app.Quit(); }
            catch (Exception e)
            {
                File.AppendAllText(ProfilePath, e.ToString());
                app.Shutdown(1);
            }
        };
        app.Exit += (_, _) => app.tray.Dispose();
        return app.Run();
    }
    static string ProfilePath => Path.Combine(Path.GetTempPath(), "Muffins-profile.txt");
    async Task Sample(bool early)
    {
        File.WriteAllText(ProfilePath, "Stage,WorkingSetMiB,PrivateMiB,PeakMiB,Track,Bar,Panel,Acrylic,Lines\n");
        prefs.Floating = false;
        prefs.Pinned = true;
        Start();
        async Task Measure(string stage, int seconds)
        {
            for (int i = 0; i < seconds; i++)
            {
                await Task.Delay(1000);
                using var p = Process.GetCurrentProcess();
                File.AppendAllText(ProfilePath, FormattableString.Invariant(
                    $"{stage},{p.WorkingSet64/1048576d:F1},{p.PrivateMemorySize64/1048576d:F1},{p.PeakWorkingSet64/1048576d:F1},{player.Track != null},{bar.IsVisible},{panel.IsVisible},{acrylic},{lyrics.Lines.Length}\n"));
            }
        }
        if (!early) await Measure("dock",10);
        ShowPanel(false);
        await Measure("panel",early ? 14 : 8);
        if (player.Track != null)
        {
            prefs.Floating = true;
            bar.Hide();
            UpdateMode();
            CollapseLyrics();
            await Measure("compact",5);
            for (int i = 0; i < 5; i++)
            {
                ShowPanel(false,true);
                await Task.Delay(350);
                CollapseLyrics();
                await Task.Delay(350);
            }
            ShowPanel(false);
            await Measure("reopen",4);
        }
        ShowPanel(true);
        await Measure("settings",3);
        panel.Hide();
        prefs.Floating = false;
        await Locate();
        await Measure("return",8);
    }
}
