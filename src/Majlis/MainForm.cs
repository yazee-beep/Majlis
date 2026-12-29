using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using System.Web;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Majlis;

public sealed class MainForm : Form
{
    static readonly Color Bg = ColorTranslator.FromHtml("#1A1411");
    static readonly Color Fg = ColorTranslator.FromHtml("#EDE3D3");

    readonly AppCore _core;
    readonly CliOptions _opts;
    readonly WebView2 _web;
    readonly NotifyIcon _tray;
    readonly ContextMenuStrip _trayMenu = new();
    readonly CancellationTokenSource _cts = new();
    readonly Icon _appIcon;
    Task? _scanTask;
    bool _exiting, _hideOnStart, _webStarted, _uiReady, _captureDone;
    public int ExitCode;

    Settings S => _core.Store.Data.Settings;
    bool IsCapture => _opts.CapturePath != null;
    bool Ar => S.Language == "ar";
    CoreWebView2Environment? _env;

    public MainForm(AppCore core, CliOptions opts)
    {
        _core = core;
        _opts = opts;
        _appIcon = LoadAppIcon();
        Icon = _appIcon;
        Text = Ar ? "مجلس" : "Majlis";
        BackColor = Bg;
        MinimumSize = new Size(940, 600);
        AutoScaleMode = AutoScaleMode.Dpi;

        if (IsCapture)
        {
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = opts.CaptureSize;
        }
        else RestoreBounds_();

        _web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Bg };
        Controls.Add(_web);

        _tray = new NotifyIcon
        {
            Icon = new Icon(_appIcon, SystemInformation.SmallIconSize),
            Text = "Majlis",
            ContextMenuStrip = _trayMenu,
            Visible = !IsCapture,
        };
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowFromTray(); };
        _trayMenu.Renderer = new TrayRenderer();

        _hideOnStart = !IsCapture && ((opts.Startup && S.StartHidden) || opts.LaunchGameId != null);
        if (!IsCapture)
        {
            StartPipeServer();
            // If a Steam switch paused Steam's account picker, turn it back on once Steam has closed.
            var pickerTimer = new System.Windows.Forms.Timer { Interval = 5000 };
            pickerTimer.Tick += (_, _) =>
            {
                var sp = _core.SteamPath;
                try { if (sp != null && SteamAccounts.RestoreUserChooser(sp)) _core.Store.Log("steam: account picker turned back on"); }
                catch (Exception ex) { _core.Store.Log("steam picker restore failed: " + ex.Message); }
            };
            pickerTimer.Start();
        }

        // Downloads going on: follow their progress, and rescan once one has finished.
        // Runs in capture mode too, so tests see a download move the way a person would.
        var dlTimer = new System.Windows.Forms.Timer { Interval = 3000 };
        dlTimer.Tick += (_, _) =>
        {
            if (!_core.AnyDownloading) return;
            try
            {
                var (moved, finished) = _core.RefreshDownloads();
                if (moved.Count > 0) Emit("progress", moved.Select(m => new { id = m.id, download = m.download }).ToList());
                if (finished) _ = RescanAndPush();
            }
            catch (Exception ex) { _core.Store.Log("download progress failed: " + ex.Message); }
        };
        dlTimer.Start();
        // Games changed behind the UI's back (names of not-installed games arrived).
        _core.Changed += () => { if (IsHandleCreated) BeginInvoke(() => { Emit("state", _core.BuildState()); RebuildTray(); }); };
        VisibleChanged += (_, _) => { if (Visible && !_webStarted) _ = StartWebAsync(); };
    }

    static Icon LoadAppIcon()
    {
        using var s = typeof(MainForm).Assembly.GetManifestResourceStream("app.ico");
        return s != null ? new Icon(s) : SystemIcons.Application;
    }

    void RestoreBounds_()
    {
        var b = S.WindowBounds;
        if (b is { Length: 4 })
        {
            var r = new Rectangle(b[0], b[1], Math.Max(b[2], 940), Math.Max(b[3], 600));
            if (Screen.AllScreens.Any(sc => sc.WorkingArea.IntersectsWith(r) && Rectangle.Intersect(sc.WorkingArea, r).Width > 200))
            {
                StartPosition = FormStartPosition.Manual;
                Bounds = r;
                if (S.WindowMaximized) WindowState = FormWindowState.Maximized;
                return;
            }
        }
        StartPosition = FormStartPosition.CenterScreen;
        var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1600, 900);
        Size = new Size(Math.Min(1360, wa.Width - 80), Math.Min(860, wa.Height - 60));
    }

    void SaveBounds()
    {
        if (IsCapture) return;
        try
        {
            var r = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            if (r.Width > 100 && r.Height > 100) S.WindowBounds = new[] { r.X, r.Y, r.Width, r.Height };
            S.WindowMaximized = WindowState == FormWindowState.Maximized;
            _core.Store.Save();
        }
        catch { }
    }

    protected override void SetVisibleCore(bool value)
    {
        if (_hideOnStart && value)
        {
            _hideOnStart = false;
            if (!IsHandleCreated) CreateHandle();
            base.SetVisibleCore(false);
            return;
        }
        base.SetVisibleCore(value);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyWindowTheme();
        _scanTask ??= ScanThen();
    }

    async Task ScanThen()
    {
        await _core.ScanAsync();
        RebuildTray();
        if (_opts.LaunchGameId is { } id && !IsCapture)
        {
            try
            {
                _core.LaunchGame(id);
                RebuildTray();
                if (S.AfterLaunch == "close") ExitApp();
            }
            catch (Exception ex)
            {
                _core.Store.Log("cli launch failed: " + ex.Message);
                ShowFromTray();
            }
        }
    }

    Task EnsureScanned() => _scanTask ??= ScanThen();

    // ---------- WebView ----------

    async Task StartWebAsync()
    {
        _webStarted = true;
        try
        {
            _env = await CoreWebView2Environment.CreateAsync(null, _core.Store.WebViewDir);
            await _web.EnsureCoreWebView2Async(_env);
        }
        catch (Exception ex)
        {
            _core.Store.Log("webview failed: " + ex);
            MessageBox.Show(this,
                (Ar ? "ما قدر مجلس يفتح واجهته لأن WebView2 ما اشتغل. ثبّت WebView2 Runtime من مايكروسوفت وافتح البرنامج مرة ثانية.\n\n"
                    : "Majlis could not open its window because WebView2 failed to start. Install the WebView2 Runtime from Microsoft and open Majlis again.\n\n") + ex.Message,
                "Majlis", MessageBoxButtons.OK, MessageBoxIcon.Error);
            ExitApp();
            return;
        }
        var cw = _web.CoreWebView2;
        var st = cw.Settings;
        st.AreDefaultContextMenusEnabled = false;
        st.AreDevToolsEnabled = Environment.GetEnvironmentVariable("MAJLIS_DEVTOOLS") == "1";
        st.IsStatusBarEnabled = false;
        st.AreBrowserAcceleratorKeysEnabled = false;
        st.IsZoomControlEnabled = false;
        st.IsPinchZoomEnabled = false;
        st.IsSwipeNavigationEnabled = false;
        st.IsGeneralAutofillEnabled = false;
        st.IsPasswordAutosaveEnabled = false;
        st.IsBuiltInErrorPageEnabled = false;
        cw.AddWebResourceRequestedFilter($"https://{AppCore.Host}/*", CoreWebView2WebResourceContext.All);
        cw.WebResourceRequested += OnResource;
        cw.WebMessageReceived += OnMessage;
        cw.NewWindowRequested += (_, e) => { e.Handled = true; };
        cw.NavigationStarting += (_, e) =>
        {
            if (!e.Uri.StartsWith($"https://{AppCore.Host}/", StringComparison.OrdinalIgnoreCase)) e.Cancel = true;
        };
        cw.ProcessFailed += (_, e) =>
        {
            _core.Store.Log("webview process failed: " + e.ProcessFailedKind);
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited) cw.Reload();
        };
        cw.Navigate($"https://{AppCore.Host}/app/index.html");
        if (IsCapture) _ = CaptureTimeout();
    }

    static readonly Dictionary<string, string> Mime = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8", [".css"] = "text/css; charset=utf-8", [".js"] = "text/javascript; charset=utf-8",
        [".svg"] = "image/svg+xml", [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg",
        [".webp"] = "image/webp", [".gif"] = "image/gif", [".ico"] = "image/x-icon", [".bmp"] = "image/bmp", [".json"] = "application/json",
    };

    static readonly HashSet<string> ImageExts = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".webp", ".gif", ".ico", ".bmp" };

    CoreWebView2WebResourceResponse NotFound() => _env!.CreateWebResourceResponse(null, 404, "Not Found", "");

    CoreWebView2WebResourceResponse Ok(Stream s, string ext, bool cache) =>
        _env!.CreateWebResourceResponse(s, 200, "OK",
            $"Content-Type: {Mime.GetValueOrDefault(ext, "application/octet-stream")}\r\nCache-Control: {(cache ? "max-age=86400" : "no-cache")}\r\nAccess-Control-Allow-Origin: *");

    void OnResource(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        try
        {
            var uri = new Uri(e.Request.Uri);
            var path = Uri.UnescapeDataString(uri.AbsolutePath);
            var q = HttpUtility.ParseQueryString(uri.Query);
            if (path.StartsWith("/app/"))
            {
                var res = "wwwroot/" + path[5..];
                var s = typeof(MainForm).Assembly.GetManifestResourceStream(res);
                e.Response = s != null ? Ok(s, Path.GetExtension(res), false) : NotFound();
                return;
            }
            if (path == "/img")
            {
                var p = q["p"];
                if (p != null && ImageExts.Contains(Path.GetExtension(p)) && File.Exists(p))
                    e.Response = Ok(new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite), Path.GetExtension(p), true);
                else e.Response = NotFound();
                return;
            }
            if (path == "/icon")
            {
                var src = q["src"];
                int.TryParse(q["i"], out var idx);
                if (string.IsNullOrWhiteSpace(src)) { e.Response = NotFound(); return; }
                var deferral = e.GetDeferral();
                _ = Task.Run(async () =>
                {
                    string? png = null;
                    try { png = await _core.Icons.GetPngAsync(src, idx); } catch { }
                    BeginInvoke(() =>
                    {
                        try
                        {
                            e.Response = png != null
                                ? Ok(new FileStream(png, FileMode.Open, FileAccess.Read, FileShare.ReadWrite), ".png", true)
                                : NotFound();
                        }
                        catch { }
                        finally { deferral.Complete(); }
                    });
                });
                return;
            }
            e.Response = NotFound();
        }
        catch (Exception ex)
        {
            _core.Store.Log("resource failed: " + ex.Message);
            try { e.Response = NotFound(); } catch { }
        }
    }

    // ---------- bridge ----------

    async void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        JsonElement msg;
        try { msg = JsonDocument.Parse(e.WebMessageAsJson).RootElement.Clone(); } catch { return; }
        int id = msg.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out var x) ? x : 0;
        var cmd = msg.TryGetProperty("cmd", out var c) ? c.GetString() ?? "" : "";
        var args = msg.TryGetProperty("args", out var a) ? a : default;
        try
        {
            var result = await HandleCmd(cmd, args);
            if (id != 0) Post(new { id, ok = true, result });
        }
        catch (Exception ex)
        {
            _core.Store.Log($"cmd {cmd} failed: {ex.GetType().Name}: {ex.Message}");
            if (id != 0) Post(new { id, ok = false, error = ex.Message, code = ex.GetType().Name });
        }
    }

    void Post(object o)
    {
        if (InvokeRequired) { BeginInvoke(() => Post(o)); return; }
        _web.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(o, Util.Json));
    }

    void Emit(string ev, object? data) => Post(new Dictionary<string, object?> { ["event"] = ev, ["data"] = data });

    static string Str(JsonElement a, string n) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    static bool? Bool(JsonElement a, string n) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty(n, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

    async Task<object?> HandleCmd(string cmd, JsonElement a)
    {
        switch (cmd)
        {
            case "getState":
                await EnsureScanned();
                return _core.BuildState();

            case "rescan":
                await _core.ScanAsync();
                RebuildTray();
                return _core.BuildState();

            case "launchGame":
            {
                var g = _core.LaunchGame(Str(a, "id"));
                RebuildTray();
                AfterLaunch();
                return new { name = g.Name };
            }

            case "installGame":
                await _core.InstallGame(Str(a, "id"));
                return _core.BuildState();

            case "uninstallGame":
                await _core.UninstallGame(Str(a, "id"));
                return _core.BuildState();

            case "openLauncher":
                _core.OpenLauncher(Str(a, "id"));
                AfterLaunch();
                return null;

            case "openFolder": _core.OpenFolder(Str(a, "id")); return null;
            case "openStore": _core.OpenStore(Str(a, "id")); return null;

            case "desktopShortcut":
            {
                var id = Str(a, "id");
                var path = await Task.Run(() => _core.CreateDesktopShortcut(id));
                return new { path };
            }

            case "setMeta":
            {
                string? name = a.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
                _core.SetMeta(Str(a, "id"), Bool(a, "favorite"), Bool(a, "hidden"), name, Bool(a, "resetName") == true);
                RebuildTray();
                return null;
            }

            case "setCover":
            {
                string? p = a.TryGetProperty("path", out var pv) && pv.ValueKind == JsonValueKind.String ? pv.GetString() : null;
                await Task.Run(() => _core.SetCover(Str(a, "id"), p));
                return _core.BuildState();
            }

            case "setLauncherLogo":
            {
                string? p = a.TryGetProperty("path", out var pv) && pv.ValueKind == JsonValueKind.String ? pv.GetString() : null;
                await Task.Run(() => _core.SetLauncherLogo(Str(a, "id"), p));
                return _core.BuildState();
            }

            case "themeChanged": ApplyWindowTheme(); return null;

            case "saveSettings":
            {
                ApplySettingsPatch(a);
                ApplyWindowTheme();
                Text = Ar ? "مجلس" : "Majlis";
                RebuildTray();
                return new { settings = S, startWithWindows = AppCore.IsStartupEnabled() };
            }

            case "saveCustomLauncher":
            {
                var c = a.GetProperty("launcher").Deserialize<CustomLauncher>(Util.Json) ?? throw new InvalidDataException();
                if (string.IsNullOrWhiteSpace(c.Id) || !c.Id.StartsWith("c-")) c.Id = "c-" + Guid.NewGuid().ToString("N")[..8];
                c.Normalize();
                var list = _core.Store.Data.CustomLaunchers;
                int i = list.FindIndex(x => x.Id == c.Id);
                _core.PrepareCustomLauncher(c, i >= 0 ? list[i] : null);
                if (i >= 0) list[i] = c; else list.Add(c);
                _core.Store.Save();
                _core.AfterCustomLauncherSaved();
                await _core.ScanAsync();
                RebuildTray();
                return new { id = c.Id, state = _core.BuildState() };
            }

            case "deleteCustomLauncher":
            {
                var id = Str(a, "id");
                _core.Store.Data.CustomLaunchers.RemoveAll(x => x.Id == id);
                foreach (var k in _core.Store.Data.Games.Keys.Where(k => k.StartsWith(id + ":")).ToList()) _core.Store.Data.Games.Remove(k);
                _core.Store.Save();
                await _core.ScanAsync();
                RebuildTray();
                return _core.BuildState();
            }

            case "pickFolder":
            {
                using var d = new FolderBrowserDialog
                {
                    Description = Ar ? "اختر فولدر فيه اختصارات ألعاب" : "Choose a folder with game shortcuts",
                    UseDescriptionForTitle = true,
                    InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                };
                return d.ShowDialog(this) == DialogResult.OK ? new { path = d.SelectedPath } : null;
            }

            case "pickFile" when Str(a, "kind") == "image":
            {
                using var d = new OpenFileDialog
                {
                    Title = Ar ? "اختر صورة" : "Choose a picture",
                    Filter = (Ar ? "الصور" : "Pictures") + "|*.png;*.jpg;*.jpeg;*.webp;*.gif;*.bmp;*.ico",
                    InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                };
                return d.ShowDialog(this) == DialogResult.OK ? new { path = d.FileName, name = Path.GetFileNameWithoutExtension(d.FileName) } : null;
            }

            case "pickFile":
            {
                using var d = new OpenFileDialog
                {
                    Title = Str(a, "kind") == "launcher" ? (Ar ? "اختر برنامج اللانشر" : "Choose the launcher program") : (Ar ? "اختر اللعبة أو اختصارها" : "Choose a game or its shortcut"),
                    Filter = (Ar ? "برامج واختصارات" : "Programs and shortcuts") + "|*.exe;*.lnk;*.url;*.bat;*.cmd|" + (Ar ? "كل الملفات" : "All files") + "|*.*",
                    DereferenceLinks = false,
                    InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                };
                return d.ShowDialog(this) == DialogResult.OK
                    ? new { path = d.FileName, name = Util.CleanShortcutName(Path.GetFileNameWithoutExtension(d.FileName)) }
                    : null;
            }

            case "steamAccounts":
            {
                var sp = _core.SteamPath ?? throw new InvalidOperationException("steam not found");
                return SteamAccounts.List(sp).Select(x => new
                {
                    x.SteamId, x.AccountName, x.PersonaName, x.RememberPassword, x.Current,
                    avatar = x.AvatarPath != null ? $"https://{AppCore.Host}/img?p={Uri.EscapeDataString(x.AvatarPath)}" : null,
                }).ToList();
            }

            case "steamSwitch":
            {
                var sp = _core.SteamPath ?? throw new InvalidOperationException("steam not found");
                var r = await SteamAccounts.SwitchTo(sp, Str(a, "account"), _core.Store.Log);
                _core.Store.Log("steam switch: " + r);
                // The other account has other games: show its list.
                _ = RescanAndPush();
                return new { result = r.ToString() };
            }

            case "steamPicker":
            {
                var sp = _core.SteamPath ?? throw new InvalidOperationException("steam not found");
                await SteamAccounts.OpenPicker(sp, _core.Store.Log);
                return null;
            }

            case "steamAddAccount":
            {
                var sp = _core.SteamPath ?? throw new InvalidOperationException("steam not found");
                await SteamAccounts.AddAccount(sp);
                return null;
            }

            case "openDataDir":
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_core.Store.DataDir}\""));
                return null;

            case "log":
                _core.Store.Log("js: " + Str(a, "message"));
                return null;

            case "ready":
                _uiReady = true;
                if (IsCapture) _ = DoCapture();
                return null;

            case "hide": HideToTray(); return null;
            case "exit": ExitApp(); return null;
        }
        throw new NotSupportedException(cmd);
    }

    void ApplySettingsPatch(JsonElement patch)
    {
        if (patch.ValueKind != JsonValueKind.Object) return;
        var props = typeof(Settings).GetProperties();
        foreach (var p in patch.EnumerateObject())
        {
            if (p.NameEquals("startWithWindows"))
            {
                AppCore.SetStartup(p.Value.ValueKind == JsonValueKind.True);
                S.StartWithWindows = p.Value.ValueKind == JsonValueKind.True;
                continue;
            }
            var prop = props.FirstOrDefault(x => string.Equals(x.Name, p.Name, StringComparison.OrdinalIgnoreCase));
            if (prop == null || !prop.CanWrite || prop.Name is nameof(Settings.WindowBounds) or nameof(Settings.WindowMaximized)) continue;
            try { prop.SetValue(S, p.Value.Deserialize(prop.PropertyType, Util.Json)); } catch { }
        }
        S.Normalize();
        _core.Store.Save();
    }

    // ---------- theme: the window behind the page and its title bar follow the chosen theme ----------

    static readonly Dictionary<string, string> ThemeBg = new()
    {
        ["majlis"] = "#1A1411", ["sand"] = "#EFE5D4", ["night"] = "#12121F", ["oasis"] = "#0F1914", ["black"] = "#000000",
    };

    static bool WindowsUsesLight() =>
        Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "AppsUseLightTheme", 0) is int v && v == 1;

    string ResolvedTheme() => S.Theme == "system" ? (WindowsUsesLight() ? "sand" : "majlis") : S.Theme;

    void ApplyWindowTheme()
    {
        var th = ResolvedTheme();
        var bg = ColorTranslator.FromHtml(ThemeBg.GetValueOrDefault(th, "#1A1411"));
        BackColor = bg;
        try { _web.DefaultBackgroundColor = bg; } catch { }
        if (!IsHandleCreated) return;
        var light = th == "sand";
        try { NativeUi.StyleTitleBar(Handle, bg, light ? ColorTranslator.FromHtml("#2B1F16") : Fg, dark: !light); } catch { }
    }

    // ---------- window behaviour ----------

    void AfterLaunch()
    {
        if (IsCapture) return;
        var mode = S.AfterLaunch;
        if (mode == "none") return;
        _ = Task.Delay(650).ContinueWith(_ => BeginInvoke(() =>
        {
            switch (mode)
            {
                case "tray": HideToTray(); break;
                case "minimize": WindowState = FormWindowState.Minimized; break;
                case "close": ExitApp(); break;
            }
        }));
    }

    void HideToTray()
    {
        SaveBounds();
        Hide();
        if (!S.TrayHintShown)
        {
            S.TrayHintShown = true;
            _core.Store.Save();
            _tray.ShowBalloonTip(5000, Ar ? "مجلس شغّال في الخلفية" : "Majlis is still running",
                Ar ? "تلقاه جنب الساعة. اضغط على الأيقونة عشان ترجّعه." : "Find it next to the clock. Click the icon to bring it back.",
                ToolTipIcon.None);
        }
    }

    void ShowFromTray()
    {
        if (InvokeRequired) { BeginInvoke(ShowFromTray); return; }
        bool wasHidden = !Visible || WindowState == FormWindowState.Minimized;
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = S.WindowMaximized ? FormWindowState.Maximized : FormWindowState.Normal;
        Activate();
        NativeUi.SetForegroundWindow(Handle);
        if (wasHidden && _uiReady && S.RescanOnShow && (DateTime.Now - _core.LastScan).TotalSeconds > 20) _ = RescanAndPush();
    }

    async Task RescanAndPush()
    {
        try
        {
            await _core.ScanAsync();
            Emit("state", _core.BuildState());
            RebuildTray();
        }
        catch (Exception ex) { _core.Store.Log("rescan failed: " + ex.Message); }
    }

    void ExitApp()
    {
        if (InvokeRequired) { BeginInvoke(ExitApp); return; }
        _exiting = true;
        Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_exiting && !IsCapture && e.CloseReason == CloseReason.UserClosing && S.CloseButton == "tray")
        {
            e.Cancel = true;
            HideToTray();
            return;
        }
        SaveBounds();
        _tray.Visible = false;
        _cts.Cancel();
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _tray.Dispose(); _trayMenu.Dispose(); _cts.Dispose(); }
        base.Dispose(disposing);
    }

    // ---------- tray ----------

    void RebuildTray()
    {
        if (InvokeRequired) { BeginInvoke(RebuildTray); return; }
        if (IsCapture) return;
        _trayMenu.Items.Clear();
        _trayMenu.RightToLeft = Ar ? RightToLeft.Yes : RightToLeft.No;
        var open = _trayMenu.Items.Add(Ar ? "افتح مجلس" : "Open Majlis", null, (_, _) => ShowFromTray());
        open.Font = new Font(_trayMenu.Font, FontStyle.Bold);
        var recent = _core.Store.Data.Games.Where(kv => kv.Value.LastPlayed > 0 && !kv.Value.Hidden)
            .OrderByDescending(kv => kv.Value.LastPlayed)
            .Select(kv => (meta: kv.Value, game: _core.FindGame(kv.Key)))
            .Where(x => x.game != null).Take(6).ToList();
        if (recent.Count > 0)
        {
            _trayMenu.Items.Add(new ToolStripSeparator());
            _trayMenu.Items.Add(new ToolStripLabel(Ar ? "آخر ما لعبت" : "Recently played") { ForeColor = ColorTranslator.FromHtml("#9C8C77") });
            foreach (var (meta, game) in recent)
            {
                var gid = game!.Id;
                _trayMenu.Items.Add(meta.CustomName ?? game.Name, null, (_, _) => LaunchFromTray(gid));
            }
        }
        _trayMenu.Items.Add(new ToolStripSeparator());
        _trayMenu.Items.Add(Ar ? "ابحث عن ألعاب جديدة" : "Look for new games", null, (_, _) => _ = RescanAndPush());
        _trayMenu.Items.Add(Ar ? "اقفل مجلس" : "Quit Majlis", null, (_, _) => ExitApp());
    }

    void LaunchFromTray(string id)
    {
        try
        {
            _core.LaunchGame(id);
            RebuildTray();
            Emit("state", _core.BuildState());
            if (S.AfterLaunch == "close") ExitApp();
        }
        catch (Exception ex)
        {
            _tray.ShowBalloonTip(4000, "Majlis", (Ar ? "ما اشتغلت اللعبة: " : "The game did not start: ") + ex.Message, ToolTipIcon.Warning);
        }
    }

    sealed class TrayRenderer : ToolStripProfessionalRenderer
    {
        public TrayRenderer() : base(new TrayColors()) { RoundedEdges = false; }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            if (e.Item is not ToolStripLabel) e.TextColor = e.Item.Enabled ? Fg : Color.Gray;
            base.OnRenderItemText(e);
        }
    }

    sealed class TrayColors : ProfessionalColorTable
    {
        static readonly Color Menu = ColorTranslator.FromHtml("#241C17");
        static readonly Color Hover = ColorTranslator.FromHtml("#3A2D22");
        public override Color ToolStripDropDownBackground => Menu;
        public override Color ImageMarginGradientBegin => Menu;
        public override Color ImageMarginGradientMiddle => Menu;
        public override Color ImageMarginGradientEnd => Menu;
        public override Color MenuBorder => ColorTranslator.FromHtml("#4A3A2C");
        public override Color MenuItemBorder => Hover;
        public override Color MenuItemSelected => Hover;
        public override Color SeparatorDark => ColorTranslator.FromHtml("#3A2D22");
        public override Color SeparatorLight => Menu;
    }

    // ---------- single instance pipe ----------

    void StartPipeServer()
    {
        var t = new Thread(() =>
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(Program.PipeName, PipeDirection.In, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    server.WaitForConnectionAsync(_cts.Token).GetAwaiter().GetResult();
                    using var r = new StreamReader(server);
                    var msg = r.ReadToEnd();
                    if (IsHandleCreated) BeginInvoke(() => OnPipe(msg));
                }
                catch (OperationCanceledException) { break; }
                catch { Thread.Sleep(250); }
            }
        }) { IsBackground = true, Name = "Majlis.Pipe" };
        t.Start();
    }

    async void OnPipe(string msg)
    {
        if (!msg.StartsWith("launch:")) { ShowFromTray(); return; }
        await EnsureScanned();
        LaunchFromTray(msg[7..]);
    }

    // ---------- capture (tests) ----------

    async Task DoCapture()
    {
        if (_captureDone) return;
        _captureDone = true;
        try
        {
            var cw = _web.CoreWebView2;
            await Task.Delay(400);
            if (_opts.CaptureView != null)
                await cw.ExecuteScriptAsync($"window.majlisTest && majlisTest.view({JsonSerializer.Serialize(_opts.CaptureView)})");
            if (_opts.CaptureJs != null)
            {
                var js = File.Exists(_opts.CaptureJs) ? File.ReadAllText(_opts.CaptureJs) : _opts.CaptureJs;
                var r = await cw.ExecuteScriptAsync(js);
                _core.Store.Log("capture js -> " + r);
            }
            await Task.Delay(Math.Max(0, _opts.CaptureWaitMs));
            await using (var fs = File.Create(_opts.CapturePath!))
                await cw.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs);
            ExitCode = 0;
        }
        catch (Exception ex)
        {
            _core.Store.Log("capture failed: " + ex);
            ExitCode = 3;
        }
        ExitApp();
    }

    async Task CaptureTimeout()
    {
        await Task.Delay(25000);
        if (_captureDone) return;
        _core.Store.Log("capture: ui never reported ready");
        ExitCode = 2;
        await DoCapture();
        ExitCode = 2;
    }
}
