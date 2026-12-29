using System.IO.Pipes;
using System.Text.Json;

namespace Majlis;

public sealed class CliOptions
{
    public string? LaunchGameId;
    public bool Startup;
    public string? CapturePath;
    public string? CaptureView;
    public string? CaptureJs;
    public int CaptureWaitMs = 1200;
    public Size CaptureSize = new(1320, 840);
    public string? SelfTestOut;
    public string? SteamSwitchTo;
    public bool SteamPickerWatch;
    public bool SteamPicker;

    public static CliOptions Parse(string[] args)
    {
        var o = new CliOptions();
        for (int i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : "";
            switch (args[i].ToLowerInvariant())
            {
                case "--launch": o.LaunchGameId = Next(); break;
                case "--startup": o.Startup = true; break;
                case "--capture": o.CapturePath = Next(); break;
                case "--view": o.CaptureView = Next(); break;
                case "--js": o.CaptureJs = Next(); break;
                case "--wait": int.TryParse(Next(), out o.CaptureWaitMs); break;
                case "--size":
                    var p = Next().Split('x');
                    if (p.Length == 2 && int.TryParse(p[0], out var w) && int.TryParse(p[1], out var h)) o.CaptureSize = new Size(w, h);
                    break;
                case "--selftest": o.SelfTestOut = Next(); break;
                case "--steam-switch": o.SteamSwitchTo = Next(); break;
                case "--steam-picker-watch": o.SteamPickerWatch = true; break;
                case "--steam-picker": o.SteamPicker = true; break;
            }
        }
        return o;
    }
}

static class Program
{
    public const string PipeName = "Majlis.Pipe.v1";

    [STAThread]
    static int Main(string[] args)
    {
        var opts = CliOptions.Parse(args);
        if (opts.SelfTestOut != null) return SelfTest(opts.SelfTestOut);
        if (opts.SteamSwitchTo != null) return SteamSwitch(opts.SteamSwitchTo);
        if (opts.SteamPickerWatch) return SteamPickerWatch();
        if (opts.SteamPicker) return SteamSwitch(null);

        bool capture = opts.CapturePath != null;
        using var mutex = new Mutex(true, capture ? $"Majlis.Capture.{Environment.ProcessId}" : @"Local\Majlis.SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            SendToRunning(opts.LaunchGameId != null ? "launch:" + opts.LaunchGameId : "show");
            return 0;
        }

        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        using var core = new AppCore();
        Application.ThreadException += (_, e) => core.Store.Log("ui exception: " + e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => core.Store.Log("fatal: " + e.ExceptionObject);
        using var form = new MainForm(core, opts);
        Application.Run(form);
        return form.ExitCode;
    }

    static void SendToRunning(string message)
    {
        try
        {
            using var c = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            c.Connect(2000);
            using var w = new StreamWriter(c);
            w.Write(message);
        }
        catch { }
    }

    /// <summary>Switches Steam to a saved account without a window (desktop shortcuts, tests).</summary>
    static int SteamSwitch(string? account)
    {
        var store = new Store();
        var sp = SteamScanner.FindSteamPath();
        if (sp == null) { store.Log("steam-switch: steam not found"); return 1; }
        try
        {
            int code = 0;
            if (account == null) SteamAccounts.OpenPicker(sp, store.Log).GetAwaiter().GetResult();
            else
            {
                var r = SteamAccounts.SwitchTo(sp, account, store.Log).GetAwaiter().GetResult();
                store.Log("steam-switch: " + r);
                code = r switch { SteamAccounts.SwitchResult.SignedIn => 0, SteamAccounts.SwitchResult.NeedsPassword => 2, _ => 3 };
            }
            // Nothing else may be running to turn Steam's account picker back on later: leave a small watcher.
            if (SteamAccounts.ChooserPaused(sp))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, "--steam-picker-watch") { UseShellExecute = false, CreateNoWindow = true });
            return code;
        }
        catch (Exception e) { store.Log("steam-switch failed: " + e.Message); return 1; }
    }

    /// <summary>Waits (idle) for Steam to close, then turns its account picker back on.</summary>
    static int SteamPickerWatch()
    {
        using var m = new Mutex(true, @"Local\Majlis.PickerWatch", out bool first);
        if (!first) return 0;
        var store = new Store();
        var sp = SteamScanner.FindSteamPath();
        while (sp != null && SteamAccounts.ChooserPaused(sp))
        {
            foreach (var p in System.Diagnostics.Process.GetProcessesByName("steam")) { try { p.WaitForExit(); } catch { } }
            Thread.Sleep(3000); // let Steam finish writing its settings
            try { if (SteamAccounts.RestoreUserChooser(sp)) store.Log("steam: account picker turned back on (watcher)"); }
            catch (Exception e) { store.Log("steam picker watcher: " + e.Message); Thread.Sleep(10000); }
        }
        return 0;
    }

    /// <summary>Headless scan used by tests: writes what every scanner found as JSON.</summary>
    static int SelfTest(string outPath)
    {
        using var core = new AppCore();
        var launchers = core.ScanAsync().GetAwaiter().GetResult();
        // Names of not-installed Steam games come from the network; wait for them once, then scan again.
        if (!core.SteamNames.Pending.Wait(TimeSpan.FromSeconds(30))) core.Store.Log("selftest: steam names still loading");
        launchers = core.ScanAsync().GetAwaiter().GetResult();
        var accounts = core.SteamPath != null ? SteamAccounts.List(core.SteamPath).Count : 0;
        var report = new
        {
            steamPath = core.SteamPath,
            steamAccounts = accounts,
            launchers = launchers.Select(l => new
            {
                l.Id, l.Kind, l.NameEn, l.Installed, l.LaunchTarget, l.Error, l.Warnings,
                games = l.Games.Select(g => new { g.Id, g.Name, g.LaunchTarget, g.LaunchArgs, g.CoverPath, g.WidePath, g.IconSource, g.IconImage, g.InstallDir, g.DedupeKey }),
            }),
        };
        File.WriteAllText(outPath, JsonSerializer.Serialize(report, Util.Json));
        return 0;
    }
}
