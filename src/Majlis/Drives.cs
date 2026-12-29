using System.Text.RegularExpressions;

namespace Majlis;

/// <summary>
/// Games that no launcher knows about: ports, recomps and copied games sitting in game folders
/// on any fixed drive (C:\Games, D:\Port-games, F:\PKG ...). Each subfolder of such a folder is
/// one game, launched through the best exe found inside it.
/// </summary>
static class DriveScanner
{
    public const string Id = "drives";

    /// <summary>Top-level folder names that hold games.</summary>
    static readonly Regex RootName = new(@"games?|ألعاب|العاب|ports?\b|port-|^pkgs?$|recomp|emulat|roms?$",
        RegexOptions.IgnoreCase);

    /// <summary>Folders a launcher already owns; its own scanner reads them.</summary>
    static readonly HashSet<string> LauncherRoots = new(StringComparer.OrdinalIgnoreCase)
    {
        "SteamLibrary", "Steam", "XboxGames", "WindowsApps", "ModifiableWindowsApps", "Riot Games",
        "Epic Games", "Rockstar Games", "GOG Games", "GOG Galaxy", "EA Games", "Origin Games",
        "Ubisoft", "Ubisoft Game Launcher", "Battle.net", "Amazon Games",
    };

    /// <summary>Exes that are never the game itself.</summary>
    static readonly Regex HelperExe = new(
        @"unins|setup|install|redist|dxweb|crashhandler|crashreport|crashpad|report|helper|updat|patch|config|settings" +
        @"|probe|capabilit|python|ninja|clang|lld|zig|cmake|7z|dotnet|(^|[-_ ])cli$|xlate|prereq|easyanticheat" +
        @"|battleye|cefsharp|webhelper|elevat|register|activation|benchmark|uploader|dedicated|server|editor|vc_?redist|extract|unpack|convert",
        RegexOptions.IgnoreCase);

    /// <summary>Folders inside a game that only hold tools and runtimes.</summary>
    static readonly Regex HelperDir = new(
        @"^(_?commonredist|redist|redistributables?|directx|dotnet|python|toolchain|llvm|zig|support|installers?|__installer" +
        @"|easyanticheat|battleye|tools?|engine|thirdparty|prereqs?|\.[^\\]+)$",
        RegexOptions.IgnoreCase);

    public static LauncherInfo Scan(ScanContext ctx) => Scan(ctx, Array.Empty<string>());

    /// <param name="taken">Install folders and targets of games other launchers already found.</param>
    public static LauncherInfo Scan(ScanContext ctx, IEnumerable<string> taken)
    {
        var li = Launchers.Make(Id);
        li.IconSource = Path.Combine(Environment.SystemDirectory, "imageres.dll");
        li.IconIndex = -32;
        var takenList = taken.Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.TrimEnd('\\') + "\\").ToList();
        var self = Path.GetDirectoryName(Environment.ProcessPath ?? "") ?? "";

        foreach (var root in Roots())
        {
            li.Installed = true;
            IEnumerable<string> dirs;
            try { dirs = Directory.EnumerateDirectories(root).ToList(); }
            catch { li.Warnings.Add(root); continue; }
            foreach (var dir in dirs)
            {
                var name = Path.GetFileName(dir);
                if (name.StartsWith('.') || name.StartsWith('$')) continue;
                if (name.Equals("Majlis", StringComparison.OrdinalIgnoreCase)) continue;
                var key = dir.TrimEnd('\\') + "\\";
                if (takenList.Any(t => t.StartsWith(key, StringComparison.OrdinalIgnoreCase))) continue;
                if (self.Length > 0 && (self + "\\").StartsWith(key, StringComparison.OrdinalIgnoreCase)) continue;
                var exe = BestExe(dir, name);
                if (exe == null) continue;
                li.Games.Add(new Game
                {
                    Id = $"{Id}:{Util.Hash(dir)}",
                    LauncherId = Id,
                    Name = GameName(name, exe),
                    LaunchTarget = exe,
                    WorkingDir = Path.GetDirectoryName(exe),
                    InstallDir = dir,
                    IconSource = exe,
                    DedupeKey = "exe:" + exe.ToLowerInvariant(),
                });
            }
        }
        li.Games = li.Games.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        return li;
    }

    /// <summary>Game folders at the top of every fixed drive, plus a Games folder under Program Files.</summary>
    public static List<string> Roots()
    {
        var roots = new List<string>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                foreach (var dir in Directory.EnumerateDirectories(d.RootDirectory.FullName))
                {
                    var n = Path.GetFileName(dir);
                    if (LauncherRoots.Contains(n) || !RootName.IsMatch(n)) continue;
                    if ((File.GetAttributes(dir) & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    roots.Add(dir);
                }
            }
            catch { }
        }
        foreach (var pf in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                                   Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
        {
            var g = Path.Combine(pf, "Games");
            if (Directory.Exists(g)) roots.Add(g);
        }
        return roots.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// The exe to start: the shallowest non-helper exe; among those a "Play X.exe" wrapper,
    /// then the one whose name shares a word with the folder, then the biggest.
    /// </summary>
    public static string? BestExe(string dir, string folderName)
    {
        var found = new List<(string path, int depth, long size)>();
        Collect(dir, 0, found);
        if (found.Count == 0) return null;
        int min = found.Min(f => f.depth);
        var words = Words(folderName);
        return found.Where(f => f.depth == min)
            .OrderByDescending(f => Path.GetFileNameWithoutExtension(f.path).StartsWith("Play ", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(f => Words(Path.GetFileNameWithoutExtension(f.path)).Any(words.Contains))
            .ThenByDescending(f => f.size)
            .First().path;
    }

    static void Collect(string dir, int depth, List<(string, int, long)> found)
    {
        if (depth > 3 || found.Count > 200) return;
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*.exe"))
            {
                if (HelperExe.IsMatch(Path.GetFileNameWithoutExtension(f))) continue;
                long size = 0;
                try { size = new FileInfo(f).Length; } catch { }
                found.Add((f, depth, size));
            }
            // A game's exe sits near the top: once one is found, deeper folders are its own parts.
            if (found.Count > 0) return;
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                if (HelperDir.IsMatch(Path.GetFileName(sub))) continue;
                try { if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0) continue; } catch { continue; }
                Collect(sub, depth + 1, found);
            }
        }
        catch { }
    }

    static HashSet<string> Words(string s) =>
        Regex.Split(s.ToLowerInvariant(), @"[^\p{L}\p{N}]+").Where(w => w.Length >= 3).ToHashSet();

    /// <summary>A readable name: "Play God of War III.exe" -> God of War III; "Uncharted-windows" -> Uncharted.</summary>
    public static string GameName(string folder, string exe)
    {
        var e = Path.GetFileNameWithoutExtension(exe);
        if (e.StartsWith("Play ", StringComparison.OrdinalIgnoreCase)) return e[5..].Trim();
        if (e.Contains(' ')) return e.Trim();
        return CleanFolderName(folder);
    }

    public static string CleanFolderName(string name)
    {
        var s = Regex.Replace(name, @"\[[^\]]*\]|\([^)]*\)", " ");
        s = Regex.Replace(s, @"(?<=\p{L})\.(?=\p{L})", " ");
        string prev;
        do
        {
            prev = s;
            s = Regex.Replace(s, @"[\s_\-]+(windows|win(32|64)?|x(64|86)(_64)?|x86_64|pc|port|portable|repack|v?\d+(\.\d+)+[a-z]?)\s*$", "",
                RegexOptions.IgnoreCase);
        } while (s != prev);
        s = Regex.Replace(s, @"[_\-]+", " ");
        s = Regex.Replace(s, @"\s+", " ").Trim();
        if (s.Length == 0) return name;
        // LuigisMansionRecompiled -> Luigis Mansion Recompiled (but leave inFamous alone)
        if (!s.Contains(' ') && Regex.Matches(s, @"\p{Ll}\p{Lu}").Count >= 2)
            s = Regex.Replace(s, @"(?<=\p{Ll})(?=\p{Lu})", " ");
        // recharged -> Recharged
        if (s == s.ToLowerInvariant()) s = char.ToUpper(s[0]) + s[1..];
        return s;
    }
}
