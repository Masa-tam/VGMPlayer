using System.IO;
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
    private MenuItem? _showItem;
    private MenuItem? _playPauseItem;
    private MenuItem? _prevItem;
    private MenuItem? _nextItem;
    private MenuItem? _exitItem;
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

        _hIcon = LoadAppIcon(out _ownsIcon);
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

    public void RefreshLocalization()
    {
        if (_showItem is not null) _showItem.Header = VGMPlayer.Core.AppLanguage.T("表示 / 復元", "Show / Restore");
        if (_playPauseItem is not null) _playPauseItem.Header = VGMPlayer.Core.AppLanguage.T("再生 / 一時停止", "Play / Pause");
        if (_prevItem is not null) _prevItem.Header = VGMPlayer.Core.AppLanguage.T("前の曲", "Previous Track");
        if (_nextItem is not null) _nextItem.Header = VGMPlayer.Core.AppLanguage.T("次の曲", "Next Track");
        if (_exitItem is not null) _exitItem.Header = VGMPlayer.Core.AppLanguage.T("終了", "Exit");
    }

    private ContextMenu BuildMenu()
    {
        var menu = new ContextMenu();

        _showItem = new MenuItem();
        _showItem.Click += (_, _) => ShowRequested?.Invoke();

        _playPauseItem = new MenuItem();
        _playPauseItem.Click += (_, _) => PlayPauseRequested?.Invoke();

        _prevItem = new MenuItem();
        _prevItem.Click += (_, _) => PreviousRequested?.Invoke();

        _nextItem = new MenuItem();
        _nextItem.Click += (_, _) => NextRequested?.Invoke();

        _exitItem = new MenuItem();
        _exitItem.Click += (_, _) => ExitRequested?.Invoke();

        RefreshLocalization();

        menu.Items.Add(_showItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(_playPauseItem);
        menu.Items.Add(_prevItem);
        menu.Items.Add(_nextItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(_exitItem);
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

    private static IntPtr LoadAppIcon(out bool ownsIcon)
    {
        try
        {
            var uri = new Uri("pack://application:,,,/Assets/VGMPlayer.ico", UriKind.Absolute);
            var streamInfo = Application.GetResourceStream(uri);
            if (streamInfo?.Stream is not null)
            {
                using var ms = new MemoryStream();
                streamInfo.Stream.CopyTo(ms);
                byte[] ico = ms.ToArray();
                IntPtr hIcon = CreateIconFromIcoBytes(ico, desiredSize: 32);
                if (hIcon != IntPtr.Zero)
                {
                    ownsIcon = true;
                    return hIcon;
                }
            }
        }
        catch
        {
            // Fall back to procedural icon below
        }

        return CreateWaveformIcon(out ownsIcon);
    }

    private static IntPtr CreateIconFromIcoBytes(byte[] ico, int desiredSize)
    {
        if (ico.Length < 6)
            return IntPtr.Zero;

        ushort count = BitConverter.ToUInt16(ico, 4);
        int bestOffset = -1;
        int bestLength = 0;
        int bestDiff = int.MaxValue;

        for (int i = 0; i < count; i++)
        {
            int entry = 6 + i * 16;
            if (entry + 16 > ico.Length)
                break;

            int w = ico[entry] == 0 ? 256 : ico[entry];
            int length = BitConverter.ToInt32(ico, entry + 8);
            int offset = BitConverter.ToInt32(ico, entry + 12);
            if (offset < 0 || length <= 0 || offset + length > ico.Length)
                continue;

            int diff = Math.Abs(w - desiredSize);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                bestOffset = offset;
                bestLength = length;
            }
        }

        if (bestOffset < 0)
            return IntPtr.Zero;

        byte[] frame = new byte[bestLength];
        Buffer.BlockCopy(ico, bestOffset, frame, 0, bestLength);
        return CreateIconFromResourceEx(frame, (uint)frame.Length, fIcon: true, 0x00030000, desiredSize, desiredSize, 0);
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

        try { _menu.IsOpen = false; } catch { }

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
    private static extern IntPtr CreateIconFromResourceEx(
        byte[] pbIconBits,
        uint cbIconBits,
        [MarshalAs(UnmanagedType.Bool)] bool fIcon,
        uint dwVersion,
        int cxDesired,
        int cyDesired,
        uint uFlags);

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
