using System.Collections.Concurrent;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace Majlis;

public sealed record ShortcutInfo(string? Target, string? Args, string? WorkingDir, string? IconPath, int IconIndex);

static class ShellLink
{
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    class CShellLink { }

    const uint SLGP_RAWPATH = 0x4;

    /// <summary>Must run on an STA thread.</summary>
    public static ShortcutInfo Read(string lnkPath)
    {
        var link = (IShellLinkW)new CShellLink();
        try
        {
            ((IPersistFile)link).Load(lnkPath, 0);
            var sb = new StringBuilder(1024);
            link.GetPath(sb, sb.Capacity, IntPtr.Zero, SLGP_RAWPATH);
            var target = Expand(sb.ToString());
            sb.Clear(); link.GetArguments(sb, sb.Capacity);
            var args = sb.ToString();
            sb.Clear(); link.GetWorkingDirectory(sb, sb.Capacity);
            var wd = Expand(sb.ToString());
            sb.Clear(); link.GetIconLocation(sb, sb.Capacity, out var idx);
            var icon = Expand(sb.ToString());
            return new ShortcutInfo(target, NullIfEmpty(args), wd, icon, idx);
        }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    /// <summary>Must run on an STA thread.</summary>
    public static void Create(string lnkPath, string target, string? args, string? workingDir, string? iconPath, int iconIndex)
    {
        var link = (IShellLinkW)new CShellLink();
        try
        {
            link.SetPath(target);
            if (!string.IsNullOrEmpty(args)) link.SetArguments(args);
            if (!string.IsNullOrEmpty(workingDir)) link.SetWorkingDirectory(workingDir);
            if (!string.IsNullOrEmpty(iconPath)) link.SetIconLocation(iconPath, iconIndex);
            ((IPersistFile)link).Save(lnkPath, true);
        }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    static string? Expand(string s) => string.IsNullOrWhiteSpace(s) ? null : Environment.ExpandEnvironmentVariables(s);
    static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s;
}

sealed class IconService
{
    readonly string _dir;
    readonly StaWorker _sta;
    readonly ConcurrentDictionary<string, Task<string?>> _inflight = new();

    public IconService(string cacheDir, StaWorker sta)
    {
        _dir = Path.Combine(cacheDir, "icons");
        Directory.CreateDirectory(_dir);
        _sta = sta;
    }

    public Task<string?> GetPngAsync(string src, int index)
    {
        long stamp = 0;
        try { stamp = File.GetLastWriteTimeUtc(src).Ticks; } catch { }
        var key = Util.Hash($"{src}|{index}|{stamp}|v2");
        var outPath = Path.Combine(_dir, key + ".png");
        if (File.Exists(outPath)) return Task.FromResult<string?>(outPath);
        return _inflight.GetOrAdd(key, _ => _sta.Run(() => Extract(src, index, outPath)));
    }

    static string? Extract(string src, int index, string outPath)
    {
        if (!File.Exists(src) && !Directory.Exists(src)) return null;
        Bitmap? bmp = null;
        var ext = Path.GetExtension(src).ToLowerInvariant();
        try
        {
            if (ext is ".exe" or ".dll" or ".ico" or ".icl") bmp = ExtractIcon(src, index, 256);
            bmp ??= ShellImage(src, 256);
            if (bmp == null) return null;
            bmp.Save(outPath, ImageFormat.Png);
            return outPath;
        }
        catch { return null; }
        finally { bmp?.Dispose(); }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern uint PrivateExtractIcons(string szFileName, int nIconIndex, int cxIcon, int cyIcon,
        IntPtr[] phicon, uint[] piconid, uint nIcons, uint flags);

    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

    static Bitmap? ExtractIcon(string file, int index, int size)
    {
        var h = new IntPtr[1];
        var ids = new uint[1];
        uint n = PrivateExtractIcons(file, index, size, size, h, ids, 1, 0);
        if (n == 0 || n == 0xFFFFFFFF || h[0] == IntPtr.Zero) return null;
        try
        {
            using var ic = Icon.FromHandle(h[0]);
            var b = ic.ToBitmap();
            if (IsBlank(b)) { b.Dispose(); return null; }
            return b;
        }
        finally { DestroyIcon(h[0]); }
    }

    static bool IsBlank(Bitmap b)
    {
        for (int y = 0; y < b.Height; y += 4)
            for (int x = 0; x < b.Width; x += 4)
                if (b.GetPixel(x, y).A > 16) return false;
        return true;
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm);
    }

    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public IntPtr bmBits; }

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER
    {
        public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DIBSECTION
    {
        public BITMAP dsBm; public BITMAPINFOHEADER dsBmih;
        public uint dsBitfields0, dsBitfields1, dsBitfields2; public IntPtr dshSection; public uint dsOffset;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);

    [DllImport("gdi32.dll")] static extern int GetObject(IntPtr h, int c, ref DIBSECTION ds);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);

    const int SIIGBF_BIGGERSIZEOK = 0x1, SIIGBF_ICONONLY = 0x4;

    static Bitmap? ShellImage(string path, int size)
    {
        IShellItemImageFactory? f = null;
        IntPtr hbm = IntPtr.Zero;
        try
        {
            SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out f);
            if (f.GetImage(new SIZE { cx = size, cy = size }, SIIGBF_ICONONLY | SIIGBF_BIGGERSIZEOK, out hbm) != 0 || hbm == IntPtr.Zero)
                return null;
            var ds = new DIBSECTION();
            if (GetObject(hbm, Marshal.SizeOf<DIBSECTION>(), ref ds) == 0 || ds.dsBm.bmBits == IntPtr.Zero || ds.dsBm.bmBitsPixel != 32)
                return Image.FromHbitmap(hbm);
            int w = ds.dsBm.bmWidth, h = ds.dsBm.bmHeight, stride = ds.dsBm.bmWidthBytes;
            bool bottomUp = ds.dsBmih.biHeight > 0;
            var scan0 = bottomUp ? ds.dsBm.bmBits + (h - 1) * stride : ds.dsBm.bmBits;
            using var view = new Bitmap(w, h, bottomUp ? -stride : stride, PixelFormat.Format32bppPArgb, scan0);
            var result = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(result)) g.DrawImage(view, 0, 0, w, h);
            if (IsBlank(result)) { result.Dispose(); return null; }
            return result;
        }
        catch { return null; }
        finally
        {
            if (hbm != IntPtr.Zero) DeleteObject(hbm);
            if (f != null) Marshal.FinalReleaseComObject(f);
        }
    }
}

static class NativeUi
{
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public static void StyleTitleBar(IntPtr hwnd, Color caption, Color text, bool dark = true)
    {
        int on = dark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, 20, ref on, 4); // immersive dark mode
        int cap = caption.R | (caption.G << 8) | (caption.B << 16);
        DwmSetWindowAttribute(hwnd, 35, ref cap, 4); // caption color (Win11)
        int txt = text.R | (text.G << 8) | (text.B << 16);
        DwmSetWindowAttribute(hwnd, 36, ref txt, 4); // caption text color
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    static extern int SHLoadIndirectString(string pszSource, StringBuilder pszOutBuf, int cchOutBuf, IntPtr ppvReserved);

    public static string? LoadIndirect(string source)
    {
        var sb = new StringBuilder(1024);
        try { return SHLoadIndirectString(source, sb, sb.Capacity, IntPtr.Zero) == 0 && sb.Length > 0 ? sb.ToString() : null; }
        catch { return null; }
    }

    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
}
