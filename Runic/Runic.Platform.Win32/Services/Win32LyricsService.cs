using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using Runic.Core.Contracts;

namespace Runic.Platform.Win32.Services;

/// <summary>
/// Lazy, cached LRCLIB synced-lyrics client (https://lrclib.net/api/get).
/// Never polls; fetches at most once per unique track key and caches results in memory.
/// </summary>
public sealed class Win32LyricsService : ILyricsService
{
    private const int MaxCacheEntries = 40;
    private readonly HttpClient _httpClient;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, LyricsSnapshot> _cache = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _lru = new();
    private bool _disposed;

    public Win32LyricsService()
    {
        _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(5),
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("Runic/1.0 (Windows Desktop Bar)");
    }

    public async Task<LyricsSnapshot> GetLyricsAsync(
        string trackKey,
        string title,
        string artist,
        TimeSpan duration,
        CancellationToken cancellationToken = default)
    {
        if (_disposed || string.IsNullOrWhiteSpace(title))
        {
            return LyricsSnapshot.Empty;
        }

        string safeKey = string.IsNullOrWhiteSpace(trackKey) ? $"{artist}|{title}" : trackKey;
        lock (_gate)
        {
            if (_cache.TryGetValue(safeKey, out LyricsSnapshot? cached))
            {
                return cached;
            }
        }

        try
        {
            string url = BuildQueryUrl(title, artist, duration);
            using HttpResponseMessage response = await _httpClient.GetAsync(new Uri(url), cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                LyricsSnapshot missing = new(safeKey, false, false, [], null, "No lyrics found");
                StoreInCache(safeKey, missing);
                return missing;
            }

            string json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            LyricsSnapshot parsed = ParseLrclibJson(safeKey, json);
            StoreInCache(safeKey, parsed);
            return parsed;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new LyricsSnapshot(safeKey, false, false, [], null, "Cancelled");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException or UriFormatException)
        {
            LyricsSnapshot failed = new(safeKey, false, false, [], null, "Lyrics unavailable");
            StoreInCache(safeKey, failed);
            return failed;
        }
    }

    private static string BuildQueryUrl(string title, string artist, TimeSpan duration)
    {
        string encodedTitle = Uri.EscapeDataString(title.Trim());
        string encodedArtist = Uri.EscapeDataString(artist.Trim());
        int durSec = duration > TimeSpan.Zero ? (int)Math.Round(duration.TotalSeconds) : 0;
        return durSec > 0
            ? string.Create(CultureInfo.InvariantCulture, $"https://lrclib.net/api/get?track_name={encodedTitle}&artist_name={encodedArtist}&duration={durSec}")
            : $"https://lrclib.net/api/get?track_name={encodedTitle}&artist_name={encodedArtist}";
    }

    private static LyricsSnapshot ParseLrclibJson(string trackKey, string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        string? syncedRaw = root.TryGetProperty("syncedLyrics", out JsonElement sEl) && sEl.ValueKind == JsonValueKind.String
            ? sEl.GetString()
            : null;
        string? plainRaw = root.TryGetProperty("plainLyrics", out JsonElement pEl) && pEl.ValueKind == JsonValueKind.String
            ? pEl.GetString()
            : null;

        if (!string.IsNullOrWhiteSpace(syncedRaw))
        {
            List<LyricLine> lines = ParseLrc(syncedRaw);
            if (lines.Count > 0)
            {
                return new LyricsSnapshot(trackKey, false, true, lines, plainRaw, null);
            }
        }

        if (!string.IsNullOrWhiteSpace(plainRaw))
        {
            return new LyricsSnapshot(trackKey, false, false, [], plainRaw.Trim(), null);
        }

        return new LyricsSnapshot(trackKey, false, false, [], null, "No lyrics found");
    }

    public static List<LyricLine> ParseLrc(string lrc)
    {
        List<LyricLine> lines = [];
        string[] rawLines = lrc.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < rawLines.Length; i++)
        {
            string line = rawLines[i].Trim();
            if (!line.StartsWith('[') || line.Length < 8)
            {
                continue;
            }

            int closeBracket = line.IndexOf(']');
            if (closeBracket <= 1)
            {
                continue;
            }

            ReadOnlySpan<char> tag = line.AsSpan(1, closeBracket - 1);
            if (!TryParseLrcTimestamp(tag, out TimeSpan ts))
            {
                continue;
            }

            string text = line[(closeBracket + 1)..].Trim();
            if (text.Length > 0)
            {
                lines.Add(new LyricLine(ts, text));
            }
        }

        lines.Sort(static (a, b) => a.Timestamp.CompareTo(b.Timestamp));
        return lines;
    }

    private static bool TryParseLrcTimestamp(ReadOnlySpan<char> tag, out TimeSpan timestamp)
    {
        timestamp = TimeSpan.Zero;
        int colon = tag.IndexOf(':');
        if (colon <= 0)
        {
            return false;
        }

        if (!int.TryParse(tag[..colon], NumberStyles.Integer, CultureInfo.InvariantCulture, out int minutes))
        {
            return false;
        }

        ReadOnlySpan<char> secPart = tag[(colon + 1)..];
        if (!double.TryParse(secPart, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds))
        {
            return false;
        }

        if (minutes < 0 || seconds < 0 || seconds >= 120)
        {
            return false;
        }

        timestamp = TimeSpan.FromMinutes(minutes) + TimeSpan.FromSeconds(seconds);
        return true;
    }

    private void StoreInCache(string key, LyricsSnapshot snapshot)
    {
        lock (_gate)
        {
            if (_cache.ContainsKey(key))
            {
                _cache[key] = snapshot;
                return;
            }

            if (_cache.Count >= MaxCacheEntries && _lru.First is { } oldest)
            {
                _ = _cache.Remove(oldest.Value);
                _lru.RemoveFirst();
            }

            _cache[key] = snapshot;
            _ = _lru.AddLast(key);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _httpClient.Dispose();
    }
}
