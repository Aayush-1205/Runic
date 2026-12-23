using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using Runic.Core.Contracts;

namespace Runic.Platform.Win32.Services;

/// <summary>
/// Free, keyless Open-Meteo weather client with local 30-minute JSON cache in %APPDATA%\Runic\weather-cache.json.
/// Pauses background refresh automatically when suspended.
/// </summary>
public sealed class OpenMeteoWeatherService : IWeatherService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };
    private readonly Lock _gate = new();
    private readonly HttpClient _httpClient;
    private readonly Timer _refreshTimer;
    private readonly string _cachePath;

    private string _locationName = "London";
    private double _latitude = 51.5072;
    private double _longitude = -0.1276;
    private bool _useCelsius = true;
    private int _refreshMinutes = 30;
    private WeatherSnapshot _current = WeatherSnapshot.Empty;
    private bool _started;
    private bool _suspended;
    private bool _disposed;

    public WeatherSnapshot Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public event EventHandler<WeatherSnapshot>? Changed;

    public OpenMeteoWeatherService()
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Runic");
        _cachePath = Path.Combine(dir, "weather-cache.json");
        _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("Runic/1.0 (Windows Desktop Bar)");
        _refreshTimer = new Timer(_ => _ = RefreshAsync(force: false), null, Timeout.Infinite, Timeout.Infinite);
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_gate)
        {
            if (_started)
            {
                return;
            }

            _started = true;
        }

        LoadCacheSafe();
        ScheduleTimer();
        bool suspendedNow;
        lock (_gate)
        {
            suspendedNow = _suspended;
        }

        if (!suspendedNow)
        {
            _ = RefreshAsync(force: false);
        }
    }

    public void SetSuspended(bool suspended)
    {
        lock (_gate)
        {
            if (_disposed || _suspended == suspended)
            {
                return;
            }

            _suspended = suspended;
        }

        ScheduleTimer();
    }

    public void Configure(string locationName, double latitude, double longitude, bool useCelsius, int refreshMinutes)
    {
        string nextName = string.IsNullOrWhiteSpace(locationName) ? "Location" : locationName.Trim();
        double nextLat = Math.Clamp(latitude, -90d, 90d);
        double nextLon = Math.Clamp(longitude, -180d, 180d);
        int nextRefresh = Math.Clamp(refreshMinutes, 10, 180);
        bool changed;

        lock (_gate)
        {
            bool locationOrUnitChanged = !string.Equals(_locationName, nextName, StringComparison.Ordinal)
                || Math.Abs(_latitude - nextLat) > 0.001
                || Math.Abs(_longitude - nextLon) > 0.001
                || _useCelsius != useCelsius;
            changed = locationOrUnitChanged || _refreshMinutes != nextRefresh;

            _locationName = nextName;
            _latitude = nextLat;
            _longitude = nextLon;
            _useCelsius = useCelsius;
            _refreshMinutes = nextRefresh;

            if (locationOrUnitChanged)
            {
                _current = WeatherSnapshot.Empty;
            }
        }

        if (changed && _started)
        {
            ScheduleTimer();
            bool suspendedNow;
            lock (_gate)
            {
                suspendedNow = _suspended;
            }

            if (!suspendedNow)
            {
                _ = RefreshAsync(force: true);
            }
        }
    }

    public async Task RefreshAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return;
        }

        string locationName;
        double lat;
        double lon;
        bool useCelsius;
        int refreshMinutes;
        WeatherSnapshot existing;

        lock (_gate)
        {
            locationName = _locationName;
            lat = _latitude;
            lon = _longitude;
            useCelsius = _useCelsius;
            refreshMinutes = _refreshMinutes;
            existing = _current;
        }

        bool isFresh = existing.HasData
            && string.Equals(existing.LocationName, locationName, StringComparison.Ordinal)
            && existing.IsCelsius == useCelsius
            && (DateTimeOffset.UtcNow - existing.UpdatedAtUtc) < TimeSpan.FromMinutes(refreshMinutes);

        if (!force && isFresh)
        {
            return;
        }

        try
        {
            string unit = useCelsius ? "celsius" : "fahrenheit";
            string url = string.Create(
                CultureInfo.InvariantCulture,
                $"https://api.open-meteo.com/v1/forecast?latitude={lat:0.####}&longitude={lon:0.####}&current=temperature_2m,apparent_temperature,relative_humidity_2m,weather_code,wind_speed_10m&daily=weather_code,temperature_2m_max,temperature_2m_min&temperature_unit={unit}&wind_speed_unit=kmh&forecast_days=3&timezone=auto");

            using HttpResponseMessage response = await _httpClient.GetAsync(new Uri(url), cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                PublishError(existing, locationName, useCelsius, "Weather unavailable");
                return;
            }

            string json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            WeatherSnapshot parsed = ParseResponse(json, locationName, useCelsius);
            lock (_gate)
            {
                _current = parsed;
            }

            SaveCacheSafe(parsed);
            Changed?.Invoke(this, parsed);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Ignore explicit cancellation.
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or OperationCanceledException or UriFormatException)
        {
            PublishError(existing, locationName, useCelsius, "Offline");
        }
    }

    private void PublishError(WeatherSnapshot existing, string locationName, bool useCelsius, string message)
    {
        WeatherSnapshot next = existing.HasData
            ? existing with { ErrorMessage = message }
            : new WeatherSnapshot(false, locationName, 0f, 0f, 0, 0f, 0, useCelsius, [], DateTimeOffset.UtcNow, message);

        lock (_gate)
        {
            _current = next;
        }

        Changed?.Invoke(this, next);
    }

    private static WeatherSnapshot ParseResponse(string json, string locationName, bool useCelsius)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        JsonElement cur = root.GetProperty("current");

        float temp = ReadSingle(cur, "temperature_2m", 0f);
        float feels = ReadSingle(cur, "apparent_temperature", temp);
        int humidity = ReadInt32(cur, "relative_humidity_2m", 0);
        float wind = ReadSingle(cur, "wind_speed_10m", 0f);
        int code = ReadInt32(cur, "weather_code", 0);

        List<WeatherForecastDay> days = [];
        if (root.TryGetProperty("daily", out JsonElement daily)
            && daily.TryGetProperty("time", out JsonElement times) && times.ValueKind == JsonValueKind.Array
            && daily.TryGetProperty("weather_code", out JsonElement codes) && codes.ValueKind == JsonValueKind.Array
            && daily.TryGetProperty("temperature_2m_min", out JsonElement mins) && mins.ValueKind == JsonValueKind.Array
            && daily.TryGetProperty("temperature_2m_max", out JsonElement maxs) && maxs.ValueKind == JsonValueKind.Array)
        {
            int count = Math.Min(3, times.GetArrayLength());
            for (int i = 0; i < count; i++)
            {
                string? rawDate = times[i].ValueKind == JsonValueKind.String ? times[i].GetString() : null;
                DateOnly date = DateOnly.TryParse(rawDate, CultureInfo.InvariantCulture, out DateOnly parsedDate)
                    ? parsedDate
                    : DateOnly.FromDateTime(DateTime.Today.AddDays(i));
                int dCode = i < codes.GetArrayLength() && codes[i].ValueKind == JsonValueKind.Number ? codes[i].GetInt32() : code;
                float dMin = i < mins.GetArrayLength() && mins[i].ValueKind == JsonValueKind.Number ? mins[i].GetSingle() : temp;
                float dMax = i < maxs.GetArrayLength() && maxs[i].ValueKind == JsonValueKind.Number ? maxs[i].GetSingle() : temp;
                days.Add(new WeatherForecastDay(date, dCode, dMin, dMax));
            }
        }

        return new WeatherSnapshot(true, locationName, temp, feels, humidity, wind, code, useCelsius, days, DateTimeOffset.UtcNow, null);
    }

    private static float ReadSingle(JsonElement obj, string propertyName, float fallback) =>
        obj.TryGetProperty(propertyName, out JsonElement el) && el.ValueKind == JsonValueKind.Number ? el.GetSingle() : fallback;

    private static int ReadInt32(JsonElement obj, string propertyName, int fallback) =>
        obj.TryGetProperty(propertyName, out JsonElement el) && el.ValueKind == JsonValueKind.Number ? el.GetInt32() : fallback;

    private void ScheduleTimer()
    {
        lock (_gate)
        {
            if (_disposed || !_started || _suspended)
            {
                _ = _refreshTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                return;
            }

            TimeSpan interval = TimeSpan.FromMinutes(_refreshMinutes);
            _ = _refreshTimer.Change(interval, interval);
        }
    }

    private void LoadCacheSafe()
    {
        try
        {
            if (!File.Exists(_cachePath))
            {
                return;
            }

            string json = File.ReadAllText(_cachePath);
            WeatherSnapshot? cached = JsonSerializer.Deserialize<WeatherSnapshot>(json, JsonOptions);
            if (cached is { HasData: true })
            {
                lock (_gate)
                {
                    _current = cached;
                }
            }
        }
        catch (IOException)
        {
            // Ignore unreadable cache.
        }
        catch (JsonException)
        {
            // Ignore corrupt cache.
        }
        catch (UnauthorizedAccessException)
        {
            // Ignore access error.
        }
    }

    private void SaveCacheSafe(WeatherSnapshot snapshot)
    {
        try
        {
            string? dir = Path.GetDirectoryName(_cachePath);
            if (!string.IsNullOrEmpty(dir))
            {
                _ = Directory.CreateDirectory(dir);
            }

            string tmp = _cachePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(snapshot, JsonOptions));
            File.Move(tmp, _cachePath, overwrite: true);
        }
        catch (IOException)
        {
            // Best-effort cache write.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cache write.
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        _refreshTimer.Dispose();
        _httpClient.Dispose();
    }
}
