using System.Diagnostics;
using Microsoft.Win32;

namespace Majlis;

public sealed record SteamAccount(string SteamId, string AccountName, string PersonaName, bool RememberPassword,
    bool Current, long Timestamp, string? AvatarPath);

/// <summary>
/// Switches the account Steam signs in with, without signing out: Steam is closed, told which
/// saved account to sign in with next (loginusers.vdf + AutoLoginUser), and started again.
/// </summary>
public static class SteamAccounts
{
    public static string LoginUsersPath(string steamPath) => Path.Combine(steamPath, "config", "loginusers.vdf");

    public static List<SteamAccount> List(string steamPath)
    {
        var file = LoginUsersPath(steamPath);
        if (!File.Exists(file)) return new();
        var text = File.ReadAllText(file);
        // While Steam runs, the account really signed in is the truth; AutoLoginUser is only the next sign-in.
        string? current = null;
        if (SteamRunning() && ActiveAccountId() is long active and > 0)
            current = ListFrom(text, null, null).FirstOrDefault(a => ToAccountId(a.SteamId) == active)?.AccountName;
        current ??= Reg.Str(RegistryHive.CurrentUser, @"Software\Valve\Steam", "AutoLoginUser");
        return ListFrom(text, current, steamPath);
    }

    const long SteamId64Base = 76561197960265728;
    public static long ToAccountId(string steamId64) => long.TryParse(steamId64, out var v) ? v - SteamId64Base : -1;

    /// <summary>The account Steam is signed in to right now (32-bit id), 0 when nobody is.</summary>
    public static long? ActiveAccountId()
    {
        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam\ActiveProcess");
        return k?.GetValue("ActiveUser") switch { int i => (long)(uint)i, long l => (long?)l, _ => null };
    }

    public static List<SteamAccount> ListFrom(string vdfText, string? currentAccount, string? steamPath)
    {
        var users = Vdf.Parse(vdfText).Obj("users");
        var list = new List<SteamAccount>();
        if (users == null) return list;
        foreach (var (sid, v) in users.Items)
        {
            if (v is not VdfObject u) continue;
            var acct = u.Str("AccountName");
            if (string.IsNullOrWhiteSpace(acct)) continue;
            long.TryParse(u.Str("Timestamp") ?? u.Str("timestamp"), out var ts);
            bool isCurrent = currentAccount != null
                ? string.Equals(acct, currentAccount, StringComparison.OrdinalIgnoreCase)
                : u.Str("MostRecent") == "1" || u.Str("AutoLogin") == "1";
            string? avatar = steamPath != null ? Path.Combine(steamPath, "config", "avatarcache", sid + ".png") : null;
            list.Add(new SteamAccount(sid, acct, u.Str("PersonaName") ?? acct, u.Str("RememberPassword") == "1",
                isCurrent, ts, Util.FileExists(avatar) ? avatar : null));
        }
        return list.OrderByDescending(a => a.Current).ThenByDescending(a => a.Timestamp).ToList();
    }

    /// <summary>Marks <paramref name="accountName"/> as the account to auto sign in with. Pure: used by tests.</summary>
    public static string RewriteLoginUsers(string vdfText, string accountName)
    {
        var root = Vdf.Parse(vdfText);
        var users = root.Obj("users") ?? throw new InvalidDataException("loginusers.vdf has no users");
        bool found = false;
        foreach (var (_, v) in users.Items)
        {
            if (v is not VdfObject u) continue;
            bool me = string.Equals(u.Str("AccountName"), accountName, StringComparison.OrdinalIgnoreCase);
            found |= me;
            u.Set("MostRecent", me ? "1" : "0");
            if (u.Has("AutoLogin") || me) u.Set("AutoLogin", me ? "1" : "0");
            if (me)
            {
                u.Set("RememberPassword", "1");
                u.Set("AllowAutoLogin", "1");
                u.Set("WantsOfflineMode", "0");
                u.Set("SkipOfflineModeWarning", "0");
            }
        }
        if (!found) throw new KeyNotFoundException(accountName);
        return Vdf.Serialize(root);
    }

    /// <summary>signedIn: Steam is on the new account. needsPassword: Steam shows its sign-in screen.
    /// otherAccount: Steam signed in to a different account. started: Steam opened but did not report back in time.</summary>
    public enum SwitchResult { SignedIn, NeedsPassword, OtherAccount, Started }

    public static async Task<SwitchResult> SwitchTo(string steamPath, string accountName, Action<string>? log = null, int waitSeconds = 90)
    {
        var file = LoginUsersPath(steamPath);
        var target = ListFrom(File.ReadAllText(file), null, null)
            .FirstOrDefault(a => string.Equals(a.AccountName, accountName, StringComparison.OrdinalIgnoreCase))
            ?? throw new KeyNotFoundException(accountName);
        long targetId = ToAccountId(target.SteamId);

        await ShutdownSteam(steamPath, log);
        // Read after Steam has closed: it rewrites this file on the way out.
        var updated = RewriteLoginUsers(File.ReadAllText(file), target.AccountName);
        File.Copy(file, file + ".majlis.bak", true);
        File.WriteAllText(file, updated);
        using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Valve\Steam"))
        {
            k.SetValue("AutoLoginUser", target.AccountName, RegistryValueKind.String);
            k.SetValue("RememberPassword", 1, RegistryValueKind.DWord);
        }
        // Steam's "Ask which account to use each time Steam starts" shows a picker and ignores
        // AutoLoginUser. Turn it off for this one start. Steam writes the value it started with
        // back when it closes, so the option is turned on again only after Steam has closed:
        // the marker file remembers that it has to be (see RestoreUserChooser).
        bool paused = UseChooserOnce(steamPath, false);
        log?.Invoke($"steam: login files set for account #{targetId % 10000}{(paused ? ", account picker paused" : "")}, starting");
        StartSteam(steamPath);
        return await WaitForSignIn(targetId, waitSeconds, log);
    }

    // The marker holds the user's own value of the option ("1"/"0") while Majlis has it set otherwise.
    static string ChooserMarker(string steamPath) => Path.Combine(steamPath, "config", "majlis-picker-restore.txt");
    public static bool ChooserPaused(string steamPath) => File.Exists(ChooserMarker(steamPath));

    /// <summary>Sets the account-picker option for the next Steam start only (Steam must be closed).
    /// Returns true when that differs from the user's own value, which is then restored after Steam closes.</summary>
    internal static bool UseChooserOnce(string steamPath, bool showPicker)
    {
        var marker = ChooserMarker(steamPath);
        bool userValue = File.Exists(marker) ? File.ReadAllText(marker).Trim() == "1" : UserChooserOn(steamPath);
        SetUserChooser(steamPath, showPicker);
        if (showPicker == userValue) { if (File.Exists(marker)) File.Delete(marker); return false; }
        File.WriteAllText(marker, userValue ? "1" : "0");
        return true;
    }

    /// <summary>Once Steam has closed, puts the account-picker option back to the user's own value. True when it did.</summary>
    public static bool RestoreUserChooser(string steamPath)
    {
        var marker = ChooserMarker(steamPath);
        if (!File.Exists(marker) || SteamRunning()) return false;
        SetUserChooser(steamPath, File.ReadAllText(marker).Trim() == "1");
        File.Delete(marker);
        return true;
    }

    /// <summary>Restarts Steam on its "Who's playing?" screen, where any saved account can be picked.</summary>
    public static async Task OpenPicker(string steamPath, Action<string>? log = null)
    {
        await ShutdownSteam(steamPath, log);
        bool changed = UseChooserOnce(steamPath, true);
        log?.Invoke($"steam: opening the account picker{(changed ? " (for this start only)" : "")}");
        StartSteam(steamPath);
    }

    public static string ConfigPath(string steamPath) => Path.Combine(steamPath, "config", "config.vdf");
    static readonly System.Text.RegularExpressions.Regex ChooserRx = new("(\"AlwaysShowUserChooser\"\\s+)\"([01])\"");

    public static bool UserChooserOn(string steamPath)
    {
        var f = ConfigPath(steamPath);
        if (!File.Exists(f)) return false;
        var m = ChooserRx.Match(File.ReadAllText(f));
        return m.Success && m.Groups[2].Value == "1";
    }

    /// <summary>Sets Steam's account-picker option; returns whether it was on before. Only that one value changes.</summary>
    public static bool SetUserChooser(string steamPath, bool on)
    {
        var f = ConfigPath(steamPath);
        if (!File.Exists(f)) return false;
        var text = File.ReadAllText(f);
        var m = ChooserRx.Match(text);
        if (!m.Success) return false;
        bool was = m.Groups[2].Value == "1";
        if (was != on)
        {
            File.Copy(f, f + ".majlis.bak", true);
            File.WriteAllText(f, ChooserRx.Replace(text, $"$1\"{(on ? 1 : 0)}\"", 1));
        }
        return was;
    }

    static async Task<SwitchResult> WaitForSignIn(long targetId, int waitSeconds, Action<string>? log)
    {
        if (waitSeconds <= 0) return SwitchResult.Started;

        // Steam writes the signed-in account to ActiveProcess\ActiveUser once sign-in finishes.
        var sw = Stopwatch.StartNew();
        long last = -1;
        while (sw.Elapsed.TotalSeconds < waitSeconds)
        {
            await Task.Delay(1000);
            if (!SteamRunning()) continue;
            var active = ActiveAccountId() ?? 0;
            if (active != last) { log?.Invoke($"steam: active user {(active == 0 ? "none" : active == targetId ? "target" : "other")} after {sw.Elapsed.TotalSeconds:0}s"); last = active; }
            if (active == targetId) return SwitchResult.SignedIn;
            if (active != 0 && sw.Elapsed.TotalSeconds > 20) return SwitchResult.OtherAccount;
        }
        return last == 0 && SteamRunning() ? SwitchResult.NeedsPassword : SwitchResult.Started;
    }

    /// <summary>Opens Steam's sign-in screen so a new account can be added.</summary>
    public static async Task AddAccount(string steamPath)
    {
        await ShutdownSteam(steamPath, null);
        using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Valve\Steam"))
            k.SetValue("AutoLoginUser", "", RegistryValueKind.String);
        StartSteam(steamPath);
    }

    public static void Start(string steamPath) => StartSteam(steamPath);
    public static Task Shutdown(string steamPath, Action<string>? log) => ShutdownSteam(steamPath, log);

    static void StartSteam(string steamPath) =>
        Process.Start(new ProcessStartInfo(Path.Combine(steamPath, "steam.exe")) { UseShellExecute = true, WorkingDirectory = steamPath });

    public static bool SteamRunning() => Process.GetProcessesByName("steam").Length > 0;

    static async Task ShutdownSteam(string steamPath, Action<string>? log)
    {
        if (!SteamRunning()) return;
        try
        {
            Process.Start(new ProcessStartInfo(Path.Combine(steamPath, "steam.exe"), "-shutdown") { UseShellExecute = true });
        }
        catch { }
        // A clean exit can take a while (cloud sync, downloads pausing); only force it after 30 s.
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < 30 && SteamRunning()) await Task.Delay(250);
        log?.Invoke($"steam: {(SteamRunning() ? "still running, forcing it closed" : "closed")} after {sw.Elapsed.TotalSeconds:0.0}s");
        if (SteamRunning())
        {
            foreach (var p in Process.GetProcessesByName("steam"))
            {
                try { p.Kill(true); p.WaitForExit(3000); } catch { }
            }
        }
        // give steamwebhelper a moment to release files
        for (int i = 0; i < 20 && Process.GetProcessesByName("steamwebhelper").Length > 0; i++) await Task.Delay(250);
    }
}
