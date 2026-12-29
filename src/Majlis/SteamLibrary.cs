using System.Net.Http;
using System.Text.Json;
using Microsoft.Win32;

namespace Majlis;

/// <summary>
/// Steam games beyond the installed ones: the signed-in account's games that are not installed,
/// and installing or removing a game without a click in Steam.
///
/// Install: Steam is closed, an install record (appmanifest_ID.acf) asking for the game is written
/// into a library, and Steam is started again on the same account; Steam then downloads the game.
/// Remove: Steam is closed, the record and the game's folder are deleted, and Steam is started again.
/// </summary>
public static class SteamLibrary
{
    /// <summary>The 32-bit id of the account Steam is signed in to, or the one it signs in with next.</summary>
    public static long CurrentAccountId(string steamPath)
    {
        if (SteamAccounts.SteamRunning() && SteamAccounts.ActiveAccountId() is long a and > 0) return a;
        var cur = SteamAccounts.List(steamPath).FirstOrDefault(x => x.Current);
        return cur != null ? SteamAccounts.ToAccountId(cur.SteamId) : -1;
    }

    /// <summary>Games the account has on record (played at least once), from its localconfig.vdf.</summary>
    public static List<(string id, long lastPlayed, long playtime)> AccountApps(string steamPath, long accountId)
    {
        var list = new List<(string, long, long)>();
        var f = Path.Combine(steamPath, "userdata", accountId.ToString(), "config", "localconfig.vdf");
        if (accountId <= 0 || !File.Exists(f)) return list;
        var apps = Vdf.Parse(File.ReadAllText(f)).Obj("UserLocalConfigStore")?.Obj("Software")?.Obj("Valve")?.Obj("Steam")?.Obj("apps")
                   ?? Vdf.Parse(File.ReadAllText(f)).Obj("UserLocalConfigStore")?.Obj("Software")?.Obj("valve")?.Obj("Steam")?.Obj("apps");
        if (apps == null) return list;
        foreach (var (id, v) in apps.Items)
        {
            if (v is not VdfObject o || !id.All(char.IsDigit)) continue;
            long.TryParse(o.Str("LastPlayed"), out var lp);
            long.TryParse(o.Str("Playtime"), out var pt);
            if (lp > 0 || pt > 0) list.Add((id, lp, pt));
        }
        return list;
    }

    /// <summary>Steam reports the game it is running here; 0 when none.</summary>
    public static int RunningAppId()
    {
        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
        return k?.GetValue("RunningAppID") is int i ? i : 0;
    }

    /// <summary>The library with the most free space (where new games go).</summary>
    public static string BestLibrary(string steamPath)
    {
        string best = steamPath; long bestFree = -1;
        foreach (var lib in SteamScanner.Libraries(steamPath))
        {
            try
            {
                if (!Directory.Exists(Path.Combine(lib, "steamapps"))) continue;
                var free = new DriveInfo(Path.GetPathRoot(lib)!).AvailableFreeSpace;
                if (free > bestFree) { best = lib; bestFree = free; }
            }
            catch { }
        }
        return best;
    }

    public static string? FindManifest(string steamPath, string appId) =>
        SteamScanner.Libraries(steamPath).Select(l => Path.Combine(l, "steamapps", $"appmanifest_{appId}.acf")).FirstOrDefault(File.Exists);

    /// <summary>The install record Steam needs to download a game: state "update required", nothing on disk yet.</summary>
    public static string ManifestText(string appId, string name, string installDir) =>
        Vdf.Serialize(new VdfObject
        {
            Items =
            {
                new("AppState", new VdfObject
                {
                    Items =
                    {
                        new("appid", appId), new("Universe", "1"), new("name", name), new("StateFlags", "1026"),
                        new("installdir", installDir), new("LastUpdated", "0"), new("SizeOnDisk", "0"), new("buildid", "0"),
                        new("AutoUpdateBehavior", "0"), new("AllowOtherDownloadsWhileRunning", "0"),
                    },
                }),
            },
        });

    /// <summary>A folder name Steam can use; Steam keeps it for the game's files.</summary>
    public static string SafeFolder(string name)
    {
        var bad = Path.GetInvalidFileNameChars().Concat(new[] { '™', '®', '©' }).ToHashSet();
        var s = new string(name.Where(c => !bad.Contains(c)).ToArray()).Trim().TrimEnd('.');
        return s.Length > 0 ? s : "Game";
    }

    public sealed class BusyException(string message) : Exception(message);

    public static async Task Install(string steamPath, string appId, string name, Action<string>? log = null)
    {
        if (FindManifest(steamPath, appId) != null) throw new InvalidOperationException("already installed or downloading");
        await RestartAround(steamPath, () =>
        {
            var lib = BestLibrary(steamPath);
            var acf = Path.Combine(lib, "steamapps", $"appmanifest_{appId}.acf");
            File.WriteAllText(acf, ManifestText(appId, name, SafeFolder(name)));
            log?.Invoke($"steam install {appId}: record written to {lib}");
        }, log);
    }

    public static async Task Uninstall(string steamPath, string appId, Action<string>? log = null)
    {
        if (FindManifest(steamPath, appId) == null) throw new InvalidOperationException("not installed");
        await RestartAround(steamPath, () =>
        {
            foreach (var lib in SteamScanner.Libraries(steamPath))
            {
                var apps = Path.Combine(lib, "steamapps");
                var acf = Path.Combine(apps, $"appmanifest_{appId}.acf");
                if (!File.Exists(acf)) continue;
                var dir = Vdf.Parse(File.ReadAllText(acf)).Obj("AppState")?.Str("installdir");
                File.Delete(acf);
                // Only ever inside this library's own folders, and never the whole common folder.
                if (!string.IsNullOrWhiteSpace(dir) && dir.IndexOfAny(new[] { '\\', '/', ':' }) < 0 && dir.Trim('.').Length > 0)
                {
                    var game = Path.Combine(apps, "common", dir);
                    if (Directory.Exists(game)) Directory.Delete(game, true);
                }
                var dl = Path.Combine(apps, "downloading", appId);
                if (Directory.Exists(dl)) Directory.Delete(dl, true);
                foreach (var patch in Directory.EnumerateFiles(Path.Combine(apps, "downloading"), $"state_{appId}_*.patch").ToList())
                    File.Delete(patch);
                log?.Invoke($"steam uninstall {appId}: removed from {lib}");
            }
        }, log);
    }

    /// <summary>Closes Steam, runs <paramref name="whileClosed"/>, and starts Steam again on the same account.</summary>
    static async Task RestartAround(string steamPath, Action whileClosed, Action<string>? log)
    {
        if (RunningAppId() != 0) throw new BusyException("a Steam game is running");
        var account = SteamAccounts.List(steamPath).FirstOrDefault(a => a.Current)?.AccountName;
        await SteamAccounts.Shutdown(steamPath, log);
        whileClosed();
        if (account != null) await SteamAccounts.SwitchTo(steamPath, account, log, waitSeconds: 0);
        else SteamAccounts.Start(steamPath);
    }

    /// <summary>Download progress from an install record: (downloading, percent).
    /// percent is 1–99 when Steam has written how far it is, 0 while the game waits in Steam's queue,
    /// and -1 once Steam is downloading but has not said how far (it writes its byte counts only now and then,
    /// and it sets aside the game's full size on disk at the start, so the folder size says nothing).</summary>
    public static (bool downloading, int percent) Progress(VdfObject state, string? steamapps = null)
    {
        long.TryParse(state.Str("StateFlags"), out var flags);
        long.TryParse(state.Str("BytesDownloaded"), out var done);
        long.TryParse(state.Str("BytesToDownload"), out var total);
        bool installed = (flags & 4) != 0;
        bool busy = (flags & (2 | 1024 | 1048576)) != 0 && !installed;
        if (!busy) return (false, total > 0 && done >= total ? 100 : 0);
        if (total > 0 && done > 0) return (true, (int)Math.Clamp(done * 100 / total, 1, 99));
        bool started = steamapps != null && state.Str("appid") is { } id && Directory.Exists(Path.Combine(steamapps, "downloading", id));
        return (true, started ? -1 : 0);
    }
}

/// <summary>Names and kinds of Steam apps, kept on disk and filled in from Steam's public store service.</summary>
public sealed class SteamAppNames
{
    public sealed record Info(string Name, int Type);
    readonly string _file;
    readonly Dictionary<string, Info> _map;
    readonly object _lock = new();
    Task? _fetch;

    public SteamAppNames(string dataDir)
    {
        _file = Path.Combine(dataDir, "steam-apps.json");
        try { _map = JsonSerializer.Deserialize<Dictionary<string, Info>>(File.ReadAllText(_file)) ?? new(); }
        catch { _map = new(); }
    }

    public Info? Get(string id) { lock (_lock) return _map.GetValueOrDefault(id); }

    /// <summary>The lookup running now, if any (tests wait for it).</summary>
    public Task Pending => _fetch ?? Task.CompletedTask;

    /// <summary>Looks up the ids it does not know yet, in the background. Calls <paramref name="done"/> if any were added.</summary>
    public void Fill(IEnumerable<string> ids, Action done, Action<string>? log)
    {
        List<string> missing;
        lock (_lock) missing = ids.Where(i => !_map.ContainsKey(i)).Distinct().ToList();
        if (missing.Count == 0 || _fetch is { IsCompleted: false }) return;
        _fetch = Task.Run(async () =>
        {
            int added = 0;
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Majlis/1.0");
            foreach (var chunk in missing.Chunk(100))
            {
                try
                {
                    var input = JsonSerializer.Serialize(new
                    {
                        ids = chunk.Select(i => new { appid = int.Parse(i) }),
                        context = new { language = "english", country_code = "US" },
                    });
                    var json = await http.GetStringAsync("https://api.steampowered.com/IStoreBrowseService/GetItems/v1/?input_json=" + Uri.EscapeDataString(input));
                    using var doc = JsonDocument.Parse(json);
                    if (!doc.RootElement.TryGetProperty("response", out var r) || !r.TryGetProperty("store_items", out var items)) continue;
                    lock (_lock)
                    {
                        foreach (var it in items.EnumerateArray())
                        {
                            var id = it.TryGetProperty("appid", out var a) ? a.GetInt64().ToString() : null;
                            var name = it.TryGetProperty("name", out var n) ? n.GetString() : null;
                            int type = it.TryGetProperty("type", out var t) && t.TryGetInt32(out var tv) ? tv : -1;
                            if (id == null) continue;
                            _map[id] = new Info(name ?? "", string.IsNullOrWhiteSpace(name) ? -1 : type);
                            added++;
                        }
                        // Ids the store does not answer for (removed from sale): remember, so they are not asked again.
                        foreach (var i in chunk) _map.TryAdd(i, new Info("", -1));
                    }
                }
                catch (Exception e) { log?.Invoke("steam names: " + e.Message); }
            }
            lock (_lock)
            {
                try { File.WriteAllText(_file, JsonSerializer.Serialize(_map)); } catch { }
            }
            log?.Invoke($"steam names: {added} added");
            if (added > 0) done();
        });
    }
}
