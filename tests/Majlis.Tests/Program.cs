using Majlis;

// A small dependency-free test runner: each test throws on failure.
int passed = 0, failed = 0;
var tmp = Path.Combine(Path.GetTempPath(), "majlis-unit-" + Guid.NewGuid().ToString("N")[..6]);
Directory.CreateDirectory(tmp);

void Test(string name, Action body)
{
    try { body(); passed++; Console.WriteLine($"PASS  {name}"); }
    catch (Exception e) { failed++; Console.WriteLine($"FAIL  {name}: {e.Message}"); }
}
void Eq<T>(T expected, T actual, string what = "")
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"{what} expected <{expected}> got <{actual}>");
}
void True(bool v, string what) { if (!v) throw new Exception(what); }

const string Sample = """
"users"
{
	"76561198000000001"
	{
		"AccountName"		"alpha"
		"PersonaName"		"Alpha \"A\""
		"RememberPassword"		"1"
		"WantsOfflineMode"		"0"
		"AutoLogin"		"1"
		"Timestamp"		"200"
	}
	"76561198000000002"
	{
		"AccountName"		"beta"
		"PersonaName"		"Beta"
		"RememberPassword"		"0"
		"AutoLogin"		"0"
		"Timestamp"		"100"
	}
}
""";

Test("vdf parses nested objects and escapes", () =>
{
    var users = Vdf.Parse(Sample).Obj("users")!;
    Eq(2, users.Items.Count, "user count");
    Eq("Alpha \"A\"", users.Obj("76561198000000001")!.Str("PersonaName"), "escaped quote");
});

Test("vdf round-trips through serialize", () =>
{
    var again = Vdf.Parse(Vdf.Serialize(Vdf.Parse(Sample)));
    Eq("beta", again.Obj("users")!.Obj("76561198000000002")!.Str("AccountName"));
    Eq("Alpha \"A\"", again.Obj("users")!.Obj("76561198000000001")!.Str("PersonaName"));
});

Test("vdf reads libraryfolders with backslash paths", () =>
{
    var text = "\"libraryfolders\"\n{\n\t\"0\"\n\t{\n\t\t\"path\"\t\t\"C:\\\\Program Files (x86)\\\\Steam\"\n\t}\n\t\"1\"\n\t{\n\t\t\"path\"\t\t\"D:\\\\SteamLibrary\"\n\t}\n}\n";
    var lf = Vdf.Parse(text).Obj("libraryfolders")!;
    Eq(@"D:\SteamLibrary", lf.Obj("1")!.Str("path"));
});

Test("steam switch marks only the target account", () =>
{
    var outText = SteamAccounts.RewriteLoginUsers(Sample, "beta");
    var users = Vdf.Parse(outText).Obj("users")!;
    var a = users.Obj("76561198000000001")!; var b = users.Obj("76561198000000002")!;
    Eq("0", a.Str("AutoLogin"), "alpha AutoLogin"); Eq("0", a.Str("MostRecent"), "alpha MostRecent");
    Eq("1", b.Str("AutoLogin"), "beta AutoLogin"); Eq("1", b.Str("MostRecent"), "beta MostRecent");
    Eq("1", b.Str("RememberPassword"), "beta RememberPassword");
    Eq("Beta", b.Str("PersonaName"), "other fields kept");
});

Test("steam switch rejects an unknown account", () =>
{
    try { SteamAccounts.RewriteLoginUsers(Sample, "nobody"); throw new Exception("no error"); }
    catch (KeyNotFoundException) { }
});

Test("steam account list orders current first", () =>
{
    var list = SteamAccounts.ListFrom(Sample, "beta", null);
    Eq("beta", list[0].AccountName); True(list[0].Current, "beta current"); True(!list[1].Current, "alpha not current");
    True(!list[0].RememberPassword, "beta has no saved password");
});

var realSteam = SteamScanner.FindSteamPath();
var realLogin = realSteam != null ? SteamAccounts.LoginUsersPath(realSteam) : null;
if (realLogin != null && File.Exists(realLogin))
{
    Test("real loginusers.vdf: every account can be switched to (on a copy)", () =>
    {
        var text = File.ReadAllText(realLogin); // read only; the real file is never written
        var accounts = SteamAccounts.ListFrom(text, null, null);
        True(accounts.Count > 0, "accounts found");
        foreach (var acc in accounts)
        {
            var rewritten = Vdf.Parse(SteamAccounts.RewriteLoginUsers(text, acc.AccountName)).Obj("users")!;
            int autos = rewritten.Items.Count(kv => kv.Value is VdfObject u && u.Str("AutoLogin") == "1");
            Eq(1, autos, $"one auto-login account after switching to #{accounts.IndexOf(acc)}");
            var me = rewritten.Items.Select(kv => kv.Value).OfType<VdfObject>().First(u => u.Str("AccountName") == acc.AccountName);
            Eq("1", me.Str("MostRecent"), "target MostRecent");
            Eq(accounts.Count, rewritten.Items.Count, "no account lost");
        }
        Console.WriteLine($"      ({accounts.Count} real accounts checked)");
    });
}

Test("account picker option is changed for one start and remembered", () =>
{
    var sp = Path.Combine(tmp, "steam"); Directory.CreateDirectory(Path.Combine(sp, "config"));
    var cfg = SteamAccounts.ConfigPath(sp);
    File.WriteAllText(cfg, "\"InstallConfigStore\"\n{\n\t\"Software\"\n\t{\n\t\t\"AlwaysShowUserChooser\"\t\t\"1\"\n\t\t\"Other\"\t\t\"x\"\n\t}\n}\n");
    True(SteamAccounts.UseChooserOnce(sp, false), "pausing differs from the user's value");
    True(!SteamAccounts.UserChooserOn(sp) && SteamAccounts.ChooserPaused(sp), "paused and remembered");
    True(File.ReadAllText(cfg).Contains("\"Other\"\t\t\"x\""), "other settings untouched");
    // Steam writes its start value (0) back on exit; the remembered value still says 1.
    True(!SteamAccounts.UseChooserOnce(sp, true), "showing the picker matches the user's value");
    True(SteamAccounts.UserChooserOn(sp) && !SteamAccounts.ChooserPaused(sp), "back to the user's value");
    SteamAccounts.SetUserChooser(sp, false);
    True(SteamAccounts.UseChooserOnce(sp, true), "a user without the picker gets it for one start");
    Eq("0", File.ReadAllText(Path.Combine(sp, "config", "majlis-picker-restore.txt")), "remembers off");
});

Test("icon strings split into path and index", () =>
{
    Eq((@"C:\a b\x.exe", 0), Util.SplitIcon("\"C:\\a b\\x.exe\",0"));
    Eq((@"C:\x.ico", -101), Util.SplitIcon(@"C:\x.ico,-101"));
    Eq((@"C:\x.exe", 0), Util.SplitIcon(@"C:\x.exe"));
});

Test("shortcut names are cleaned", () =>
{
    Eq("CableBridge", Util.CleanShortcutName("CableBridge - Shortcut"));
    Eq("8BitDo Ultimate Software V2", Util.CleanShortcutName("8BitDo Ultimate Software V2.exe - Shortcut (2)"));
    Eq("لعبة", Util.CleanShortcutName("لعبة - اختصار"));
});

Test("drive game folder names are cleaned", () =>
{
    Eq("Uncharted", DriveScanner.CleanFolderName("Uncharted-windows"));
    Eq("Prototype", DriveScanner.CleanFolderName("Prototype (USA) (EnFr)"));
    Eq("inFAMOUS First Light", DriveScanner.CleanFolderName("inFAMOUS-First-Light-PC"));
    Eq("Luigis Mansion Recompiled", DriveScanner.CleanFolderName("LuigisMansionRecompiled-1.1.4-windows-x64"));
    Eq("The Last Guardian™", DriveScanner.CleanFolderName("The- Last- Guardian™"));
    Eq("CTR online", DriveScanner.CleanFolderName("CTR online-Port"));
    Eq("inFamous", DriveScanner.CleanFolderName("inFamous"));
    Eq("God of War III", DriveScanner.GameName("gow3-windows", @"F:\x\Play God of War III.exe"));
});

Test("drive scan picks the game's exe and skips tools, installers and taken folders", () =>
{
    var root = Path.Combine(tmp, "drv");
    void Exe(string rel, int kb) { var p = Path.Combine(root, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllBytes(p, new byte[kb * 1024]); }
    Exe(@"gow3-windows\gow3-windows\God of War III.exe", 20);
    Exe(@"gow3-windows\gow3-windows\Play God of War III.exe", 1);
    Exe(@"gow3-windows\gow3-windows\bin\gow3-probe.exe", 90);
    Exe(@"Recomp\toolchain\python\python.exe", 5);
    Exe(@"Recomp\Recomp\CrashSetup.exe", 5);
    Exe(@"Big\Big.exe", 2);
    Exe(@"Big\Engine\Binaries\Win64\Big-Win64-Shipping.exe", 80);
    Exe(@"Big\_CommonRedist\vcredist_x64.exe", 50);
    Eq(Path.Combine(root, @"gow3-windows\gow3-windows\Play God of War III.exe"), DriveScanner.BestExe(Path.Combine(root, "gow3-windows"), "gow3-windows"), "play wrapper");
    Eq(null, DriveScanner.BestExe(Path.Combine(root, "Recomp"), "Recomp"), "setup-only folder");
    Eq(Path.Combine(root, @"Big\Big.exe"), DriveScanner.BestExe(Path.Combine(root, "Big"), "Big"), "shallow exe over engine binary");
});

Test("shortcut files become games with steam art and dedupe keys", () =>
{
    var dir = Path.Combine(tmp, "games");
    Directory.CreateDirectory(dir);
    File.WriteAllText(Path.Combine(dir, "Firewatch.url"), "[InternetShortcut]\nURL=steam://rungameid/383870\n");
    File.WriteAllText(Path.Combine(dir, "Rocket League®.url"), "[InternetShortcut]\nURL=com.epicgames.launcher://apps/9773aa1aa54f4f7b80e44bef04986cea%3A530145df28a24424923f5828cc9031a1%3ASugar?action=launch&silent=true\n");
    using var sta = new StaWorker("test");
    var notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe");
    var lnk = Path.Combine(dir, "Notes - Shortcut.lnk");
    sta.Run(() => { ShellLink.Create(lnk, notepad, "/A", null, notepad, 0); return 0; }).GetAwaiter().GetResult();
    File.WriteAllText(Path.Combine(dir, "unins000.exe"), "");
    var c = new CustomLauncher { Id = "c-test", Name = "Test", Folders = { dir } };
    var li = CustomScanner.Scan(c, sta, realSteam);
    Eq(3, li.Games.Count, "games (uninstaller skipped)");
    var fw = li.Games.Single(g => g.Name == "Firewatch");
    Eq("steam:383870", fw.DedupeKey, "steam key");
    Eq("epic:sugar", li.Games.Single(g => g.Name.StartsWith("Rocket")).DedupeKey, "epic key");
    var notes = li.Games.Single(g => g.Name == "Notes");
    Eq(notepad.ToLowerInvariant(), notes.IconSource?.ToLowerInvariant(), "icon from shortcut");
    var info = sta.Run(() => ShellLink.Read(lnk)).GetAwaiter().GetResult();
    Eq("/A", info.Args, "shortcut args written and read back");
});

Test("icons are extracted to png", () =>
{
    using var sta = new StaWorker("icons");
    var svc = new IconService(tmp, sta);
    var png = svc.GetPngAsync(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), 0).GetAwaiter().GetResult();
    True(png != null && File.Exists(png) && new FileInfo(png).Length > 500, "png written");
    using var bmp = new Bitmap(png!);
    True(bmp.Width >= 32, $"size {bmp.Width}");
});

Test("settings normalize rejects bad values", () =>
{
    var s = new Settings { AfterLaunch = "explode", CardSize = "xxl", Language = "fr" };
    s.Normalize();
    Eq("tray", s.AfterLaunch); Eq("m", s.CardSize); Eq("ar", s.Language);
});

Test("picked covers and logos are copied in, shown, and cleaned up", () =>
{
    Environment.SetEnvironmentVariable("MAJLIS_DATA_DIR", Path.Combine(tmp, "data"));
    using var core = new AppCore();
    core.ScanAsync().GetAwaiter().GetResult();
    var pic = Path.Combine(tmp, "pic.png");
    using (var b = new Bitmap(8, 8)) b.Save(pic, System.Drawing.Imaging.ImageFormat.Png);

    core.SetCover("steam:123", pic);
    var stored = core.Store.Data.Games["steam:123"].CustomCover!;
    True(stored.StartsWith(Path.Combine(core.Store.DataDir, "images")) && File.Exists(stored), "cover copied into data folder");
    core.SetCover("steam:123", null);
    True(!File.Exists(stored), "unused copy deleted");

    var anyBuiltin = core.Launchers.First(l => l.Kind != "custom").Id;
    core.SetLauncherLogo(anyBuiltin, pic);
    var json = System.Text.Json.JsonSerializer.Serialize(core.BuildState(), Util.Json);
    True(System.Text.RegularExpressions.Regex.IsMatch(json, "\"customLogo\":\\s*true"), "state marks the picked logo");
    core.SetLauncherLogo(anyBuiltin, null);
    True(!core.Store.Data.Settings.LauncherLogos.ContainsKey(anyBuiltin), "logo reset");

    try { core.SetCover("x", Path.Combine(tmp, "notes.txt")); throw new Exception("no error"); }
    catch (FileNotFoundException) { }
    Environment.SetEnvironmentVariable("MAJLIS_DATA_DIR", null);
});

if (realSteam != null)
{
    Test("real steam: logo art found next to hero art", () =>
    {
        var lc = Path.Combine(realSteam, "appcache", "librarycache");
        int withLogo = 0, total = 0;
        foreach (var d in Directory.EnumerateDirectories(lc).Take(200))
        {
            var (_, _, hero, logo) = SteamScanner.FindArt(realSteam, Path.GetFileName(d));
            total++;
            if (hero != null && logo != null) { withLogo++; True(logo.EndsWith("logo.png"), "logo file"); }
        }
        True(withLogo > 0, "some games have hero + logo");
        Console.WriteLine($"      ({withLogo} of {total} cached games have hero + logo)");
    });
}

Test("steam install record asks Steam to download the game", () =>
{
    var st = Vdf.Parse(SteamLibrary.ManifestText("40800", "Super \"Meat\" Boy", "Super Meat Boy")).Obj("AppState")!;
    Eq("40800", st.Str("appid"));
    Eq("1026", st.Str("StateFlags"), "update required");
    Eq("Super \"Meat\" Boy", st.Str("name"));
    Eq("Super Meat Boy", st.Str("installdir"));
    Eq("0", st.Str("SizeOnDisk"));
});

Test("steam game folder names are safe", () =>
{
    Eq("Call of Duty 4 Modern Warfare (2007)", SteamLibrary.SafeFolder("Call of Duty® 4: Modern Warfare® (2007)").Replace("  ", " "));
    Eq("Who What", SteamLibrary.SafeFolder("Who? What*"));
    Eq("Game", SteamLibrary.SafeFolder("???"));
    True(!SteamLibrary.SafeFolder("a/b\\c:d").Any(c => "/\\:".Contains(c)), "no path characters");
});

Test("steam download progress comes from the install record", () =>
{
    VdfObject St(string flags, string done, string total) => Vdf.Parse($"\"AppState\"{{\"StateFlags\" \"{flags}\" \"BytesDownloaded\" \"{done}\" \"BytesToDownload\" \"{total}\"}}").Obj("AppState")!;
    Eq((true, 25), SteamLibrary.Progress(St("1026", "250", "1000")), "downloading");
    Eq((true, 99), SteamLibrary.Progress(St("1026", "1000", "1000")), "all bytes in but not finished yet: never 100 while busy");
    Eq((true, 1), SteamLibrary.Progress(St("1026", "1", "1000000")), "a little done shows as 1, not as queued");
    Eq((true, 0), SteamLibrary.Progress(St("1026", "0", "0")), "queued");
    Eq((true, 0), SteamLibrary.Progress(St("1026", "0", "1000")), "queued, size known");
    // Steam started: its download folder is there, full size set aside at once, but no byte count yet.
    var lib = Path.Combine(tmp, "steamapps-progress");
    Directory.CreateDirectory(Path.Combine(lib, "downloading", "40800"));
    File.WriteAllBytes(Path.Combine(lib, "downloading", "40800", "big.bin"), new byte[4096]);
    var started = Vdf.Parse("\"AppState\"{\"appid\" \"40800\" \"StateFlags\" \"1026\" \"BytesDownloaded\" \"0\" \"BytesToDownload\" \"4096\"}").Obj("AppState")!;
    Eq((true, -1), SteamLibrary.Progress(started, lib), "downloading, amount not known: no made-up percent");
    Eq((false, 100), SteamLibrary.Progress(St("4", "1000", "1000")), "installed");
    Eq((false, 0), SteamLibrary.Progress(St("4", "0", "0")), "installed, nothing pending");
});

try { Directory.Delete(tmp, true); } catch { }
Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
