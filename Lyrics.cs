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
    public static string Local(Song s) => Path.Combine(Preferences.Folder, s.Key + ".lrc");
    record MatchData(string TrackName, string ArtistName, string AlbumName, double Duration,
        string? SyncedLyrics, string? PlainLyrics, bool Instrumental);
    static DateTime retry;
    public static async Task<Lyrics> Load(Song s, bool online, CancellationToken token,
        string? folder = null, HttpClient? client = null)
    {
        folder ??= Preferences.Folder;
        var cache = Path.Combine(folder, s.Key + ".txt");
        foreach (var file in new[] { Path.Combine(folder, s.Key + ".lrc"), cache })
            if (File.Exists(file)) return Parse(await File.ReadAllTextAsync(file, token));
        if (!online) return Parse("暂无本地歌词");
        if (string.IsNullOrWhiteSpace(s.Artist) || string.IsNullOrWhiteSpace(s.Title)) return Parse("暂无歌词");
        if (DateTime.UtcNow < retry) return Parse("歌词服务繁忙");
        string query = "https://lrclib.net/api/get?track_name=" + Uri.EscapeDataString(s.Title)
            + "&artist_name=" + Uri.EscapeDataString(s.Artist);
        string search = query.Replace("/api/get?", "/api/search?");
        if (s.Album.Length > 0) query += "&album_name=" + Uri.EscapeDataString(s.Album);
        if (s.Seconds > 0) query += "&duration=" + s.Seconds;
        async Task<T?> Get<T>(string url)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("Muffins/1.0");
            using var response = await (client ?? Client).SendAsync(request, token);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return default;
            if ((int)response.StatusCode is 429 or 503)
                retry = DateTime.UtcNow + (response.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(1));
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<T>(token);
        }
        static bool Same(string a, string b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);
        bool Matches(MatchData item) => Same(item.TrackName, s.Title) && Same(item.ArtistName, s.Artist)
            && (s.Seconds == 0 || Math.Abs(item.Duration - s.Seconds) <= 2);
        var data = await Get<MatchData>(query);
        if (data == null || !Matches(data))
        {
            var matches = (await Get<MatchData[]>(search) ?? []).Where(Matches).ToArray();
            var album = matches.Where(m => Same(m.AlbumName, s.Album)).ToArray();
            if (album.Length > 0) matches = album;
            if (matches.Length != 1) return Parse("暂无匹配歌词");
            data = matches[0];
        }
        bool exact = s.Seconds > 0 && (s.Album.Length == 0 || Same(data.AlbumName, s.Album));
        string? text = data.Instrumental ? "纯音乐" : exact && !string.IsNullOrWhiteSpace(data.SyncedLyrics)
            ? data.SyncedLyrics : data.PlainLyrics;
        if (string.IsNullOrWhiteSpace(text)) return Parse("暂无歌词");
        token.ThrowIfCancellationRequested();
        File.WriteAllText(cache, text);
        return Parse(text);
    }
}
