using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;

namespace Majlis;

public sealed class ScanContext
{
    public Lazy<List<UninstallEntry>> Uninstall { get; } = new(Majlis.Uninstall.ReadAll);
    public string? SteamPath { get; set; }

    public UninstallEntry? UninstallByKey(string key) =>
        Uninstall.Value.FirstOrDefault(u => string.Equals(u.KeyName, key, StringComparison.OrdinalIgnoreCase));
}

static class Launchers
{
    public static readonly (string id, string ar, string en, string color)[] Builtins =
    {
        ("steam", "ستيم", "Steam", "#6FA3CF"),
        ("epic", "إبيك قيمز", "Epic Games", "#D8D2C6"),
        ("xbox", "إكس بوكس", "Xbox", "#79B84E"),
        ("ea", "إي إيه", "EA app", "#E0574F"),
        ("ubisoft", "يوبيسوفت", "Ubisoft Connect", "#5A8FE0"),
        ("gog", "جي أو جي", "GOG Galaxy", "#A06BD0"),
        ("battlenet", "باتل نت", "Battle.net", "#3E9FE0"),
        ("riot", "رايوت", "Riot Games", "#E04A4F"),
        ("rockstar", "روكستار", "Rockstar Games", "#E9B949"),
        ("amazon", "أمازون قيمز", "Amazon Games", "#E39A4C"),
        ("drives", "ألعاب الأقراص", "Drive games", "#B39A78"),
    };

    public static LauncherInfo Make(string id)
    {
        var b = Builtins.First(x => x.id == id);
        return new LauncherInfo { Id = id, NameAr = b.ar, NameEn = b.en, Color = b.color };
    }

    public static Func<ScanContext, LauncherInfo> ScannerFor(string id) => id switch
    {
        "steam" => SteamScanner.Scan,
        "epic" => EpicScanner.Scan,
        "xbox" => XboxScanner.Scan,
        "ea" => OtherScanners.Ea,
        "ubisoft" => OtherScanners.Ubisoft,
        "gog" => OtherScanners.Gog,
        "battlenet" => OtherScanners.BattleNet,
        "riot" => OtherScanners.Riot,
        "rockstar" => OtherScanners.Rockstar,
        "amazon" => OtherScanners.Amazon,
        "drives" => DriveScanner.Scan,
        _ => throw new ArgumentException(id),
    };

    static readonly string CommonData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
    public static string ProgramData => CommonData;
}

static class SteamScanner
{
    public static string? FindSteamPath()
    {
        var p = Reg.Str(RegistryHive.CurrentUser, @"Software\Valve\Steam", "SteamPath")
                ?? Reg.Str(RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath")
                ?? Reg.Str(RegistryHive.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath", RegistryView.Registry32);
        if (p != null)
        {
            p = Util.NormPath(p);
            if (Directory.Exists(p)) return p;
        }
        var d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
        return Directory.Exists(d) ? d : null;
    }

    // Steamworks Common Redistributables; tools like Proton are caught by name below.
    static readonly HashSet<string> ExcludedIds = new() { "228980" };

    static bool Excluded(string id, string name) =>
        ExcludedIds.Contains(id)
        || name.StartsWith("Steamworks Common", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Proton", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Steam Linux Runtime", StringComparison.OrdinalIgnoreCase);

    public static List<string> Libraries(string steamPath)
    {
        var libs = new List<string> { steamPath };
        var lf = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(lf)) return libs;
        var root = Vdf.Parse(File.ReadAllText(lf));
        var obj = root.Obj("libraryfolders");
        if (obj == null) return libs;
        foreach (var (k, v) in obj.Items)
        {
            string? path = v is VdfObject o ? o.Str("path") : (int.TryParse(k, out _) ? v as string : null);
            if (string.IsNullOrWhiteSpace(path)) continue;
            var n = Util.NormPath(path);
            if (!libs.Any(l => l.Equals(n, StringComparison.OrdinalIgnoreCase))) libs.Add(n);
        }
        return libs;
    }

    public static LauncherInfo Scan(ScanContext ctx)
    {
        var li = Launchers.Make("steam");
        var sp = ctx.SteamPath ?? FindSteamPath();
        if (sp == null) return li;
        ctx.SteamPath = sp;
        li.Installed = true;
        li.LaunchTarget = Path.Combine(sp, "steam.exe");
        li.IconSource = li.LaunchTarget;
        li.SupportsAccounts = true;

        var seen = new HashSet<string>();
        foreach (var lib in Libraries(sp))
        {
            var dir = Path.Combine(lib, "steamapps");
            if (!Directory.Exists(dir))
            {
                if (!lib.Equals(sp, StringComparison.OrdinalIgnoreCase)) li.Warnings.Add(lib);
                continue;
            }
            foreach (var acf in Directory.EnumerateFiles(dir, "appmanifest_*.acf"))
            {
                try
                {
                    var st = Vdf.Parse(File.ReadAllText(acf)).Obj("AppState");
                    if (st == null) continue;
                    var id = st.Str("appid");
                    var name = st.Str("name");
                    if (id == null || string.IsNullOrWhiteSpace(name) || Excluded(id, name) || !seen.Add(id)) continue;
                    var installdir = st.Str("installdir");
                    var full = installdir != null ? Path.Combine(dir, "common", installdir) : null;
                    long.TryParse(st.Str("StateFlags"), out var flags);
                    var (downloading, percent) = SteamLibrary.Progress(st, dir);
                    bool installed = (flags & 4) != 0 || (!downloading && Util.DirExists(full));
                    if (!installed && !downloading) continue;

                    var g = new Game
                    {
                        Id = "steam:" + id,
                        LauncherId = "steam",
                        Name = name.Trim(),
                        LaunchTarget = "steam://rungameid/" + id,
                        InstallDir = Util.DirExists(full) ? full : null,
                        StoreUrl = "steam://store/" + id,
                        DedupeKey = "steam:" + id,
                        CoverUrl = $"https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/{id}/library_600x900.jpg",
                        Installed = !downloading,
                        Download = downloading ? percent : null,
                        CanUninstall = true,
                    };
                    (g.CoverPath, g.WidePath, g.HeroPath, g.LogoPath) = FindArt(sp, id);
                    var un = ctx.UninstallByKey("Steam App " + id);
                    var (ip, ii) = Util.SplitIcon(un?.DisplayIcon);
                    if (Util.FileExists(ip)) { g.IconSource = ip; g.IconIndex = ii; }
                    li.Games.Add(g);
                }
                catch { }
            }
        }
        return li;
    }

    public static (string? portrait, string? wide, string? hero, string? logo) FindArt(string steamPath, string appId)
    {
        var lc = Path.Combine(steamPath, "appcache", "librarycache");
        var dir = Path.Combine(lc, appId);
        string? portrait = Util.FirstExisting(
            Path.Combine(dir, "library_600x900_2x.jpg"),
            Path.Combine(dir, "library_600x900.jpg"),
            Path.Combine(lc, appId + "_library_600x900_2x.jpg"),
            Path.Combine(lc, appId + "_library_600x900.jpg"));
        string? wide = Util.FirstExisting(
            Path.Combine(dir, "header.jpg"),
            Path.Combine(lc, appId + "_header.jpg"),
            Path.Combine(dir, "library_hero.jpg"),
            Path.Combine(lc, appId + "_library_hero.jpg"));
        string? hero = Util.FirstExisting(Path.Combine(dir, "library_hero.jpg"), Path.Combine(lc, appId + "_library_hero.jpg"));
        string? logo = Util.FirstExisting(Path.Combine(dir, "logo.png"), Path.Combine(lc, appId + "_logo.png"));
        if ((portrait == null || wide == null || hero == null || logo == null) && Directory.Exists(dir))
        {
            try
            {
                // Newer Steam keeps art in hash-named subfolders: <hash>\library_capsule.jpg (300x450) etc.
                var files = Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories)
                    .Where(f => f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                    .Where(f => !Path.GetFileNameWithoutExtension(f).EndsWith("_blur", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(File.GetLastWriteTimeUtc).ToList();
                string? Pick(params string[] prefixes) => prefixes
                    .Select(p => files.FirstOrDefault(f => Path.GetFileName(f).StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                    .FirstOrDefault(f => f != null);
                portrait ??= Pick("library_600x900", "library_capsule");
                wide ??= Pick("header", "library_header", "library_hero");
                hero ??= Pick("library_hero");
                logo ??= Pick("logo.png");
            }
            catch { }
        }
        return (portrait, wide, hero, logo);
    }
}

static class EpicScanner
{
    public static LauncherInfo Scan(ScanContext ctx)
    {
        var li = Launchers.Make("epic");
        var exe = FindExe(ctx);
        bool protocol;
        using (var k = Registry.ClassesRoot.OpenSubKey("com.epicgames.launcher")) protocol = k != null;
        li.Installed = exe != null || protocol;
        li.LaunchTarget = exe ?? (protocol ? "com.epicgames.launcher://store" : null);
        li.IconSource = exe;

        var dirs = new[]
        {
            Reg.Str(RegistryHive.CurrentUser, @"Software\Epic Games\EOS", "ModSdkMetadataDir"),
            Path.Combine(Launchers.ProgramData, "Epic", "EpicGamesLauncher", "Data", "Manifests"),
        }.Where(Util.DirExists).Select(d => Util.NormPath(d!)).Distinct(StringComparer.OrdinalIgnoreCase);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in dirs)
        {
            foreach (var item in Directory.EnumerateFiles(dir, "*.item"))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(item));
                    var r = doc.RootElement;
                    string? S(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                    bool B(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;
                    if (B("bIsIncompleteInstall")) continue;
                    var app = S("AppName"); var ns = S("CatalogNamespace"); var cid = S("CatalogItemId");
                    var name = S("DisplayName"); var loc = S("InstallLocation");
                    if (app == null || ns == null || cid == null || name == null) continue;
                    var main = S("MainGameAppName");
                    if (main != null && !string.Equals(main, app, StringComparison.OrdinalIgnoreCase)) continue;
                    if (r.TryGetProperty("AppCategories", out var cats) && cats.ValueKind == JsonValueKind.Array)
                    {
                        var list = cats.EnumerateArray().Select(c => c.GetString() ?? "").ToList();
                        if (list.Count > 0 && !list.Contains("games", StringComparer.OrdinalIgnoreCase)) continue;
                    }
                    if (!Util.DirExists(loc) || !seen.Add(app)) continue;
                    var exePath = S("LaunchExecutable") is { } le ? Path.Combine(loc!, le) : null;
                    li.Games.Add(new Game
                    {
                        Id = "epic:" + app,
                        LauncherId = "epic",
                        Name = name.Trim(),
                        LaunchTarget = $"com.epicgames.launcher://apps/{Uri.EscapeDataString(ns)}%3A{Uri.EscapeDataString(cid)}%3A{Uri.EscapeDataString(app)}?action=launch&silent=true",
                        InstallDir = loc,
                        IconSource = Util.FileExists(exePath) ? exePath : null,
                        StoreUrl = "com.epicgames.launcher://store",
                        DedupeKey = "epic:" + app.ToLowerInvariant(),
                    });
                }
                catch { }
            }
        }

        // The per-user Epic launcher (in %LOCALAPPDATA%) keeps no manifests; it registers each game
        // in the Windows uninstall list with an "...apps/ns:id:app?action=uninstall" command.
        foreach (var u in ctx.Uninstall.Value)
        {
            if (u.UninstallString == null) continue;
            var m = Regex.Match(u.UninstallString, @"com\.epicgames\.launcher://apps/([^:?""\s]+):([^:?""\s]+):([^?""\s]+)\?action=uninstall", RegexOptions.IgnoreCase);
            if (!m.Success || u.DisplayName == null || !Util.DirExists(u.InstallLocation)) continue;
            var app = Uri.UnescapeDataString(m.Groups[3].Value);
            if (!seen.Add(app)) continue;
            var (ip, ii) = Util.SplitIcon(u.DisplayIcon);
            string? icon = Util.FileExists(ip) ? ip : null;
            if (icon == null)
            {
                try
                {
                    icon = Directory.EnumerateFiles(u.InstallLocation!, "*.exe")
                        .Where(f => !Path.GetFileName(f).Contains("unins", StringComparison.OrdinalIgnoreCase)
                                    && !Path.GetFileName(f).Contains("crash", StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(f => new FileInfo(f).Length).FirstOrDefault();
                }
                catch { }
            }
            li.Games.Add(new Game
            {
                Id = "epic:" + app,
                LauncherId = "epic",
                Name = u.DisplayName.Trim(),
                LaunchTarget = $"com.epicgames.launcher://apps/{m.Groups[1].Value}%3A{m.Groups[2].Value}%3A{m.Groups[3].Value}?action=launch&silent=true",
                InstallDir = Util.NormPath(u.InstallLocation!),
                IconSource = icon,
                IconIndex = icon == ip ? ii : 0,
                StoreUrl = "com.epicgames.launcher://store",
                DedupeKey = "epic:" + app.ToLowerInvariant(),
            });
        }
        if (li.Games.Count > 0) li.Installed = true;
        return li;
    }

    static string? FindExe(ScanContext ctx)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var un = ctx.Uninstall.Value.FirstOrDefault(u => string.Equals(u.DisplayName, "Epic Games Launcher", StringComparison.OrdinalIgnoreCase));
        var cands = new List<string?>();
        if (un?.InstallLocation is { } il)
        {
            cands.Add(Path.Combine(il, "Portal", "Binaries", "Win64", "EpicGamesLauncher.exe"));
            cands.Add(Path.Combine(il, "Launcher", "Portal", "Binaries", "Win64", "EpicGamesLauncher.exe"));
            cands.Add(Path.Combine(il, "EpicGamesLauncher.exe"));
        }
        cands.Add(Util.SplitIcon(un?.DisplayIcon).path);
        cands.Add(Reg.Str(RegistryHive.CurrentUser, @"Software\Epic Games\EOS", "ModSdkCommand")?.Replace('/', '\\'));
        cands.Add(Path.Combine(pf86, "Epic Games", "Launcher", "Portal", "Binaries", "Win64", "EpicGamesLauncher.exe"));
        cands.Add(Path.Combine(pf, "Epic Games", "Launcher", "Portal", "Binaries", "Win64", "EpicGamesLauncher.exe"));
        cands.Add(Path.Combine(local, "Epic Games", "Launcher", "EpicGamesLauncher.exe"));
        cands.Add(Path.Combine(local, "Epic Games", "Launcher", "Portal", "Binaries", "Win64", "EpicGamesLauncher.exe"));
        return cands.FirstOrDefault(c => Util.FileExists(c) && c!.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
    }
}

static class XboxScanner
{
    const string PkgRoot = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

    public static LauncherInfo Scan(ScanContext ctx)
    {
        var li = Launchers.Make("xbox");
        using var root = Registry.CurrentUser.OpenSubKey(PkgRoot);
        if (root == null) return li;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var full in root.GetSubKeyNames())
        {
            if (full.StartsWith("Microsoft.GamingApp_", StringComparison.OrdinalIgnoreCase))
            {
                li.Installed = true;
                li.LaunchTarget = $"shell:AppsFolder\\{Pfn(full)}!Microsoft.Xbox.App";
                try { li.IconImage ??= AppLogo(full); } catch { }
            }
            try
            {
                using var k = root.OpenSubKey(full);
                var folder = k?.GetValue("PackageRootFolder") as string;
                if (!Util.DirExists(folder)) continue;
                var cfg = Path.Combine(folder!, "MicrosoftGame.config");
                if (!File.Exists(cfg)) continue;
                var g = Build(full, folder!, cfg);
                if (g != null && seen.Add(g.Id)) li.Games.Add(g);
            }
            catch { }
        }
        if (li.Games.Count > 0) li.Installed = true;
        return li;
    }

    /// <summary>The Xbox app's list logo (transparent, 256px), read from its package.</summary>
    static string? AppLogo(string fullName)
    {
        using var k = Registry.CurrentUser.OpenSubKey(PkgRoot + "\\" + fullName);
        var folder = k?.GetValue("PackageRootFolder") as string;
        if (!Util.DirExists(folder)) return null;
        var m = XDocument.Load(Path.Combine(folder!, "AppxManifest.xml"));
        var ve = m.Descendants().FirstOrDefault(e => e.Name.LocalName == "VisualElements");
        return ResolveAsset(folder!, Attr(ve, "Square44x44Logo")) ?? ResolveAsset(folder!, Attr(ve, "Square150x150Logo"));
    }

    static string Pfn(string fullName)
    {
        var parts = fullName.Split('_');
        return parts.Length >= 2 ? parts[0] + "_" + parts[^1] : fullName;
    }

    static string? Attr(XElement? e, string name) =>
        e?.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value;

    static Game? Build(string fullName, string folder, string cfgPath)
    {
        var manifest = Path.Combine(folder, "AppxManifest.xml");
        if (!File.Exists(manifest)) return null;
        var m = XDocument.Load(manifest);
        var identity = m.Descendants().FirstOrDefault(e => e.Name.LocalName == "Identity");
        var pkgName = Attr(identity, "Name") ?? fullName.Split('_')[0];
        var app = m.Descendants().FirstOrDefault(e => e.Name.LocalName == "Application");
        var appId = Attr(app, "Id");
        if (appId == null) return null;
        var ve = app!.Descendants().FirstOrDefault(e => e.Name.LocalName == "VisualElements");
        var propName = m.Descendants().FirstOrDefault(e => e.Name.LocalName == "Properties")
            ?.Elements().FirstOrDefault(e => e.Name.LocalName == "DisplayName")?.Value;

        XElement? sv = null;
        try { sv = XDocument.Load(cfgPath).Descendants().FirstOrDefault(e => e.Name.LocalName == "ShellVisuals"); } catch { }

        var name = Resolve(Attr(sv, "DefaultDisplayName"), fullName, pkgName)
                   ?? Resolve(Attr(ve, "DisplayName"), fullName, pkgName)
                   ?? Resolve(propName, fullName, pkgName)
                   ?? pkgName;
        var logo = new[] { Attr(sv, "Square480x480Logo"), Attr(sv, "Square150x150Logo"), Attr(ve, "Square150x150Logo"), Attr(sv, "StoreLogo") }
            .Select(rel => ResolveAsset(folder, rel)).FirstOrDefault(p => p != null);
        var pfn = Pfn(fullName);
        return new Game
        {
            Id = "xbox:" + pfn,
            LauncherId = "xbox",
            Name = name.Trim(),
            LaunchTarget = $"shell:AppsFolder\\{pfn}!{appId}",
            InstallDir = folder,
            IconImage = logo,
            StoreUrl = "ms-windows-store://pdp/?PFN=" + pfn,
            DedupeKey = "xbox:" + pfn.ToLowerInvariant(),
        };
    }

    static string? Resolve(string? s, string fullName, string pkgName)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        if (!s.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) return s;
        var key = s["ms-resource:".Length..];
        var cands = key.StartsWith("//") ? new[] { "ms-resource:" + key }
            : key.StartsWith("/") ? new[] { $"ms-resource://{pkgName}{key}" }
            : new[] { $"ms-resource://{pkgName}/resources/{key}", $"ms-resource://{pkgName}/{key}", "ms-resource:" + key };
        foreach (var c in cands)
        {
            var r = NativeUi.LoadIndirect($"@{{{fullName}?{c}}}");
            if (!string.IsNullOrWhiteSpace(r)) return r;
        }
        return null;
    }

    static string? ResolveAsset(string folder, string? rel)
    {
        if (string.IsNullOrWhiteSpace(rel)) return null;
        var p = Path.Combine(folder, rel.Replace('/', '\\'));
        if (File.Exists(p)) return p;
        var dir = Path.GetDirectoryName(p);
        if (!Util.DirExists(dir)) return null;
        var baseName = Path.GetFileNameWithoutExtension(p);
        var ext = Path.GetExtension(p);
        try
        {
            // Skip high-contrast and light-theme variants; prefer the big transparent one.
            var files = Directory.GetFiles(dir!, baseName + ".*" + ext)
                .Where(f => !f.Contains("contrast-", StringComparison.OrdinalIgnoreCase) && !f.Contains("lightunplated", StringComparison.OrdinalIgnoreCase));
            int Rank(string f) => f.Contains("targetsize-256_altform-unplated") ? 0 : f.Contains("targetsize-256") ? 1 : f.Contains("scale-400") ? 2 : f.Contains("scale-200") ? 3 : 4;
            return files.OrderBy(Rank).ThenByDescending(f => new FileInfo(f).Length).FirstOrDefault();
        }
        catch { return null; }
    }
}

static class OtherScanners
{
    static Game FromUninstall(string launcherId, string key, UninstallEntry u, string target, string? args = null)
    {
        var (ip, ii) = Util.SplitIcon(u.DisplayIcon);
        return new Game
        {
            Id = $"{launcherId}:{key}",
            LauncherId = launcherId,
            Name = (u.DisplayName ?? key).Trim(),
            LaunchTarget = target,
            LaunchArgs = args,
            InstallDir = Util.DirExists(u.InstallLocation) ? Util.NormPath(u.InstallLocation!) : null,
            IconSource = Util.FileExists(ip) ? ip : null,
            IconIndex = ii,
        };
    }

    public static LauncherInfo Ea(ScanContext ctx)
    {
        var li = Launchers.Make("ea");
        var cp = Reg.Str(RegistryHive.LocalMachine, @"SOFTWARE\Electronic Arts\EA Desktop", "ClientPath")
                 ?? Reg.Str(RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Electronic Arts\EA Desktop", "ClientPath");
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var exe = Util.FirstExisting(cp, cp != null ? Path.Combine(cp, "EADesktop.exe") : null,
            Path.Combine(pf, "Electronic Arts", "EA Desktop", "EA Desktop", "EADesktop.exe"));
        li.Installed = exe != null;
        li.LaunchTarget = exe;
        li.IconSource = exe;
        foreach (var u in ctx.Uninstall.Value)
        {
            if (!Util.DirExists(u.InstallLocation)) continue;
            var data = Path.Combine(u.InstallLocation!, "__Installer", "installerdata.xml");
            if (!File.Exists(data)) continue;
            var (ip, _) = Util.SplitIcon(u.DisplayIcon);
            string? target = Util.FileExists(ip) && ip!.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? ip : null;
            if (target == null)
            {
                try
                {
                    var id = XDocument.Load(data).Descendants().FirstOrDefault(e => e.Name.LocalName == "contentID")?.Value;
                    if (!string.IsNullOrWhiteSpace(id)) target = "origin2://game/launch?offerIds=" + Uri.EscapeDataString(id.Trim());
                }
                catch { }
            }
            if (target == null) continue;
            var g = FromUninstall("ea", Util.Hash(u.InstallLocation!), u, target);
            g.WorkingDir = target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(target) : null;
            li.Games.Add(g);
        }
        if (li.Games.Count > 0) li.Installed = true;
        return li;
    }

    public static LauncherInfo Ubisoft(ScanContext ctx)
    {
        var li = Launchers.Make("ubisoft");
        var dir = Reg.Str(RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Ubisoft\Launcher", "InstallDir");
        var exe = dir != null ? Util.FirstExisting(Path.Combine(dir, "UbisoftConnect.exe"), Path.Combine(dir, "upc.exe"), Path.Combine(dir, "Uplay.exe")) : null;
        li.Installed = exe != null;
        li.LaunchTarget = exe;
        li.IconSource = exe;
        using var installs = Reg.Open(RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs");
        if (installs == null) return li;
        foreach (var id in installs.GetSubKeyNames())
        {
            using var k = installs.OpenSubKey(id);
            var gdir = k?.GetValue("InstallDir")?.ToString();
            if (!Util.DirExists(gdir)) continue;
            var u = ctx.UninstallByKey("Uplay Install " + id);
            var name = u?.DisplayName ?? new DirectoryInfo(gdir!).Name;
            var (ip, ii) = Util.SplitIcon(u?.DisplayIcon);
            li.Games.Add(new Game
            {
                Id = "ubisoft:" + id,
                LauncherId = "ubisoft",
                Name = name.Trim(),
                LaunchTarget = $"uplay://launch/{id}/0",
                InstallDir = Util.NormPath(gdir!),
                IconSource = Util.FileExists(ip) ? ip : null,
                IconIndex = ii,
            });
        }
        if (li.Games.Count > 0) li.Installed = true;
        return li;
    }

    public static LauncherInfo Gog(ScanContext ctx)
    {
        var li = Launchers.Make("gog");
        var cdir = Reg.Str(RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\GOG.com\GalaxyClient\paths", "client");
        var galaxy = cdir != null ? Util.FirstExisting(Path.Combine(cdir, "GalaxyClient.exe")) : null;
        li.Installed = galaxy != null;
        li.LaunchTarget = galaxy;
        li.IconSource = galaxy;
        using var games = Reg.Open(RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\GOG.com\Games");
        if (games == null) return li;
        foreach (var id in games.GetSubKeyNames())
        {
            using var k = games.OpenSubKey(id);
            if (k == null) continue;
            string? V(string n) => k.GetValue(n)?.ToString();
            if (!string.IsNullOrWhiteSpace(V("dependsOn"))) continue;
            var name = V("gameName"); var exe = V("exe"); var path = V("path");
            if (name == null || !Util.DirExists(path)) continue;
            var g = new Game
            {
                Id = "gog:" + id,
                LauncherId = "gog",
                Name = name.Trim(),
                InstallDir = Util.NormPath(path!),
                IconSource = Util.FileExists(exe) ? exe : null,
            };
            if (galaxy != null)
            {
                g.LaunchTarget = galaxy;
                g.LaunchArgs = $"/command=runGame /gameId={id} /path=\"{path}\"";
            }
            else if (Util.FileExists(exe))
            {
                g.LaunchTarget = exe!;
                g.LaunchArgs = V("launchParam");
                g.WorkingDir = V("workingDir") ?? Path.GetDirectoryName(exe);
            }
            else continue;
            li.Games.Add(g);
        }
        if (li.Games.Count > 0) li.Installed = true;
        return li;
    }

    static readonly Dictionary<string, string> BnetCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["wow"] = "WoW", ["wow_classic"] = "WoWC", ["prometheus"] = "Pro", ["fenris"] = "Fen", ["diablo3"] = "D3",
        ["osi"] = "OSI", ["hs_beta"] = "WTCG", ["heroes"] = "Hero", ["s2"] = "S2", ["s1"] = "S1", ["w3"] = "W3",
        ["odin"] = "ODIN", ["viper"] = "VIPR", ["zeus"] = "ZEUS", ["fore"] = "FORE", ["auks"] = "AUKS",
        ["lazr"] = "LAZR", ["spot"] = "SPOT", ["anbs"] = "ANBS", ["rtro"] = "RTRO", ["wlby"] = "WLBY", ["gryphon"] = "GRY",
    };

    public static LauncherInfo BattleNet(ScanContext ctx)
    {
        var li = Launchers.Make("battlenet");
        var (capIcon, _) = Util.SplitIcon(Reg.Str(RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Blizzard Entertainment\Battle.net\Capabilities", "ApplicationIcon"));
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var exe = Util.FirstExisting(capIcon, Path.Combine(pf86, "Battle.net", "Battle.net.exe"), Path.Combine(pf86, "Battle.net", "Battle.net Launcher.exe"));
        li.Installed = exe != null;
        li.LaunchTarget = exe;
        li.IconSource = exe;
        foreach (var u in ctx.Uninstall.Value)
        {
            if (u.UninstallString == null || !u.UninstallString.Contains("Battle.net", StringComparison.OrdinalIgnoreCase)) continue;
            var m = Regex.Match(u.UninstallString, @"--uid=([^\s""]+)");
            if (!m.Success || u.DisplayName == null) continue;
            var uid = m.Groups[1].Value;
            Game g;
            if (exe != null && BnetCodes.TryGetValue(uid, out var code))
                g = FromUninstall("battlenet", uid, u, exe, $"--exec=\"launch {code}\"");
            else
            {
                var (ip, _) = Util.SplitIcon(u.DisplayIcon);
                if (!Util.FileExists(ip)) continue;
                g = FromUninstall("battlenet", uid, u, ip!);
            }
            li.Games.Add(g);
        }
        if (li.Games.Count > 0) li.Installed = true;
        return li;
    }

    static readonly Dictionary<string, string> RiotNames = new()
    {
        ["league_of_legends"] = "League of Legends", ["valorant"] = "VALORANT", ["bacon"] = "Legends of Runeterra",
        ["lion"] = "2XKO", ["teamfighttactics"] = "Teamfight Tactics",
    };

    public static LauncherInfo Riot(ScanContext ctx)
    {
        var li = Launchers.Make("riot");
        var baseDir = Path.Combine(Launchers.ProgramData, "Riot Games");
        string? client = null;
        try
        {
            var cfg = Path.Combine(baseDir, "RiotClientInstalls.json");
            if (File.Exists(cfg))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(cfg));
                foreach (var key in new[] { "rc_default", "rc_live" })
                    if (doc.RootElement.TryGetProperty(key, out var v) && v.GetString() is { } p && File.Exists(p.Replace('/', '\\')))
                    { client = Util.NormPath(p); break; }
            }
        }
        catch { }
        client ??= Util.FirstExisting(@"C:\Riot Games\Riot Client\RiotClientServices.exe");
        li.Installed = client != null;
        li.LaunchTarget = client;
        li.IconSource = client;
        var meta = Path.Combine(baseDir, "Metadata");
        if (client == null || !Directory.Exists(meta)) return li;
        foreach (var dir in Directory.EnumerateDirectories(meta, "*.live"))
        {
            var dn = Path.GetFileName(dir);
            var product = dn[..^5];
            if (product.Equals("Riot Client", StringComparison.OrdinalIgnoreCase)) continue;
            var yaml = Path.Combine(dir, dn + ".product_settings.yaml");
            if (!File.Exists(yaml)) continue;
            string? installPath = null, shortcut = null;
            foreach (var line in File.ReadLines(yaml))
            {
                var mm = Regex.Match(line, @"^\s*(product_install_full_path|shortcut_name)\s*:\s*""?(.*?)""?\s*$");
                if (!mm.Success) continue;
                if (mm.Groups[1].Value == "product_install_full_path") installPath = mm.Groups[2].Value;
                else shortcut = mm.Groups[2].Value;
            }
            if (!Util.DirExists(installPath?.Replace('/', '\\'))) continue;
            var name = RiotNames.GetValueOrDefault(product)
                       ?? (shortcut != null ? Path.GetFileNameWithoutExtension(shortcut) : product);
            var ico = Path.Combine(dir, dn + ".ico");
            li.Games.Add(new Game
            {
                Id = "riot:" + product,
                LauncherId = "riot",
                Name = name,
                LaunchTarget = client,
                LaunchArgs = $"--launch-product={product} --launch-patchline=live",
                InstallDir = Util.NormPath(installPath!),
                IconSource = File.Exists(ico) ? ico : null,
                DedupeKey = "riot:" + product,
            });
        }
        return li;
    }

    static readonly Dictionary<string, string> RockstarExe = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Grand Theft Auto V"] = "PlayGTAV.exe", ["GTA V Enhanced"] = "PlayGTAV.exe", ["GTAV Enhanced"] = "PlayGTAV.exe",
        ["Red Dead Redemption 2"] = "PlayRDR2.exe", ["Red Dead Redemption"] = "PlayRDR.exe", ["L.A. Noire"] = "LANoire.exe",
        ["Max Payne 3"] = "MaxPayne3.exe", ["Bully Scholarship Edition"] = "Bully.exe",
        ["Grand Theft Auto IV"] = "GTAIV.exe", ["Grand Theft Auto: The Trilogy - The Definitive Edition"] = "Gameface\\Binaries\\Win64\\SanAndreas.exe",
    };

    static readonly HashSet<string> RockstarSkip = new(StringComparer.OrdinalIgnoreCase)
    { "Launcher", "Rockstar Games Social Club", "Social Club", "Steam", "Rockstar Games Launcher" };

    public static LauncherInfo Rockstar(ScanContext ctx)
    {
        var li = Launchers.Make("rockstar");
        var dir = Reg.Str(RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Rockstar Games\Launcher", "InstallFolder")
                  ?? ctx.Uninstall.Value.FirstOrDefault(u => u.DisplayName == "Rockstar Games Launcher")?.InstallLocation;
        var exe = dir != null ? Util.FirstExisting(Path.Combine(dir, "LauncherPatcher.exe"), Path.Combine(dir, "Launcher.exe")) : null;
        li.Installed = exe != null;
        li.LaunchTarget = exe;
        li.IconSource = dir != null ? Util.FirstExisting(Path.Combine(dir, "Launcher.exe"), exe) : null;
        using var root = Reg.Open(RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Rockstar Games");
        if (root == null) return li;
        foreach (var name in root.GetSubKeyNames())
        {
            if (RockstarSkip.Contains(name)) continue;
            using var k = root.OpenSubKey(name);
            var folder = k?.GetValue("InstallFolder")?.ToString();
            if (!Util.DirExists(folder)) continue;
            // games bought on Steam/Epic live in those libraries; they show up there.
            if (folder!.Contains(@"\steamapps\", StringComparison.OrdinalIgnoreCase)) continue;
            string? gexe = RockstarExe.TryGetValue(name, out var known) ? Util.FirstExisting(Path.Combine(folder, known)) : null;
            try
            {
                gexe ??= Directory.EnumerateFiles(folder, "Play*.exe").FirstOrDefault()
                         ?? Directory.EnumerateFiles(folder, "*.exe").FirstOrDefault(f => !Path.GetFileName(f).Contains("unins", StringComparison.OrdinalIgnoreCase));
            }
            catch { }
            if (gexe == null) continue;
            li.Games.Add(new Game
            {
                Id = "rockstar:" + Util.Hash(name),
                LauncherId = "rockstar",
                Name = name,
                LaunchTarget = gexe,
                WorkingDir = folder,
                InstallDir = Util.NormPath(folder),
                IconSource = gexe,
            });
        }
        if (li.Games.Count > 0) li.Installed = true;
        return li;
    }

    public static LauncherInfo Amazon(ScanContext ctx)
    {
        var li = Launchers.Make("amazon");
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var exe = Util.FirstExisting(Path.Combine(local, "Amazon Games", "App", "Amazon Games.exe"));
        li.Installed = exe != null;
        li.LaunchTarget = exe;
        li.IconSource = exe;
        foreach (var u in ctx.Uninstall.Value)
        {
            if (u.UninstallString == null || !u.UninstallString.Contains("Amazon Game Remover", StringComparison.OrdinalIgnoreCase)) continue;
            var m = Regex.Match(u.UninstallString, @"-p\s+([\w\-]+)");
            if (!m.Success || u.DisplayName == null) continue;
            li.Games.Add(FromUninstall("amazon", m.Groups[1].Value, u, "amazon-games://play/" + m.Groups[1].Value));
        }
        if (li.Games.Count > 0) li.Installed = true;
        return li;
    }
}

static class CustomScanner
{
    static readonly string[] Exts = { ".lnk", ".url", ".exe" };

    public static LauncherInfo Scan(CustomLauncher c, StaWorker sta, string? steamPath)
    {
        var li = new LauncherInfo
        {
            Id = c.Id, NameAr = c.Name, NameEn = c.Name, Color = c.Color, Kind = "custom", Installed = true,
            LaunchTarget = string.IsNullOrWhiteSpace(c.ExePath) ? null : c.ExePath,
            LaunchArgs = c.ExeArgs,
            IconSource = Util.FileExists(c.ExePath) ? c.ExePath : null,
            IconImage = Util.FileExists(c.Logo) ? c.Logo : null,
        };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in c.Folders)
        {
            if (!Directory.Exists(folder)) { li.Warnings.Add(folder); continue; }
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(folder, "*", new EnumerationOptions
                {
                    RecurseSubdirectories = c.Recursive, IgnoreInaccessible = true, MaxRecursionDepth = 4,
                    AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
                }).ToList();
            }
            catch { li.Warnings.Add(folder); continue; }
            foreach (var f in files)
            {
                if (!Exts.Contains(Path.GetExtension(f).ToLowerInvariant())) continue;
                var fn = Path.GetFileName(f);
                if (fn.Contains("unins", StringComparison.OrdinalIgnoreCase) || fn.Contains("uninstall", StringComparison.OrdinalIgnoreCase)) continue;
                if (!seen.Add(f)) continue;
                var g = FromFile(f, c.Id, sta, steamPath);
                if (g != null) li.Games.Add(g);
            }
        }
        foreach (var mg in c.Games)
        {
            var g = FromManual(mg, c.Id, sta, steamPath);
            if (g != null) li.Games.Add(g);
        }
        li.Games = li.Games.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        return li;
    }

    static Game? FromManual(ManualGame mg, string lid, StaWorker sta, string? steamPath)
    {
        var target = mg.Target.Trim().Trim('"');
        Game? g = null;
        if (File.Exists(target)) g = FromFile(target, lid, sta, steamPath);
        if (g == null)
        {
            g = new Game { LauncherId = lid, LaunchTarget = target };
            ApplyUrl(g, target, steamPath);
            if (Directory.Exists(target)) g.InstallDir = target;
        }
        g.Id = $"{lid}:m:{mg.Id}";
        if (!string.IsNullOrWhiteSpace(mg.Name)) g.Name = mg.Name.Trim();
        if (string.IsNullOrWhiteSpace(g.Name)) g.Name = Path.GetFileNameWithoutExtension(target);
        if (!string.IsNullOrWhiteSpace(mg.Args)) g.LaunchArgs = mg.Args;
        return g;
    }

    public static Game? FromFile(string path, string lid, StaWorker sta, string? steamPath)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var g = new Game
        {
            Id = $"{lid}:{Util.Hash(path)}",
            LauncherId = lid,
            Name = Util.CleanShortcutName(Path.GetFileNameWithoutExtension(path)),
            LaunchTarget = path,
        };
        switch (ext)
        {
            case ".lnk":
            {
                ShortcutInfo? info = null;
                try { info = sta.Run(() => ShellLink.Read(path)).GetAwaiter().GetResult(); } catch { }
                if (Util.FileExists(info?.IconPath)) { g.IconSource = info!.IconPath; g.IconIndex = info.IconIndex; }
                else if (Util.FileExists(info?.Target)) g.IconSource = info!.Target;
                else g.IconSource = path;
                if (Util.FileExists(info?.Target)) g.InstallDir = Path.GetDirectoryName(info!.Target);
                else if (Util.DirExists(info?.WorkingDir)) g.InstallDir = info!.WorkingDir;
                if (!string.IsNullOrWhiteSpace(info?.Target) && info.Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    && !File.Exists(info.Target)) { g.BrokenTarget = info.Target; g.BrokenArgs = info.Args; }
                if (info?.Target is { } t && t.EndsWith("steam.exe", StringComparison.OrdinalIgnoreCase)
                    && info.Args is { } a && Regex.Match(a, @"-applaunch\s+(\d+)") is { Success: true } am)
                    ApplySteam(g, am.Groups[1].Value, steamPath);
                break;
            }
            case ".url":
            {
                string? url = null, icon = null; int idx = 0;
                try
                {
                    foreach (var line in File.ReadLines(path))
                    {
                        if (line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase)) url = line[4..].Trim();
                        else if (line.StartsWith("IconFile=", StringComparison.OrdinalIgnoreCase)) icon = Environment.ExpandEnvironmentVariables(line[9..].Trim());
                        else if (line.StartsWith("IconIndex=", StringComparison.OrdinalIgnoreCase)) int.TryParse(line[10..].Trim(), out idx);
                    }
                }
                catch { }
                if (Util.FileExists(icon)) { g.IconSource = icon; g.IconIndex = idx; }
                if (url != null) ApplyUrl(g, url, steamPath);
                break;
            }
            case ".exe":
                g.IconSource = path;
                g.InstallDir = Path.GetDirectoryName(path);
                g.WorkingDir = g.InstallDir;
                break;
            default:
                return null;
        }
        return g;
    }

    static void ApplyUrl(Game g, string url, string? steamPath)
    {
        var sm = Regex.Match(url, @"^steam://(?:rungameid|run|launch)/(\d+)", RegexOptions.IgnoreCase);
        if (sm.Success) { ApplySteam(g, sm.Groups[1].Value, steamPath); return; }
        var em = Regex.Match(url, @"^com\.epicgames\.launcher://apps/([^?]+)", RegexOptions.IgnoreCase);
        if (em.Success)
        {
            var parts = Uri.UnescapeDataString(em.Groups[1].Value).Split(':');
            g.DedupeKey = "epic:" + parts[^1].ToLowerInvariant();
        }
    }

    static void ApplySteam(Game g, string appId, string? steamPath)
    {
        g.DedupeKey = "steam:" + appId;
        g.StoreUrl = "steam://store/" + appId;
        g.CoverUrl = $"https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/{appId}/library_600x900.jpg";
        if (steamPath != null) (g.CoverPath, g.WidePath, g.HeroPath, g.LogoPath) = SteamScanner.FindArt(steamPath, appId);
    }
}
