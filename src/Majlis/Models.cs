namespace Majlis;

/// <summary>A game found by a scanner. Not persisted: rebuilt on every scan.</summary>
public sealed class Game
{
    public string Id { get; set; } = "";
    public string LauncherId { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>A file path, a URI (steam://...) or shell:AppsFolder\AUMID.</summary>
    public string LaunchTarget { get; set; } = "";
    public string? LaunchArgs { get; set; }
    public string? WorkingDir { get; set; }
    public string? InstallDir { get; set; }
    /// <summary>Local portrait cover (2:3).</summary>
    public string? CoverPath { get; set; }
    /// <summary>Local landscape art, used when no portrait exists.</summary>
    public string? WidePath { get; set; }
    /// <summary>Remote portrait cover, tried after the local one.</summary>
    public string? CoverUrl { get; set; }
    /// <summary>A file whose icon represents the game (exe, ico, lnk...).</summary>
    public string? IconSource { get; set; }
    public int IconIndex { get; set; }
    /// <summary>A ready image file used as icon (e.g. a Store logo png).</summary>
    public string? IconImage { get; set; }
    /// <summary>Background art without text (Steam library_hero), shown with LogoPath on top.</summary>
    public string? HeroPath { get; set; }
    /// <summary>The game's transparent title logo (Steam logo.png).</summary>
    public string? LogoPath { get; set; }
    public string? StoreUrl { get; set; }
    /// <summary>Same game seen through two sources shares this key (e.g. steam:383870).</summary>
    public string? DedupeKey { get; set; }
    /// <summary>A shortcut whose target exe no longer exists: that target and its arguments.</summary>
    public string? BrokenTarget { get; set; }
    /// <summary>False for a game the account owns that is not on this PC.</summary>
    public bool Installed { get; set; } = true;
    /// <summary>While the launcher downloads the game: percent done (1–99), 0 while it waits in the queue,
    /// -1 while it downloads without saying how far. Null otherwise.</summary>
    public int? Download { get; set; }
    /// <summary>Majlis can install / remove it through its launcher.</summary>
    public bool CanInstall { get; set; }
    public bool CanUninstall { get; set; }
    public string? BrokenArgs { get; set; }
}

public sealed class LauncherInfo
{
    public string Id { get; set; } = "";
    public string NameAr { get; set; } = "";
    public string NameEn { get; set; } = "";
    public string Color { get; set; } = "#C9A36A";
    public string Kind { get; set; } = "builtin";
    public bool Installed { get; set; }
    public string? LaunchTarget { get; set; }
    public string? LaunchArgs { get; set; }
    public string? IconSource { get; set; }
    public int IconIndex { get; set; }
    /// <summary>A ready image file used as the launcher's logo (Store package art, a picked image).</summary>
    public string? IconImage { get; set; }
    public bool SupportsAccounts { get; set; }
    public List<Game> Games { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public string? Error { get; set; }
}

public sealed class UserData
{
    public int Version { get; set; } = 1;
    public Settings Settings { get; set; } = new();
    public List<CustomLauncher> CustomLaunchers { get; set; } = new();
    public Dictionary<string, GameMeta> Games { get; set; } = new();
    public bool FirstRunDone { get; set; }

    public void Normalize()
    {
        Settings ??= new Settings();
        Settings.Normalize();
        CustomLaunchers ??= new();
        Games ??= new();
        foreach (var c in CustomLaunchers) c.Normalize();
        CustomLaunchers.RemoveAll(c => string.IsNullOrWhiteSpace(c.Id));
    }
}

public sealed class Settings
{
    /// <summary>What the window does after a game starts: tray | minimize | close | none.</summary>
    public string AfterLaunch { get; set; } = "tray";
    /// <summary>What the window's X button does: tray | exit.</summary>
    public string CloseButton { get; set; } = "tray";
    public bool StartWithWindows { get; set; }
    public bool StartHidden { get; set; } = true;
    public string Language { get; set; } = "ar";
    /// <summary>system | majlis | sand | night | oasis | black</summary>
    public string Theme { get; set; } = "majlis";
    /// <summary>s | m | l</summary>
    public string CardSize { get; set; } = "m";
    /// <summary>name | recent | most</summary>
    public string Sort { get; set; } = "name";
    public bool ShowEmptyLaunchers { get; set; } = true;
    public bool ShowNotInstalled { get; set; }
    public bool ShowHidden { get; set; }
    public bool ConfirmSteamSwitch { get; set; } = true;
    public bool RescanOnShow { get; set; } = true;
    public bool RememberView { get; set; } = true;
    public bool TrayHintShown { get; set; }
    public string? LastView { get; set; }
    public List<string> DisabledLaunchers { get; set; } = new();
    public List<string> LauncherOrder { get; set; } = new();
    /// <summary>Logos the user picked for built-in launchers: launcher id -> image path.</summary>
    public Dictionary<string, string> LauncherLogos { get; set; } = new();
    public int[]? WindowBounds { get; set; }
    public bool WindowMaximized { get; set; }

    static readonly string[] AfterLaunchValues = { "tray", "minimize", "close", "none" };
    static readonly string[] CloseValues = { "tray", "exit" };
    static readonly string[] SizeValues = { "s", "m", "l" };
    static readonly string[] SortValues = { "name", "recent", "most" };
    static readonly string[] LangValues = { "ar", "en" };
    public static readonly string[] ThemeValues = { "system", "majlis", "sand", "night", "oasis", "black" };

    public void Normalize()
    {
        if (!AfterLaunchValues.Contains(AfterLaunch)) AfterLaunch = "tray";
        if (!CloseValues.Contains(CloseButton)) CloseButton = "tray";
        if (!SizeValues.Contains(CardSize)) CardSize = "m";
        if (!SortValues.Contains(Sort)) Sort = "name";
        if (!LangValues.Contains(Language)) Language = "ar";
        if (!ThemeValues.Contains(Theme)) Theme = "majlis";
        DisabledLaunchers ??= new();
        LauncherOrder ??= new();
        LauncherLogos ??= new();
        if (WindowBounds is { Length: not 4 }) WindowBounds = null;
    }
}

public sealed class CustomLauncher
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Color { get; set; } = "#C9A36A";
    /// <summary>The launcher program itself (optional).</summary>
    public string? ExePath { get; set; }
    public string? ExeArgs { get; set; }
    /// <summary>An image the user picked as the launcher's logo (optional).</summary>
    public string? Logo { get; set; }
    /// <summary>Folders whose shortcuts (.lnk, .url, .exe) become games.</summary>
    public List<string> Folders { get; set; } = new();
    public bool Recursive { get; set; }
    public List<ManualGame> Games { get; set; } = new();

    public void Normalize()
    {
        Folders ??= new();
        Games ??= new();
        Folders = Folders.Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Games.RemoveAll(g => string.IsNullOrWhiteSpace(g.Target));
        foreach (var g in Games) if (string.IsNullOrWhiteSpace(g.Id)) g.Id = Guid.NewGuid().ToString("N")[..10];
        if (string.IsNullOrWhiteSpace(Name)) Name = "Launcher";
    }
}

public sealed class ManualGame
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Target { get; set; } = "";
    public string? Args { get; set; }
}

public sealed class GameMeta
{
    public bool Favorite { get; set; }
    public bool Hidden { get; set; }
    public string? CustomName { get; set; }
    /// <summary>A cover image the user picked (copied into the data folder).</summary>
    public string? CustomCover { get; set; }
    public long LastPlayed { get; set; }
    public int PlayCount { get; set; }

    public bool IsEmpty => !Favorite && !Hidden && CustomName == null && CustomCover == null && LastPlayed == 0 && PlayCount == 0;
}
