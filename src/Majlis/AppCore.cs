using System.Diagnostics;
using Microsoft.Win32;

namespace Majlis;

public sealed class AppCore : IDisposable
{
    public const string Host = "majlis.local";
    public Store Store { get; } = new();
    internal StaWorker Sta { get; } = new("Majlis.STA");
    internal IconService Icons { get; }
    public List<LauncherInfo> Launchers { get; private set; } = new();
    public string? SteamPath { get; private set; }
    public DateTime LastScan { get; private set; }
    readonly SemaphoreSlim _scanLock = new(1, 1);

    /// <summary>Raised (off the UI thread) when games changed without a scan the UI asked for: names arrived, a download moved on.</summary>
    public event Action? Changed;
    public SteamAppNames SteamNames { get; }

    public AppCore()
    {
        Icons = new IconService(Store.CacheDir, Sta);
        SteamNames = new SteamAppNames(Store.DataDir);
        FirstRun();
    }

    void FirstRun()
    {
        if (Store.Data.FirstRunDone) return;
        Store.Data.FirstRunDone = true;
        // A desktop folder full of game shortcuts is exactly what a custom launcher is for.
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        foreach (var name in new[] { "ألعاب", "Games", "games" })
        {
            var dir = Path.Combine(desktop, name);
            if (!Directory.Exists(dir)) continue;
            Store.Data.CustomLaunchers.Add(new CustomLauncher
            {
                Id = "c-" + Guid.NewGuid().ToString("N")[..8],
                Name = name == "ألعاب" ? "ألعاب سطح المكتب" : "Desktop games",
                Color = "#C9A36A",
                Folders = { dir },
            });
            break;
        }
        try { Store.Save(); } catch { }
    }

    public async Task<List<LauncherInfo>> ScanAsync()
    {
        await _scanLock.WaitAsync();
        try
        {
            var sw = Stopwatch.StartNew();
            var ctx = new ScanContext();
            var steam = await Task.Run(() => Safe("steam", () => SteamScanner.Scan(ctx)));
            SteamPath = ctx.SteamPath;
            var others = Majlis.Launchers.Builtins.Where(b => b.id is not ("steam" or DriveScanner.Id))
                .Select(b => Task.Run(() => Safe(b.id, () => Majlis.Launchers.ScannerFor(b.id)(ctx)))).ToList();
            var customs = Store.Data.CustomLaunchers.ToList()
                .Select(c => Task.Run(() => SafeCustom(c))).ToList();
            var result = new List<LauncherInfo> { steam };
            result.AddRange(await Task.WhenAll(others));
            result.AddRange(await Task.WhenAll(customs));
            // Drive folders last: anything a launcher or a shortcut already covers is left out.
            var taken = result.SelectMany(l => l.Games).SelectMany(g => new[] { g.InstallDir, g.WorkingDir, Path.GetDirectoryName(g.LaunchTarget) })
                .Where(p => !string.IsNullOrWhiteSpace(p) && Path.IsPathFullyQualified(p!)).Select(p => p!).ToList();
            var drives = await Task.Run(() => Safe(DriveScanner.Id, () => DriveScanner.Scan(ctx, taken)));
            result.Insert(Math.Min(result.Count, Majlis.Launchers.Builtins.Length - 1), drives);
            RepairBrokenShortcuts(result, drives);
            try { AddSteamNotInstalled(steam); } catch (Exception e) { Store.Log("steam owned list failed: " + e.Message); }
            Launchers = result;
            LastScan = DateTime.Now;
            Store.Log($"scan {sw.ElapsedMilliseconds}ms: " + string.Join(", ", result.Select(l => $"{l.Id}={(l.Installed ? l.Games.Count.ToString() : "-")}")));
            return result;
        }
        finally { _scanLock.Release(); }
    }

    /// <summary>
    /// A shortcut whose game was moved to another folder or drive is pointed at the exe the drive scan
    /// found with the same file name. The shortcut file itself is left as it is.
    /// </summary>
    void RepairBrokenShortcuts(List<LauncherInfo> all, LauncherInfo drives)
    {
        var byName = drives.Games.GroupBy(g => Path.GetFileName(g.LaunchTarget), StringComparer.OrdinalIgnoreCase)
            .Where(x => x.Count() == 1).ToDictionary(x => x.Key, x => x.First(), StringComparer.OrdinalIgnoreCase);
        foreach (var g in all.Where(l => l != drives).SelectMany(l => l.Games).Where(g => g.BrokenTarget != null))
        {
            if (!byName.TryGetValue(Path.GetFileName(g.BrokenTarget!), out var found)) continue;
            Store.Log($"shortcut {g.Name}: {g.BrokenTarget} moved to {found.LaunchTarget}");
            g.LaunchTarget = found.LaunchTarget;
            g.LaunchArgs = g.BrokenArgs;
            g.WorkingDir = found.WorkingDir;
            g.InstallDir = found.InstallDir;
            g.IconSource ??= found.IconSource;
            if (g.IconSource == null || !File.Exists(g.IconSource) || g.IconSource.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                g.IconSource = found.IconSource;
            g.DedupeKey ??= found.DedupeKey;
        }
    }

    /// <summary>Games on the signed-in Steam account that are not on this PC, as not-installed entries.</summary>
    void AddSteamNotInstalled(LauncherInfo steam)
    {
        if (!steam.Installed || SteamPath == null) return;
        var have = steam.Games.Select(g => g.Id).ToHashSet();
        var apps = SteamLibrary.AccountApps(SteamPath, SteamLibrary.CurrentAccountId(SteamPath))
            .Where(a => !have.Contains("steam:" + a.id)).ToList();
        SteamNames.Fill(apps.Select(a => a.id), () => _ = RescanQuietly(), Store.Log);
        int before = steam.Games.Count;
        foreach (var (id, lastPlayed, _) in apps)
        {
            var info = SteamNames.Get(id);
            if (info is not { Type: 0 } || string.IsNullOrWhiteSpace(info.Name)) continue; // games only, once named
            var g = new Game
            {
                Id = "steam:" + id,
                LauncherId = "steam",
                Name = info.Name.Trim(),
                LaunchTarget = "steam://install/" + id,
                StoreUrl = "steam://store/" + id,
                DedupeKey = "steam:" + id,
                CoverUrl = $"https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/{id}/library_600x900.jpg",
                Installed = false,
                CanInstall = true,
            };
            (g.CoverPath, g.WidePath, g.HeroPath, g.LogoPath) = SteamScanner.FindArt(SteamPath, id);
            steam.Games.Add(g);
        }
        Store.Log($"steam account games not installed: {apps.Count} on record, {steam.Games.Count - before} shown");
    }

    async Task RescanQuietly()
    {
        try { await ScanAsync(); Changed?.Invoke(); } catch (Exception e) { Store.Log("rescan failed: " + e.Message); }
    }

    /// <summary>Reads the progress of the downloads going on. Returns the games whose percent moved,
    /// and whether one finished or vanished (then a full scan is due).</summary>
    public (List<(string id, int? download)> moved, bool finished) RefreshDownloads()
    {
        var moved = new List<(string, int?)>();
        bool finished = false;
        if (SteamPath == null) return (moved, false);
        foreach (var g in Launchers.SelectMany(l => l.Games).Where(g => g.Download != null && g.LauncherId == "steam").ToList())
        {
            var acf = SteamLibrary.FindManifest(SteamPath, g.Id["steam:".Length..]);
            VdfObject? st = null;
            try { if (acf != null) st = Vdf.Parse(File.ReadAllText(acf)).Obj("AppState"); } catch (IOException) { continue; }
            if (st == null) { finished = true; continue; }
            var (downloading, percent) = SteamLibrary.Progress(st, Path.GetDirectoryName(acf));
            if (!downloading) { finished = true; continue; }
            if (percent != g.Download) { g.Download = percent; moved.Add((g.Id, percent)); }
        }
        return (moved, finished);
    }

    public bool AnyDownloading => Launchers.Any(l => l.Games.Any(g => g.Download != null));

    /// <summary>Asks the game's launcher to download it.</summary>
    public async Task InstallGame(string id)
    {
        var g = FindGame(id) ?? throw new KeyNotFoundException("game");
        if (g.Installed || g.Download != null) throw new InvalidOperationException("already installed");
        if (g.LauncherId == "steam" && SteamPath != null)
        {
            await SteamLibrary.Install(SteamPath, id["steam:".Length..], g.Name, Store.Log);
            await ScanAsync();
            return;
        }
        Start(g.LaunchTarget, null, null);
    }

    /// <summary>Removes a game through its launcher. The game's files are deleted.</summary>
    public async Task UninstallGame(string id)
    {
        var g = FindGame(id) ?? throw new KeyNotFoundException("game");
        if (!g.CanUninstall || (!g.Installed && g.Download == null)) throw new InvalidOperationException("cannot remove");
        if (g.LauncherId == "steam" && SteamPath != null)
        {
            await SteamLibrary.Uninstall(SteamPath, id["steam:".Length..], Store.Log);
            await ScanAsync();
            return;
        }
        throw new InvalidOperationException("cannot remove");
    }

    LauncherInfo Safe(string id, Func<LauncherInfo> f)
    {
        try { return f(); }
        catch (Exception e)
        {
            Store.Log($"scanner {id} failed: {e}");
            var li = Majlis.Launchers.Make(id);
            li.Error = e.Message;
            return li;
        }
    }

    LauncherInfo SafeCustom(CustomLauncher c)
    {
        try { return CustomScanner.Scan(c, Sta, SteamPath); }
        catch (Exception e)
        {
            Store.Log($"custom {c.Name} failed: {e}");
            return new LauncherInfo { Id = c.Id, NameAr = c.Name, NameEn = c.Name, Color = c.Color, Kind = "custom", Installed = true, Error = e.Message };
        }
    }

    public Game? FindGame(string id) => Launchers.SelectMany(l => l.Games).FirstOrDefault(g => g.Id == id);
    public LauncherInfo? FindLauncher(string id) => Launchers.FirstOrDefault(l => l.Id == id);

    // ---------- state for the UI ----------

    static string? Img(string? path) =>
        string.IsNullOrWhiteSpace(path) ? null : $"https://{Host}/img?p={Uri.EscapeDataString(path)}";

    static string? IconUrl(string? src, int index) =>
        string.IsNullOrWhiteSpace(src) ? null : $"https://{Host}/icon?src={Uri.EscapeDataString(src)}&i={index}";

    public object BuildState()
    {
        var s = Store.Data.Settings;
        var order = s.LauncherOrder;
        var launchers = Launchers
            .Select((l, i) => (l, i))
            .OrderBy(x => order.IndexOf(x.l.Id) is var k && k >= 0 ? k : 1000 + x.i)
            .Select(x => x.l);
        return new
        {
            version = Application.ProductVersion.Split('+')[0],
            settings = s,
            dataDir = Store.DataDir,
            startWithWindows = IsStartupEnabled(),
            launchers = launchers.Select(l => new
            {
                id = l.Id,
                nameAr = l.NameAr,
                nameEn = l.NameEn,
                color = l.Color,
                kind = l.Kind,
                installed = l.Installed,
                canOpen = !string.IsNullOrWhiteSpace(l.LaunchTarget),
                icon = LauncherIcon(l),
                customLogo = PickedLogo(l) != null,
                supportsAccounts = l.SupportsAccounts,
                error = l.Error,
                warnings = l.Warnings,
                custom = l.Kind == "custom" ? Store.Data.CustomLaunchers.FirstOrDefault(c => c.Id == l.Id) : null,
                games = l.Games.Select(GameDto).ToList(),
            }).ToList(),
        };
    }

    string? PickedLogo(LauncherInfo l)
    {
        var p = l.Kind == "custom"
            ? Store.Data.CustomLaunchers.FirstOrDefault(c => c.Id == l.Id)?.Logo
            : Store.Data.Settings.LauncherLogos.GetValueOrDefault(l.Id);
        return Util.FileExists(p) ? p : null;
    }

    /// <summary>A picked image wins; then the program's own icon; then package art (Xbox).</summary>
    string? LauncherIcon(LauncherInfo l) =>
        Img(PickedLogo(l)) ?? IconUrl(l.IconSource, l.IconIndex) ?? Img(l.IconImage);

    object GameDto(Game g)
    {
        var m = Store.PeekMeta(g.Id);
        return new
        {
            id = g.Id,
            launcherId = g.LauncherId,
            name = m?.CustomName ?? g.Name,
            originalName = g.Name,
            cover = Img(Util.FileExists(m?.CustomCover) ? m!.CustomCover : g.CoverPath),
            customCover = Util.FileExists(m?.CustomCover),
            wide = Img(g.WidePath),
            hero = Img(g.HeroPath),
            logo = Img(g.LogoPath),
            coverRemote = g.CoverUrl,
            icon = IconUrl(g.IconSource, g.IconIndex) ?? Img(g.IconImage),
            favorite = m?.Favorite ?? false,
            hidden = m?.Hidden ?? false,
            lastPlayed = m?.LastPlayed ?? 0,
            playCount = m?.PlayCount ?? 0,
            hasFolder = Util.DirExists(g.InstallDir),
            hasStore = g.StoreUrl != null,
            dedupeKey = g.DedupeKey,
            installed = g.Installed,
            download = g.Download,
            canInstall = g.CanInstall,
            canUninstall = g.CanUninstall,
        };
    }

    // ---------- actions ----------

    public static void Start(string target, string? args, string? workingDir)
    {
        ProcessStartInfo psi;
        if (target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
            psi = new ProcessStartInfo("explorer.exe", target);
        else
        {
            psi = new ProcessStartInfo(target) { UseShellExecute = true };
            if (!string.IsNullOrWhiteSpace(args)) psi.Arguments = args;
            var wd = workingDir;
            if (wd == null && Path.IsPathRooted(target) && File.Exists(target)) wd = Path.GetDirectoryName(target);
            if (Util.DirExists(wd)) psi.WorkingDirectory = wd!;
        }
        Process.Start(psi);
    }

    public Game LaunchGame(string id)
    {
        var g = FindGame(id) ?? throw new KeyNotFoundException("game");
        if (!g.Installed) throw new InvalidOperationException(g.Download != null ? "still downloading" : "not installed");
        Start(g.LaunchTarget, g.LaunchArgs, g.WorkingDir);
        var m = Store.Meta(id);
        m.LastPlayed = Util.NowMs();
        m.PlayCount++;
        Store.Save();
        Store.Log($"launch {g.Id} -> {g.LaunchTarget} {g.LaunchArgs}");
        return g;
    }

    public void OpenLauncher(string id)
    {
        var l = FindLauncher(id) ?? throw new KeyNotFoundException("launcher");
        if (string.IsNullOrWhiteSpace(l.LaunchTarget)) throw new InvalidOperationException("no launcher program");
        Start(l.LaunchTarget, l.LaunchArgs, null);
    }

    public void OpenFolder(string gameId)
    {
        var g = FindGame(gameId) ?? throw new KeyNotFoundException("game");
        if (!Util.DirExists(g.InstallDir)) throw new DirectoryNotFoundException(g.InstallDir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{g.InstallDir}\""));
    }

    public void OpenStore(string gameId)
    {
        var g = FindGame(gameId) ?? throw new KeyNotFoundException("game");
        if (g.StoreUrl == null) throw new InvalidOperationException("no store page");
        Start(g.StoreUrl, null, null);
    }

    public string CreateDesktopShortcut(string gameId)
    {
        var g = FindGame(gameId) ?? throw new KeyNotFoundException("game");
        var name = Store.PeekMeta(gameId)?.CustomName ?? g.Name;
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, ' ');
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var lnk = Path.Combine(desktop, name.Trim() + ".lnk");
        var exe = Environment.ProcessPath!;
        string? icon = null; int idx = 0;
        if (Util.FileExists(g.IconSource) && Path.GetExtension(g.IconSource!).ToLowerInvariant() is ".exe" or ".ico" or ".dll")
        { icon = g.IconSource; idx = g.IconIndex; }
        Sta.Run(() => { ShellLink.Create(lnk, exe, $"--launch \"{gameId}\"", Path.GetDirectoryName(exe), icon ?? exe, idx); return 0; })
            .GetAwaiter().GetResult();
        return lnk;
    }

    public void SetMeta(string gameId, bool? favorite, bool? hidden, string? customName, bool resetName)
    {
        var m = Store.Meta(gameId);
        if (favorite.HasValue) m.Favorite = favorite.Value;
        if (hidden.HasValue) m.Hidden = hidden.Value;
        if (resetName) m.CustomName = null;
        else if (customName != null) m.CustomName = string.IsNullOrWhiteSpace(customName) ? null : customName.Trim();
        Store.Save();
    }

    // ---------- pictures the user picks ----------

    public static readonly string[] ImageExts = { ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp", ".ico" };
    string ImagesDir => Path.Combine(Store.DataDir, "images");

    /// <summary>Copies a picked picture into the data folder, so moving or deleting the original does not break it.</summary>
    public string ImportImage(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException(path);
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (!ImageExts.Contains(ext)) throw new InvalidDataException("not an image");
        if (IsOurImage(path)) return path;
        Directory.CreateDirectory(ImagesDir);
        var bytes = File.ReadAllBytes(path);
        var dest = Path.Combine(ImagesDir, Util.Hash(Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(bytes))) + ext);
        if (!File.Exists(dest)) File.WriteAllBytes(dest, bytes);
        return dest;
    }

    bool IsOurImage(string? p) =>
        p != null && Path.GetFullPath(p).StartsWith(Path.GetFullPath(ImagesDir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>Deletes a copied picture once nothing uses it any more.</summary>
    void ForgetImage(string? p)
    {
        if (!IsOurImage(p) || !File.Exists(p)) return;
        var d = Store.Data;
        bool used = d.Games.Values.Any(m => string.Equals(m.CustomCover, p, StringComparison.OrdinalIgnoreCase))
                    || d.CustomLaunchers.Any(c => string.Equals(c.Logo, p, StringComparison.OrdinalIgnoreCase))
                    || d.Settings.LauncherLogos.Values.Any(v => string.Equals(v, p, StringComparison.OrdinalIgnoreCase));
        if (!used) try { File.Delete(p!); } catch { }
    }

    /// <summary>Sets (path) or clears (null) a game's own cover.</summary>
    public void SetCover(string gameId, string? path)
    {
        var m = Store.Meta(gameId);
        var old = m.CustomCover;
        m.CustomCover = path == null ? null : ImportImage(path);
        Store.Save();
        if (old != m.CustomCover) ForgetImage(old);
    }

    /// <summary>Sets (path) or clears (null) a launcher's logo, built-in or custom.</summary>
    public void SetLauncherLogo(string launcherId, string? path)
    {
        var img = path == null ? null : ImportImage(path);
        string? old;
        var c = Store.Data.CustomLaunchers.FirstOrDefault(x => x.Id == launcherId);
        if (c != null) { old = c.Logo; c.Logo = img; }
        else
        {
            if (FindLauncher(launcherId) == null) throw new KeyNotFoundException("launcher");
            Store.Data.Settings.LauncherLogos.TryGetValue(launcherId, out old);
            if (img == null) Store.Data.Settings.LauncherLogos.Remove(launcherId);
            else Store.Data.Settings.LauncherLogos[launcherId] = img;
        }
        Store.Save();
        if (old != img) ForgetImage(old);
    }

    /// <summary>Saving a custom launcher: copy a newly picked logo in, drop the old one.</summary>
    public void PrepareCustomLauncher(CustomLauncher c, CustomLauncher? before)
    {
        if (!string.IsNullOrWhiteSpace(c.Logo) && File.Exists(c.Logo)) c.Logo = ImportImage(c.Logo);
        else c.Logo = null;
        if (before?.Logo != null && before.Logo != c.Logo) _pendingForget = before.Logo;
    }
    string? _pendingForget;
    public void AfterCustomLauncherSaved() { ForgetImage(_pendingForget); _pendingForget = null; }

    // ---------- start with Windows ----------

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool IsStartupEnabled()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        return k?.GetValue("Majlis") is string s && s.Contains(Environment.ProcessPath ?? "Majlis.exe", StringComparison.OrdinalIgnoreCase);
    }

    public static void SetStartup(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) k.SetValue("Majlis", $"\"{Environment.ProcessPath}\" --startup");
        else k.DeleteValue("Majlis", false);
    }

    public void Dispose() => Sta.Dispose();
}
