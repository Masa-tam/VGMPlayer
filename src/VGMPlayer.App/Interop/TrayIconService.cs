using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;

namespace VGMPlayer.App.Interop;

/// <summary>
/// Pure Win32 Shell_NotifyIconW tray icon service (no WinForms dependency).
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;
    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;

    private const int WmTrayCallback = 0x0400 + 0x421;
    private const int WmLButtonUp = 0x0202;
    private const int WmLButtonDblClk = 0x0203;
    private const int WmRButtonUp = 0x0205;
    private const int WmContextMenu = 0x007B;

    private readonly Window _window;
    private readonly IntPtr _hwnd;
    private readonly HwndSource _source;
    private readonly IntPtr _hIcon;
    private readonly bool _ownsIcon;
    private readonly ContextMenu _menu;
    private bool _added;
    private bool _disposed;

    public event Action? ShowRequested;
    public event Action? PlayPauseRequested;
    public event Action? NextRequested;
    public event Action? PreviousRequested;
    public event Action? ExitRequested;

    public TrayIconService(Window window, string tooltip = "VGMPlayer")
    {
        _window = window;
        var helper = new WindowInteropHelper(window);
        _hwnd = helper.EnsureHandle();
        _source = HwndSource.FromHwnd(_hwnd) ?? throw new InvalidOperationException("Window handle unavailable.");
        _source.AddHook(WndProc);

        _hIcon = CreateWaveformIcon(out _ownsIcon);
        _menu = BuildMenu();

        var data = CreateNotifyIconData(tooltip);
        _added = Shell_NotifyIconW(NimAdd, ref data);
    }

    public void UpdateTooltip(string tooltip)
    {
        if (!_added || _disposed)
            return;
        var data = CreateNotifyIconData(tooltip);
        Shell_NotifyIconW(NimModify, ref data);
    }

    private ContextMenu BuildMenu()
    {
        var menu = new ContextMenu();

        var show = new MenuItem { Header = "表示 / 復元" };
        show.Click += (_, _) => ShowRequested?.Invoke();

        var playPause = new MenuItem { Header = "再生 / 一時停止" };
        playPause.Click += (_, _) => PlayPauseRequested?.Invoke();

        var prev = new MenuItem { Header = "前の曲" };
        prev.Click += (_, _) => PreviousRequested?.Invoke();

        var next = new MenuItem { Header = "次の曲" };
        next.Click += (_, _) => NextRequested?.Invoke();

        var exit = new MenuItem { Header = "終了" };
        exit.Click += (_, _) => ExitRequested?.Invoke();

        menu.Items.Add(show);
        menu.Items.Add(new Separator());
        menu.Items.Add(playPause);
        menu.Items.Add(prev);
        menu.Items.Add(next);
        menu.Items.Add(new Separator());
        menu.Items.Add(exit);
        return menu;
    }

    private NotifyIconData CreateNotifyIconData(string tip)
    {
        return new NotifyIconData
        {
            cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = NifMessage | NifIcon | NifTip,
            uCallbackMessage = WmTrayCallback,
            hIcon = _hIcon,
            szTip = tip.Length > 127 ? tip[..127] : tip,
        };
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmTrayCallback)
        {
            int mouseMsg = lParam.ToInt32() & 0xFFFF;
            if (mouseMsg is WmLButtonUp or WmLButtonDblClk)
            {
                ShowRequested?.Invoke();
                handled = true;
            }
            else if (mouseMsg is WmRButtonUp or WmContextMenu)
            {
                SetForegroundWindow(_hwnd);
                _menu.Placement = PlacementMode.MousePoint;
                _menu.IsOpen = true;
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    private static IntPtr CreateWaveformIcon(out bool ownsIcon)
    {
        const int size = 32;
        uint[] pixels = new uint[size * size];

        // Draw a sleek rounded dark badge with a cyan square-wave chiptune glyph
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                double dx = Math.Max(0, Math.Abs(x - 15.5) - 10.5);
                double dy = Math.Max(0, Math.Abs(y - 15.5) - 10.5);
                if (dx * dx + dy * dy <= 25.0)
                    pixels[y * size + x] = 0xFF1B2332u;
            }
        }

        // Draw cyan square wave
        DrawRect(pixels, size, 5, 16, 4, 2, 0xFF38BDF8u);
        DrawRect(pixels, size, 8, 8, 2, 10, 0xFF38BDF8u);
        DrawRect(pixels, size, 8, 8, 8, 2, 0xFF38BDF8u);
        DrawRect(pixels, size, 15, 8, 2, 16, 0xFF38BDF8u);
        DrawRect(pixels, size, 15, 22, 8, 2, 0xFF38BDF8u);
        DrawRect(pixels, size, 22, 16, 2, 8, 0xFF38BDF8u);
        DrawRect(pixels, size, 22, 16, 5, 2, 0xFF38BDF8u);

        IntPtr hColor = CreateBitmap(size, size, 1, 32, pixels);
        if (hColor == IntPtr.Zero)
        {
            ownsIcon = false;
            return LoadIconW(IntPtr.Zero, (IntPtr)32512); // IDI_APPLICATION
        }

        byte[] mask = new byte[(size * size) / 8];
        IntPtr hMask = CreateBitmap(size, size, 1, 1, mask);
        var info = new IconInfo
        {
            fIcon = true,
            hbmColor = hColor,
            hbmMask = hMask,
        };
        IntPtr hIcon = CreateIconIndirect(ref info);
        DeleteObject(hColor);
        if (hMask != IntPtr.Zero)
            DeleteObject(hMask);

        if (hIcon == IntPtr.Zero)
        {
            ownsIcon = false;
            return LoadIconW(IntPtr.Zero, (IntPtr)32512);
        }

        ownsIcon = true;
        return hIcon;
    }

    private static void DrawRect(uint[] buf, int size, int x0, int y0, int w, int h, uint color)
    {
        for (int y = y0; y < Math.Min(size, y0 + h); y++)
        {
            for (int x = x0; x < Math.Min(size, x0 + w); x++)
            {
                if (x >= 0 && y >= 0)
                    buf[y * size + x] = color;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        if (_added)
        {
            var data = new NotifyIconData
            {
                cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
                hWnd = _hwnd,
                uID = 1,
            };
            Shell_NotifyIconW(NimDelete, ref data);
            _added = false;
        }

        _source.RemoveHook(WndProc);
        if (_ownsIcon && _hIcon != IntPtr.Zero)
            DestroyIcon(_hIcon);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        [MarshalAs(UnmanagedType.Bool)]
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NotifyIconData lpData);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("user32.dll")]
    private static extern IntPtr CreateIconIndirect(ref IconInfo piconinfo);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateBitmap(int nWidth, int nHeight, uint cPlanes, uint cBitsPerPel, uint[] lpvBits);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateBitmap(int nWidth, int nHeight, uint cPlanes, uint cBitsPerPel, byte[] lpvBits);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);
}
