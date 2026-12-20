using System.Text.Json;
using System.Text.RegularExpressions;
using System.Net.Http;
using System.Net.Http.Json;

class Preferences
{
    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Muffins");
    static readonly string FileName = Path.Combine(Folder, "settings.json");
    public bool Online { get; set; } = true;
    public bool Tint { get; set; } = true;
    public bool ReduceMotion { get; set; }
    public bool Pinned { get; set; } = true;
    public bool Floating { get; set; }
    public int LayoutVersion { get; set; }
    public double Opacity { get; set; } = .63;
    public int Font { get; set; } = 18;
    public int? X { get; set; }
    public int? Y { get; set; }
    public Dictionary<string, int> Offsets { get; set; } = new();
    public static Preferences Load()
    {
        Directory.CreateDirectory(Folder);
        try
        {
            var p = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(FileName)) ?? new();
            if (p.LayoutVersion == 0 && p.Opacity == .96) p.Opacity = .63;
            p.LayoutVersion = 1;
            return p;
        }
        catch (Exception e) when (e is IOException or JsonException) { return new(); }
    }
    public void Save()
    {
        try
        {
            File.WriteAllText(FileName + ".tmp", JsonSerializer.Serialize(this));
            File.Move(FileName + ".tmp", FileName, true);
        }
        catch (Exception e) { Trace.WriteLine(e); }
    }
}
record Line(int Ms, string Text);
record Lyrics(Line[] Lines, string Plain)
{
    public bool CanRetry { get; private init; }
    public static Lyrics Unavailable(string status) => new([], status) { CanRetry = true };

    static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(9) };
    static readonly Regex Timestamp = new(@"\[(\d{1,3}):([0-5]\d)(?:[.:](\d{1,3}))?\]");
    public static Lyrics Parse(string text)
    {
        var lines = new List<Line>();
        int.TryParse(Regex.Match(text, @"(?i)\[offset:\s*([+-]?\d+)\]").Groups[1].Value, out int offset);
        foreach (var row in text.Split('\n'))
        {
            var value = Timestamp.Replace(row, "").Trim();
            foreach (Match m in Timestamp.Matches(row))
            {
                int time = (int.Parse(m.Groups[1].Value) * 60 + int.Parse(m.Groups[2].Value)) * 1000
                    + int.Parse(m.Groups[3].Value.PadRight(3, '0')) - offset;
                lines.Add(new(time, value));
            }
        }
        var sorted = lines.GroupBy(l => l.Ms).OrderBy(g => g.Key)
            .Select(g => new Line(g.Key, string.Join("\n", g.Select(l => l.Text)))).ToArray();
        return new(sorted, sorted.Length == 0 ? text.Trim() : string.Join("\n", sorted.Select(l => l.Text)));
    }
    public static string Local(Song s) => Path.Combine(Preferences.Folder, s.LocalLyricsKey + ".lrc");
    record MatchData(string? TrackName, string? ArtistName, string? AlbumName, double Duration,
        string? SyncedLyrics, string? PlainLyrics, bool Instrumental);
    const string Service = "https://lrclib.net/api/";
    static long retryAt;
    static readonly Regex ArtistSeparator = new(@"\s*(?:[,;、，]|\b(?:feat\.?|ft\.?)\s+)\s*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var normalized = value.Normalize(System.Text.NormalizationForm.FormKC);
        return string.Concat(normalized.Where(c => !char.IsWhiteSpace(c) && !char.IsPunctuation(c)))
            .ToUpperInvariant();
    }
    // Verified artist credits used by Spotify and LRCLIB. Keep unknown credits strict.
    static string? VerifiedArtistAlias(string normalized) => normalized switch
    {
        "傅珮嘉" or "傅又宣" or "傅佩嘉" or "MAGGIEFU" or "傅又宣傅珮嘉" or "傅珮嘉傅又宣" => "傅珮嘉",
        "張惠妹" or "张惠妹" or "AMEI" or "AMEICHANG" or "AMEI張惠妹" or "AMEI张惠妹" => "張惠妹",
        _ => null
    };
    static string ArtistKey(string? value)
    {
        string name = Normalize(value);
        return VerifiedArtistAlias(name) ?? name;
    }

    static string[] Artists(string? value) => ArtistSeparator.Split(value ?? "").Select(ArtistKey)
        .Where(a => a.Length > 0).Distinct().OrderBy(a => a, StringComparer.Ordinal).ToArray();
    static int ArtistScore(string? candidate, string requested)
    {
        if (ArtistKey(candidate) == ArtistKey(requested)) return 3;
        var expected = Artists(requested);
        var actual = Artists(candidate);
        if (expected.SequenceEqual(actual)) return 3;
        if (ArtistKey(ArtistSeparator.Split(candidate ?? "")[0]) != ArtistKey(ArtistSeparator.Split(requested)[0]))
            return 0;
        return expected.Length == 1 || actual.Length == 1 ? 1 : 0;
    }
    static bool CloseDuration(MatchData item, Song song) =>
        song.Seconds > 0 && item.Duration > 0 && Math.Abs(item.Duration - song.Seconds) <= 2;

    static async Task<T?> Query<T>(HttpClient client, string path, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Service + path);
        request.Headers.UserAgent.ParseAdd("Muffins/1.0 (https://github.com/Balsam1213/Muffins)");
        using var response = await client.SendAsync(request, token);
        if (response.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.BadRequest)
            return default;
        if ((int)response.StatusCode is 429 or 503)
        {
            var now = DateTimeOffset.UtcNow;
            var next = response.Headers.RetryAfter?.Date
                ?? now.Add(response.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(1));
            if (next <= now) next = now.AddSeconds(1);
            Interlocked.Exchange(ref retryAt, Math.Max(next.UtcTicks, Interlocked.Read(ref retryAt)));
        }
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(token);
    }

    static string? LyricsText(MatchData item, Song song)
    {
        if (item.Instrumental) return "纯音乐";
        if (CloseDuration(item, song) && !string.IsNullOrWhiteSpace(item.SyncedLyrics) &&
            Parse(item.SyncedLyrics).Lines.Length > 0)
            return item.SyncedLyrics;
        if (!string.IsNullOrWhiteSpace(item.PlainLyrics)) return item.PlainLyrics;
        return string.IsNullOrWhiteSpace(item.SyncedLyrics) ? null : Parse(item.SyncedLyrics).Plain;
    }

    static async Task<(string? Text, string Status)> Search(Song song, HttpClient client, CancellationToken token)
    {
        string E(string value) => Uri.EscapeDataString(value);
        string title = Normalize(song.Title), album = Normalize(song.Album);
        if (song.Seconds > 0)
        {
            string exact = $"get?track_name={E(song.Title)}&artist_name={E(song.Artist)}&album_name={E(song.Album)}&duration={song.Seconds}";
            var found = await Query<MatchData>(client, exact, token);
            if (found != null && Normalize(found.TrackName) == title && ArtistScore(found.ArtistName, song.Artist) == 3 &&
                CloseDuration(found, song) && (album.Length == 0 || Normalize(found.AlbumName) == album) &&
                LyricsText(found, song) is { } exactText)
                return (exactText, "");
        }

        List<(int Score, string Text, string Album)> Rank(MatchData[] results)
        {
            var matches = new List<(int, string, string)>();
            foreach (var item in results)
            {
                if (item == null || Normalize(item.TrackName) != title) continue;
                int artist = ArtistScore(item.ArtistName, song.Artist);
                if (artist == 0 || (song.Seconds > 0 && item.Duration > 0 && Math.Abs(item.Duration - song.Seconds) > 5))
                    continue;
                string candidateAlbum = Normalize(item.AlbumName);
                bool sameAlbum = album.Length > 0 && candidateAlbum == album;
                if (!sameAlbum && candidateAlbum.Contains("KARAOKE", StringComparison.Ordinal)) continue;
                if (LyricsText(item, song) is not { } text) continue;
                // Prefer duration over album labels, so a compilation title does not hide a matching recording.
                int score = artist + (CloseDuration(item, song) ? 8 : 0) + (sameAlbum ? 4 : 0);
                matches.Add((score, text.Replace("\r\n","\n").Trim(), candidateAlbum));
            }
            return matches;
        }
        string byTitle = "search?track_name=" + E(song.Title);
        string lead = ArtistSeparator.Split(song.Artist)[0].Trim();
        string? canonical = VerifiedArtistAlias(Normalize(lead));
        var candidates = Rank(await Query<MatchData[]>(client, byTitle + "&artist_name=" + E(canonical ?? lead), token) ?? []);
        // Artist-filtered search can return a different album while hiding the same recording under an alias.
        if (candidates.Count == 0 || (canonical != null && album.Length > 0 && candidates.All(c => c.Album != album)))
        {
            var wider = Rank(await Query<MatchData[]>(client, byTitle, token) ?? []);
            if (candidates.Count == 0) candidates = wider;
            else candidates.AddRange(wider.Where(c => c.Album == album));
        }
        if (candidates.Count == 0) return (null, "暂无匹配歌词");
        int best = candidates.Max(c => c.Score);
        var groups = candidates.Where(c => c.Score == best).GroupBy(c => c.Text)
            .Select(g => (Text: g.Key, Albums: g.Select(c => c.Album).Where(a => a.Length > 0).Distinct().Count()))
            .OrderByDescending(g => g.Albums).ToArray();
        if (groups.Length == 1) return (groups[0].Text, "");
        // A timing file repeated across distinct compilations is stronger evidence than an isolated entry.
        if (best >= 11 && groups[0].Albums >= 3 && groups[0].Albums >= 2 * groups[1].Albums)
            return (groups[0].Text, "");
        var plain = groups.Select(g => Parse(g.Text).Plain).Distinct().ToArray();
        if (plain.Length == 1) return (plain[0], "");
        return (null, "找到多个歌词版本，可导入正确的 LRC");
    }

    public static async Task<Lyrics> Load(Song song, bool online, CancellationToken token,
        string? folder = null, HttpClient? client = null, bool refresh = false)
    {
        folder ??= Preferences.Folder;
        var local = Path.Combine(folder, song.LocalLyricsKey + ".lrc");
        var legacy = Path.Combine(folder, song.Key + ".lrc");
        var cache = Path.Combine(folder, song.Key + ".txt");
        foreach (var file in new[] { local, legacy }.Distinct())
        {
            if (!File.Exists(file)) continue;
            var imported = Parse(await File.ReadAllTextAsync(file, token));
            if (!string.IsNullOrWhiteSpace(imported.Plain)) return imported;
        }

        Lyrics? cached = File.Exists(cache) ? Parse(await File.ReadAllTextAsync(cache, token)) : null;
        if (cached != null && string.IsNullOrWhiteSpace(cached.Plain)) cached = null;
        if (cached != null && (!refresh || !online)) return cached;
        if (!online) return Unavailable("联网歌词已关闭");
        if (string.IsNullOrWhiteSpace(song.Artist) || string.IsNullOrWhiteSpace(song.Title))
            return Unavailable("曲目信息不足，无法查询歌词");
        if (DateTime.UtcNow.Ticks < Interlocked.Read(ref retryAt))
            return cached ?? Unavailable("歌词服务繁忙，稍后可重试");
        try
        {
            var (text, status) = await Search(song, client ?? Client, token);
            token.ThrowIfCancellationRequested();
            if (text == null) return cached ?? Unavailable(status);
            var parsed = Parse(text);
            if (string.IsNullOrWhiteSpace(parsed.Plain)) return cached ?? Unavailable("暂无匹配歌词");
            // Replace a successful cache atomically. Cancellation and failed matches leave it intact.
            string temp = cache + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllTextAsync(temp, text, token);
                token.ThrowIfCancellationRequested();
                File.Move(temp, cache, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Trace.WriteLine(e); }
            finally
            {
                try { File.Delete(temp); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Trace.WriteLine(e); }
            }
            return parsed;
        }
        catch (HttpRequestException e) when ((int?)e.StatusCode is 429 or 503)
        {
            return cached ?? Unavailable("歌词服务繁忙，稍后可重试");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return cached ?? Unavailable("歌词查询超时");
        }
        catch (HttpRequestException e)
        {
            Trace.WriteLine(e);
            return cached ?? Unavailable("无法连接歌词服务");
        }
        catch (JsonException e)
        {
            Trace.WriteLine(e);
            return cached ?? Unavailable("歌词服务返回异常");
        }
    }
}
