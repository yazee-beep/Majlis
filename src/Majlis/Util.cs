using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace Majlis;

static class Util
{
    public static string Hash(string s) =>
        Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(s.ToLowerInvariant())))[..16].ToLowerInvariant();

    public static bool FileExists(string? p) => !string.IsNullOrWhiteSpace(p) && File.Exists(p);
    public static bool DirExists(string? p) => !string.IsNullOrWhiteSpace(p) && Directory.Exists(p);

    public static string NormPath(string p)
    {
        p = Environment.ExpandEnvironmentVariables(p.Trim().Trim('"')).Replace('/', '\\');
        try { return Path.GetFullPath(p).TrimEnd('\\'); } catch { return p; }
    }

    /// <summary>Splits registry-style icon strings: "\"C:\a.exe\",0" or C:\a.ico,-101.</summary>
    public static (string? path, int index) SplitIcon(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return (null, 0);
        s = s.Trim();
        int index = 0;
        string path;
        if (s.StartsWith('"'))
        {
            int end = s.IndexOf('"', 1);
            path = end > 0 ? s[1..end] : s.Trim('"');
            var rest = end > 0 ? s[(end + 1)..].Trim().TrimStart(',').Trim() : "";
            int.TryParse(rest, out index);
        }
        else
        {
            int comma = s.LastIndexOf(',');
            if (comma > 0 && int.TryParse(s[(comma + 1)..].Trim(), out var i)) { path = s[..comma]; index = i; }
            else path = s;
        }
        path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        return (path, index);
    }

    public static string? FirstExisting(params string?[] paths) => paths.FirstOrDefault(FileExists);

    public static string CleanShortcutName(string name)
    {
        name = System.Text.RegularExpressions.Regex.Replace(name,
            @"\s*-\s*(Shortcut|اختصار)(\s*\(\d+\))?$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        name = System.Text.RegularExpressions.Regex.Replace(name, @"\.exe$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return name.Trim();
    }

    public static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}

static class Reg
{
    public static RegistryKey? Open(RegistryHive hive, string path, RegistryView view = RegistryView.Registry64)
    {
        try { return RegistryKey.OpenBaseKey(hive, view).OpenSubKey(path); } catch { return null; }
    }

    public static string? Str(RegistryHive hive, string path, string name, RegistryView view = RegistryView.Registry64)
    {
        using var k = Open(hive, path, view);
        var v = k?.GetValue(name)?.ToString();
        return string.IsNullOrWhiteSpace(v) ? null : v;
    }
}

public sealed record UninstallEntry(string KeyName, string? DisplayName, string? Publisher,
    string? InstallLocation, string? DisplayIcon, string? UninstallString);

static class Uninstall
{
    const string Path = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    public static List<UninstallEntry> ReadAll()
    {
        var list = new List<UninstallEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (hive, view) in new[] {
                     (RegistryHive.LocalMachine, RegistryView.Registry64),
                     (RegistryHive.LocalMachine, RegistryView.Registry32),
                     (RegistryHive.CurrentUser, RegistryView.Registry64) })
        {
            using var root = Reg.Open(hive, Path, view);
            if (root == null) continue;
            foreach (var name in root.GetSubKeyNames())
            {
                try
                {
                    using var k = root.OpenSubKey(name);
                    if (k == null) continue;
                    var dn = k.GetValue("DisplayName")?.ToString();
                    if (!seen.Add(name + "|" + dn)) continue;
                    list.Add(new UninstallEntry(name, dn, k.GetValue("Publisher")?.ToString(),
                        k.GetValue("InstallLocation")?.ToString(), k.GetValue("DisplayIcon")?.ToString(),
                        k.GetValue("UninstallString")?.ToString()));
                }
                catch { }
            }
        }
        return list;
    }
}

/// <summary>Valve KeyValues text format (libraryfolders.vdf, appmanifest_*.acf, loginusers.vdf).</summary>
public sealed class VdfObject
{
    public List<KeyValuePair<string, object>> Items { get; } = new();

    public object? Get(string key) =>
        Items.FirstOrDefault(kv => string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase)).Value;

    public string? Str(string key) => Get(key) as string;
    public VdfObject? Obj(string key) => Get(key) as VdfObject;

    public void Set(string key, string value)
    {
        int i = Items.FindIndex(kv => string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase));
        if (i >= 0) Items[i] = new(Items[i].Key, value);
        else Items.Add(new(key, value));
    }

    public bool Has(string key) => Items.Any(kv => string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase));
}

public static class Vdf
{
    public static VdfObject Parse(string text)
    {
        int pos = 0;
        var root = new VdfObject();
        ParseInto(root, text, ref pos, topLevel: true);
        return root;
    }

    static void ParseInto(VdfObject obj, string t, ref int pos, bool topLevel)
    {
        while (true)
        {
            var key = NextToken(t, ref pos, out var kind);
            if (kind == TokKind.End) return;
            if (kind == TokKind.Close) { if (topLevel) continue; return; }
            if (kind == TokKind.Open) continue; // malformed; skip
            var val = NextToken(t, ref pos, out var vkind);
            if (vkind == TokKind.End) return;
            if (vkind == TokKind.Open)
            {
                var child = new VdfObject();
                ParseInto(child, t, ref pos, topLevel: false);
                obj.Items.Add(new(key!, child));
            }
            else if (vkind == TokKind.Str)
            {
                obj.Items.Add(new(key!, val!));
            }
            else if (vkind == TokKind.Close)
            {
                return;
            }
        }
    }

    enum TokKind { Str, Open, Close, End }

    static string? NextToken(string t, ref int pos, out TokKind kind)
    {
        while (pos < t.Length)
        {
            char c = t[pos];
            if (char.IsWhiteSpace(c)) { pos++; continue; }
            if (c == '/' && pos + 1 < t.Length && t[pos + 1] == '/')
            {
                while (pos < t.Length && t[pos] != '\n') pos++;
                continue;
            }
            if (c == '[') // conditional like [$WIN32]
            {
                while (pos < t.Length && t[pos] != ']') pos++;
                pos++;
                continue;
            }
            if (c == '{') { pos++; kind = TokKind.Open; return null; }
            if (c == '}') { pos++; kind = TokKind.Close; return null; }
            if (c == '"')
            {
                pos++;
                var sb = new StringBuilder();
                while (pos < t.Length && t[pos] != '"')
                {
                    if (t[pos] == '\\' && pos + 1 < t.Length)
                    {
                        char n = t[pos + 1];
                        sb.Append(n switch { 'n' => '\n', 't' => '\t', '\\' => '\\', '"' => '"', _ => n });
                        pos += 2;
                        continue;
                    }
                    sb.Append(t[pos++]);
                }
                pos++;
                kind = TokKind.Str;
                return sb.ToString();
            }
            int start = pos;
            while (pos < t.Length && !char.IsWhiteSpace(t[pos]) && t[pos] != '{' && t[pos] != '}' && t[pos] != '"') pos++;
            kind = TokKind.Str;
            return t[start..pos];
        }
        kind = TokKind.End;
        return null;
    }

    public static string Serialize(VdfObject root)
    {
        var sb = new StringBuilder();
        Write(sb, root, 0);
        return sb.ToString();
    }

    static void Write(StringBuilder sb, VdfObject obj, int depth)
    {
        var ind = new string('\t', depth);
        foreach (var (k, v) in obj.Items)
        {
            if (v is VdfObject child)
            {
                sb.Append(ind).Append('"').Append(Escape(k)).Append("\"\n");
                sb.Append(ind).Append("{\n");
                Write(sb, child, depth + 1);
                sb.Append(ind).Append("}\n");
            }
            else
            {
                sb.Append(ind).Append('"').Append(Escape(k)).Append("\"\t\t\"").Append(Escape((string)v)).Append("\"\n");
            }
        }
    }

    static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");
}

/// <summary>A single STA thread for shell COM work (shortcuts, icons).</summary>
sealed class StaWorker : IDisposable
{
    readonly BlockingCollection<Action> _queue = new();
    readonly Thread _thread;

    public StaWorker(string name)
    {
        _thread = new Thread(() =>
        {
            foreach (var a in _queue.GetConsumingEnumerable())
            {
                try { a(); } catch { }
            }
        }) { IsBackground = true, Name = name };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    public Task<T> Run<T>(Func<T> f)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Add(() =>
        {
            try { tcs.SetResult(f()); } catch (Exception e) { tcs.SetException(e); }
        });
        return tcs.Task;
    }

    public void Dispose() => _queue.CompleteAdding();
}

public sealed class Store
{
    public string DataDir { get; }
    public string CacheDir { get; }
    public string WebViewDir { get; }
    string FilePath => System.IO.Path.Combine(DataDir, "data.json");
    public UserData Data { get; private set; } = new();
    readonly object _lock = new();

    public Store()
    {
        var over = Environment.GetEnvironmentVariable("MAJLIS_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(over))
        {
            DataDir = over;
            CacheDir = System.IO.Path.Combine(over, "cache");
            WebViewDir = System.IO.Path.Combine(over, "webview");
        }
        else
        {
            DataDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Majlis");
            var local = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Majlis");
            CacheDir = System.IO.Path.Combine(local, "cache");
            WebViewDir = System.IO.Path.Combine(local, "webview");
        }
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(CacheDir);
        Load();
    }

    void Load()
    {
        try
        {
            if (File.Exists(FilePath))
                Data = JsonSerializer.Deserialize<UserData>(File.ReadAllText(FilePath), Util.Json) ?? new();
        }
        catch
        {
            try { File.Copy(FilePath, FilePath + ".broken", true); } catch { }
            Data = new();
        }
        Data.Normalize();
    }

    public void Save()
    {
        lock (_lock)
        {
            foreach (var k in Data.Games.Where(kv => kv.Value.IsEmpty).Select(kv => kv.Key).ToList())
                Data.Games.Remove(k);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Data, Util.Json));
            File.Move(tmp, FilePath, true);
        }
    }

    public GameMeta Meta(string id)
    {
        if (!Data.Games.TryGetValue(id, out var m)) { m = new GameMeta(); Data.Games[id] = m; }
        return m;
    }

    public GameMeta? PeekMeta(string id) => Data.Games.GetValueOrDefault(id);

    public void Log(string msg)
    {
        try
        {
            var p = System.IO.Path.Combine(DataDir, "log.txt");
            if (File.Exists(p) && new FileInfo(p).Length > 512 * 1024) File.Delete(p);
            File.AppendAllText(p, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {msg}\n");
        }
        catch { }
    }
}
