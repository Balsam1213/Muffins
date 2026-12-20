using Windows.Media.Control;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Manager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using System.Windows.Media.Imaging;

record Song(string Title, string Artist, string Album, int Seconds)
{
    public string Key => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes($"{Title}\n{Artist}\n{Album}\n{Seconds}")));
    public string LocalLyricsKey => Seconds == 0 ? Key : (this with { Seconds = 0 }).Key;
    public bool SameRecording(Song? other) => other != null &&
        Title == other.Title && Artist == other.Artist && Album == other.Album;
}

class Player
{
    Manager? manager;
    Session? session;
    GlobalSystemMediaTransportControlsSessionPlaybackControls? controls;
    GlobalSystemMediaTransportControlsSessionTimelineProperties? timeline;
    public Song? Track { get; private set; }
    public BitmapImage? Cover { get; private set; }
    public bool Playing { get; private set; }
    public bool Previous => controls?.IsPreviousEnabled == true;
    public bool Next => controls?.IsNextEnabled == true;
    public bool Toggle => controls?.IsPlayPauseToggleEnabled == true ||
        (Playing ? controls?.IsPauseEnabled : controls?.IsPlayEnabled) == true;
    public bool CanSeek => controls?.IsPlaybackPositionEnabled == true && Duration > 0 &&
        timeline!.MaxSeekTime > timeline.MinSeekTime;
    public double Duration => timeline is null ? 0 : (timeline.EndTime - timeline.StartTime).TotalSeconds;
    double rate = 1;
    public double Position => timeline is null ? 0 : Math.Clamp(
        (timeline.Position - timeline.StartTime).TotalSeconds +
        (Playing ? Math.Max(0, (DateTimeOffset.UtcNow - timeline.LastUpdatedTime).TotalSeconds) * rate : 0), 0, Duration);
    public event Action? Changed;
    public event Action? Artwork;
    public event Action? State;
    volatile bool dirty = true;
    volatile bool media = true;
    volatile bool rescan = true;
    bool busy;
    int version;
    int mediaRevision, playbackCommand;
    bool previousInFlight;
    long lastPrevious = -1000;
    long lastScan;
    void Info(Session s, PlaybackInfoChangedEventArgs e) => dirty = true;
    void Time(Session s, TimelinePropertiesChangedEventArgs e) => dirty = true;
    public event Action? Wake;
    void Metadata(Session s, MediaPropertiesChangedEventArgs e)
    {
        Interlocked.Increment(ref mediaRevision);
        media = true;
        Wake?.Invoke();
    }
    static bool Spotify(Session s)
    {
        var id = s.SourceAppUserModelId;
        return id.StartsWith("SpotifyAB.SpotifyMusic_", StringComparison.OrdinalIgnoreCase)
            || Path.GetFileName(id).Equals("Spotify.exe", StringComparison.OrdinalIgnoreCase)
            || id.Equals("Spotify", StringComparison.OrdinalIgnoreCase);
    }
    void Attach(Session? next)
    {
        if (session == next) return;
        if (session != null)
        {
            session.MediaPropertiesChanged -= Metadata;
            session.TimelinePropertiesChanged -= Time;
            session.PlaybackInfoChanged -= Info;
        }
        session = next;
        timeline = null;
        controls = null;
        Playing = false;
        Track = null;
        Cover = null;
        version++;
        Changed?.Invoke();
        Artwork?.Invoke();
        State?.Invoke();
        if (next == null) return;
        next.MediaPropertiesChanged += Metadata;
        next.TimelinePropertiesChanged += Time;
        next.PlaybackInfoChanged += Info;
        media = true;
    }
    public async Task Refresh()
    {
        if (busy || (!dirty && !media && !rescan && Environment.TickCount64 - lastScan < 4000)) return;
        busy = true;
        try
        {
            dirty = false;
            if (manager == null)
            {
                manager = await Manager.RequestAsync();
                manager.SessionsChanged += (_, _) => { rescan = true; Wake?.Invoke(); };
            }
            if (Environment.TickCount64 - lastScan >= 4000 || rescan)
            {
                rescan = false;
                lastScan = Environment.TickCount64;
                Attach(manager.GetSessions().Where(Spotify).OrderByDescending(s =>
                    s.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing).FirstOrDefault());
            }
            var current = session;
            bool read = media;
            media = false;
            if (current == null) return;
            var p = read || Track == null ? await current.TryGetMediaPropertiesAsync() : null;
            if (media || rescan)
            {
                media = true;
                return;
            }
            var info = current.GetPlaybackInfo();
            controls = info.Controls;
            Playing = info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            rate = info.PlaybackRate ?? 1;
            var t = current.GetTimelineProperties();
            timeline = t.EndTime > t.StartTime && t.LastUpdatedTime.Year > 2000 ? t : null;
            var song = p != null ? new Song(p.Title, p.Artist, p.AlbumTitle, (int)Math.Round(Duration))
                : Track is null ? null : Track with { Seconds = (int)Math.Round(Duration) };
            if (string.IsNullOrWhiteSpace(song?.Title) ||
                info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed)
                song = null;
            if (song != Track)
            {
                Track = song;
                version++;
                if (Cover != null)
                {
                    Cover = null;
                    if (song == null || p?.Thumbnail == null) Artwork?.Invoke();
                }
                Changed?.Invoke();
            }
            if (song != null && p != null && (Cover == null || coverTrack != song))
            {
                coverTrack = song;
                _ = GetCover(p, ++version);
            }
            State?.Invoke();
        }
        catch (Exception e)
        {
            Trace.WriteLine(e);
            rescan = false;
            Attach(null);
            lastScan = Environment.TickCount64;
            media = false;
        }
        finally { busy = false; }
    }
    Song? coverTrack;
    async Task GetCover(GlobalSystemMediaTransportControlsSessionMediaProperties p, int id)
    {
        try
        {
            if (p.Thumbnail == null) return;
            using var input = await p.Thumbnail.OpenReadAsync();
            using var stream = input.AsStreamForRead();
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = 132;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            if (id != version) return;
            Cover = bitmap;
            Artwork?.Invoke();
        }
        catch (Exception e) { Trace.WriteLine(e); if (id == version) Artwork?.Invoke(); }
    }
    public async Task<bool> Seek(double seconds)
    {
        if (session is not { } current || !CanSeek) return false;
        playbackCommand++;
        var t = timeline!;
        try
        {
            return await current.TryChangePlaybackPositionAsync(Math.Clamp(
                (t.StartTime + TimeSpan.FromSeconds(seconds)).Ticks, t.MinSeekTime.Ticks, t.MaxSeekTime.Ticks));
        }
        catch (Exception e) { Trace.WriteLine(e); return false; }
        finally { dirty = true; }
    }
    internal static bool RestartedAtBeginning(double before, double after, bool fresh) =>
        fresh && after >= 0 && after <= 1.4 && before - after >= 2.5;

    internal async Task<bool> SkipPrevious()
    {
        long nowMs = Environment.TickCount64;
        if (previousInFlight || nowMs - lastPrevious < 200 || !Previous || session is not { } current)
            return false;
        lastPrevious = nowMs;
        previousInFlight = true;
        int command = ++playbackCommand;
        int metadata = Volatile.Read(ref mediaRevision);
        var song = Track;
        try
        {
            var before = current.GetTimelineProperties();
            double from = Position;
            if (!await current.TrySkipPreviousAsync() || song == null || from < 2.5 ||
                before.EndTime <= before.StartTime) return false;

            bool StillOnRequest() => session == current && playbackCommand == command &&
                Volatile.Read(ref mediaRevision) == metadata && song.SameRecording(Track);
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < 850)
            {
                await Task.Delay(65);
                if (!StillOnRequest()) return false;
                var now = current.GetTimelineProperties();
                if (!RestartedAtBeginning(from, (now.Position - now.StartTime).TotalSeconds,
                    now.LastUpdatedTime > before.LastUpdatedTime)) continue;

                // Give a real track change time to publish metadata before allowing the second request.
                await Task.Delay(130);
                if (!StillOnRequest()) return false;
                var properties = await current.TryGetMediaPropertiesAsync();
                if (watch.ElapsedMilliseconds < 1000 && StillOnRequest() && properties != null && song.Title == properties.Title &&
                    song.Artist == properties.Artist && song.Album == properties.AlbumTitle &&
                    current.GetPlaybackInfo().Controls.IsPreviousEnabled)
                {
                    await current.TrySkipPreviousAsync();
                    return true;
                }
                return false;
            }
        }
        catch (Exception e) { Trace.WriteLine(e); }
        finally { dirty = true; previousInFlight = false; }
        return false;
    }
    public async void Control(string action)
    {
        var s = session;
        if (s == null) return;
        if (action == "previous") { await SkipPrevious(); return; }
        playbackCommand++;
        try
        {
            switch (action)
            {
                case "next" when Next: await s.TrySkipNextAsync(); break;
                case "play" when Toggle:
                    if (controls!.IsPlayPauseToggleEnabled) await s.TryTogglePlayPauseAsync();
                    else if (Playing) await s.TryPauseAsync();
                    else await s.TryPlayAsync();
                    break;
            }
        }
        catch (Exception e) { Trace.WriteLine(e); }
        dirty = true;
    }
}
