using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CliampMini;

public record RadioStation(string Name, string Url);

public sealed class CliampClient : IAsyncDisposable
{
    private readonly string _exePath;
    private readonly string _configDir;
    private readonly string _socketPath;
    private Socket? _socket;
    private StreamReader? _reader;
    private StreamWriter? _writer;
    private Process? _daemonProcess;
    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private int _reqId;

    public CliampClient()
    {
        _exePath = Path.Combine(AppContext.BaseDirectory, "cliamp", "cliamp.exe");
        _configDir = ResolveCliampConfigDir();
        Directory.CreateDirectory(_configDir);
        _socketPath = Path.Combine(_configDir, "cliamp.sock");
    }

    private static string ResolveCliampConfigDir()
    {
        var envConfig = Environment.GetEnvironmentVariable("CLIAMP_CONFIG_DIR");
        if (!string.IsNullOrWhiteSpace(envConfig))
            return envConfig;

        var dotConfig = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".config", "cliamp");

        var appData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "cliamp");

        // Выбираем ту папку, где реально лежат конфиги/избранное
        if (File.Exists(Path.Combine(dotConfig, "radio_favorites.toml")) ||
            File.Exists(Path.Combine(dotConfig, "favorites.toml")) ||
            File.Exists(Path.Combine(dotConfig, "config.toml")))
            return dotConfig;

        if (File.Exists(Path.Combine(appData, "radio_favorites.toml")) ||
            File.Exists(Path.Combine(appData, "favorites.toml")) ||
            File.Exists(Path.Combine(appData, "config.toml")))
            return appData;

        return Directory.Exists(dotConfig) ? dotConfig : appData;
    }

    public async Task EnsureStartedAndConnectAsync(CancellationToken ct = default)
    {
        if (!File.Exists(_exePath))
            throw new FileNotFoundException($"Не найден бинарник плеера: {_exePath}");

        if (!File.Exists(_socketPath) || !await TryConnectAsync(ct))
        {
            if (File.Exists(_socketPath))
                try { File.Delete(_socketPath); } catch { }

            var startInfo = new ProcessStartInfo
            {
                FileName = _exePath,
                Arguments = "--daemon",
                WorkingDirectory = Path.GetDirectoryName(_exePath),
                UseShellExecute = false,
                CreateNoWindow = true
            };

            _daemonProcess = Process.Start(startInfo);

            for (int i = 0; i < 30; i++)
            {
                await Task.Delay(100, ct);
                if (await TryConnectAsync(ct))
                    return;
            }
            throw new TimeoutException("Не удалось дождаться запуска cliamp --daemon.");
        }
    }

    private async Task<bool> TryConnectAsync(CancellationToken ct)
    {
        try
        {
            var sock = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await sock.ConnectAsync(new UnixDomainSocketEndPoint(_socketPath), ct);
            var stream = new NetworkStream(sock, ownsSocket: true);
            _socket = sock;
            _reader = new StreamReader(stream, Encoding.UTF8);
            _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task<List<RadioStation>> GetFavoriteStationsAsync()
    {
        var result = new List<RadioStation>();

        // 1. Читаем локальные TOML-файлы из _configDir (самый быстрый и надёжный путь)
        ParseTomlStations(Path.Combine(_configDir, "radio_favorites.toml"), result);
        ParseTomlStations(Path.Combine(_configDir, "favorites.toml"), result);

        if (result.Count > 0)
            return result;

        // 2. Если на диске пусто — запрашиваем у провайдера radio через IPC V2 с ожиданием Job
        using var plDoc = await SubmitAndWaitJobAsync("provider.playlists", new { provider = "radio" });
        string? favPlaylistId = ExtractFavoritePlaylistId(plDoc);

        if (!string.IsNullOrEmpty(favPlaylistId))
        {
            using var trDoc = await SubmitAndWaitJobAsync("provider.tracks", new { provider = "radio", playlist_id = favPlaylistId });
            ExtractTracksFromJson(trDoc, result);
        }

        return result;
    }

    public List<RadioStation> LoadFavoriteStations()
    {
        var result = new List<RadioStation>();

        var candidateDirs = new[]
        {
        _configDir,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "cliamp"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "cliamp"),
        Path.Combine(AppContext.BaseDirectory, "cliamp", "config")
    }.Distinct();

        var nameRx = new Regex(@"^\s*(?:name|title)\s*=\s*(?:""([^""]*)""|'([^']*)')", RegexOptions.Multiline);
        var urlRx = new Regex(@"^\s*url\s*=\s*(?:""([^""]*)""|'([^']*)')", RegexOptions.Multiline);

        foreach (var dir in candidateDirs)
        {
            foreach (var fileName in new[] { "radio_favorites.toml", "favorites.toml" })
            {
                var filePath = Path.Combine(dir, fileName);
                if (!File.Exists(filePath)) continue;

                var content = File.ReadAllText(filePath, Encoding.UTF8);
                var blocks = Regex.Split(content, @"\[\[(?:station|entry)\]\]");

                foreach (var block in blocks)
                {
                    var urlMatch = urlRx.Match(block);
                    if (!urlMatch.Success) continue;

                    string url = (urlMatch.Groups[1].Success ? urlMatch.Groups[1].Value : urlMatch.Groups[2].Value).Trim();
                    if (string.IsNullOrWhiteSpace(url)) continue;

                    var nameMatch = nameRx.Match(block);
                    string rawName = nameMatch.Success
                        ? (nameMatch.Groups[1].Success ? nameMatch.Groups[1].Value : nameMatch.Groups[2].Value)
                        : url;

                    string cleanName;
                    try { cleanName = Regex.Unescape(rawName).Trim(); }
                    catch { cleanName = rawName.Trim(); }

                    if (!result.Any(s => s.Url == url))
                        result.Add(new RadioStation(cleanName, url));
                }
            }
        }

        return result;
    }

    private async Task<JsonDocument?> SubmitAndWaitJobAsync(string operation, object @params)
    {
        using var submitDoc = await SendAsync(new
        {
            version = 2,
            id = NextId(),
            method = "operation.submit",
            operation,
            @params
        });

        if (submitDoc == null) return null;
        var root = submitDoc.RootElement;

        // Если операция выполнилась мгновенно или вернула job
        if (!root.TryGetProperty("job", out var jobEl) || !jobEl.TryGetProperty("id", out var jobIdEl))
            return null;

        string jobId = jobIdEl.GetString() ?? "";
        for (int i = 0; i < 30; i++)
        {
            await Task.Delay(50);
            var jobDoc = await SendAsync(new
            {
                version = 2,
                id = NextId(),
                method = "job.get",
                job_id = jobId
            });

            if (jobDoc == null) break;
            if (jobDoc.RootElement.TryGetProperty("job", out var curJob) &&
                curJob.TryGetProperty("state", out var stEl))
            {
                string state = stEl.GetString() ?? "";
                if (state == "succeeded")
                    return jobDoc;
                if (state is "failed" or "canceled")
                {
                    jobDoc.Dispose();
                    return null;
                }
            }
            jobDoc.Dispose();
        }
        return null;
    }

    private static string? ExtractFavoritePlaylistId(JsonDocument? doc)
    {
        if (doc == null) return null;
        var root = doc.RootElement;
        if (root.TryGetProperty("job", out var job) && job.TryGetProperty("result", out var res))
            root = res;
        else if (root.TryGetProperty("result", out var r))
            root = r;

        JsonElement list = default;
        if (root.ValueKind == JsonValueKind.Array) list = root;
        else if (root.TryGetProperty("playlists", out var p)) list = p;
        else if (root.TryGetProperty("items", out var it)) list = it;

        if (list.ValueKind != JsonValueKind.Array) return null;

        foreach (var item in list.EnumerateArray())
        {
            string id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
            string name = item.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";

            if (id.StartsWith("f:", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Favorite", StringComparison.OrdinalIgnoreCase))
            {
                return id;
            }
        }
        return null;
    }

    private static void ExtractTracksFromJson(JsonDocument? doc, List<RadioStation> target)
    {
        if (doc == null) return;
        var root = doc.RootElement;
        if (root.TryGetProperty("job", out var job) && job.TryGetProperty("result", out var res))
            root = res;
        else if (root.TryGetProperty("result", out var r))
            root = r;

        JsonElement list = default;
        if (root.ValueKind == JsonValueKind.Array) list = root;
        else if (root.TryGetProperty("tracks", out var t)) list = t;
        else if (root.TryGetProperty("items", out var it)) list = it;

        if (list.ValueKind != JsonValueKind.Array) return;

        foreach (var item in list.EnumerateArray())
        {
            string? url = item.TryGetProperty("url", out var uEl) ? uEl.GetString() : null;
            string? name = item.TryGetProperty("title", out var tEl) ? tEl.GetString()
                         : item.TryGetProperty("name", out var nEl) ? nEl.GetString() : null;

            if (!string.IsNullOrWhiteSpace(url))
                target.Add(new RadioStation(name ?? url, url));
        }
    }

    private static void ParseTomlStations(string filePath, List<RadioStation> target)
    {
        if (!File.Exists(filePath)) return;

        var content = File.ReadAllText(filePath, Encoding.UTF8);
        var blocks = Regex.Split(content, @"\[\[(?:station|entry)\]\]");

        // Поддерживаем и двойные "...", и одинарные '...' кавычки в TOML
        var nameRx = new Regex(@"^\s*(?:name|title)\s*=\s*(?:""([^""]*)""|'([^']*)')", RegexOptions.Multiline);
        var urlRx = new Regex(@"^\s*url\s*=\s*(?:""([^""]*)""|'([^']*)')", RegexOptions.Multiline);

        foreach (var block in blocks)
        {
            var urlMatch = urlRx.Match(block);
            if (!urlMatch.Success) continue;

            string url = urlMatch.Groups[1].Success ? urlMatch.Groups[1].Value : urlMatch.Groups[2].Value;
            if (string.IsNullOrWhiteSpace(url)) continue;

            var nameMatch = nameRx.Match(block);
            string name = nameMatch.Success
                ? (nameMatch.Groups[1].Success ? nameMatch.Groups[1].Value : nameMatch.Groups[2].Value)
                : url;

            if (!target.Any(s => s.Url == url))
                target.Add(new RadioStation(name, url));
        }
    }

    public async Task TogglePlayPauseAsync() =>
        await SendAsync(new { version = 2, id = NextId(), method = "operation.submit", operation = "toggle", @params = new { } });

    public async Task PlayUrlAsync(string url)
    {
        await SendAsync(new
        {
            version = 2,
            id = NextId(),
            method = "operation.submit",
            operation = "url.load",
            @params = new { path = url, play = true }
        });
    }

    public async Task<(bool IsPlaying, string Title)> GetStateAsync()
    {
        using var doc = await SendAsync(new { version = 2, id = NextId(), method = "state.get" });
        if (doc == null) return (false, "Нет связи");

        var root = doc.RootElement;
        if (!root.TryGetProperty("snapshot", out var res) && !root.TryGetProperty("result", out res))
            return (false, "Ожидание...");

        // В V2 snapshot поле называется "state" (в старых версиях могло быть "playback_state")
        string state = res.TryGetProperty("state", out var st) ? st.GetString() ?? ""
                     : res.TryGetProperty("playback_state", out var pst) ? pst.GetString() ?? "" : "";
        bool isPlaying = state.Equals("playing", StringComparison.OrdinalIgnoreCase);

        string title = "Остановлено";
        if (res.TryGetProperty("track", out var tr) && tr.ValueKind == JsonValueKind.Object)
        {
            if (tr.TryGetProperty("title", out var t) && !string.IsNullOrWhiteSpace(t.GetString()))
                title = t.GetString()!;
            else if (tr.TryGetProperty("name", out var n) && !string.IsNullOrWhiteSpace(n.GetString()))
                title = n.GetString()!;
        }

        return (isPlaying, title);
    }

    public async Task<double[]> GetSpectrumAsync()
    {
        using var doc = await SendAsync(new { version = 2, id = NextId(), method = "spectrum.get" });
        if (doc == null) return Array.Empty<double>();

        var root = doc.RootElement;
        JsonElement target = root.TryGetProperty("result", out var r) ? r : root;

        if (target.TryGetProperty("bands", out var bands) && bands.ValueKind == JsonValueKind.Array)
        {
            var arr = new double[bands.GetArrayLength()];
            int i = 0;
            foreach (var item in bands.EnumerateArray())
                arr[i++] = item.GetDouble();
            return arr;
        }
        return Array.Empty<double>();
    }

    private async Task<JsonDocument?> SendAsync(object payload)
    {
        if (_writer == null || _reader == null) return null;

        await _ioLock.WaitAsync();
        try
        {
            var json = JsonSerializer.Serialize(payload);
            await _writer.WriteLineAsync(json);

            var line = await _reader.ReadLineAsync();
            return line != null ? JsonDocument.Parse(line) : null;
        }
        catch
        {
            return null;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    private string NextId() => Interlocked.Increment(ref _reqId).ToString();

    public void Shutdown()
    {
        try
        {
            // Пробуем остановить воспроизведение через IPC перед закрытием сокета
            if (_writer != null)
            {
                var stopJson = JsonSerializer.Serialize(new
                {
                    version = 2,
                    id = NextId(),
                    method = "operation.submit",
                    operation = "stop",
                    @params = new { }
                });
                _writer.WriteLine(stopJson);
                _writer.Flush();
            }
        }
        catch { }

        try { _writer?.Dispose(); } catch { }
        try { _reader?.Dispose(); } catch { }
        try { _socket?.Dispose(); } catch { }

        try
        {
            if (_daemonProcess is { HasExited: false })
            {
                _daemonProcess.Kill(entireProcessTree: true);
                _daemonProcess.WaitForExit(1500);
            }
        }
        catch { }

        // Если нужно, чтобы при закрытии мини-плеера гарантированно гасился любой запущенный cliamp.exe:
        try
        {
            foreach (var proc in Process.GetProcessesByName("cliamp"))
            {
                try
                {
                    if (!proc.HasExited)
                    {
                        proc.Kill(entireProcessTree: true);
                        proc.WaitForExit(1000);
                    }
                }
                catch { }
                finally { proc.Dispose(); }
            }
        }
        catch { }
    }

    public async ValueTask DisposeAsync()
    {
        _writer?.Dispose();
        _reader?.Dispose();
        _socket?.Dispose();

        if (_daemonProcess is { HasExited: false })
        {
            try { _daemonProcess.Kill(); } catch { }
        }
        await Task.CompletedTask;
    }
}