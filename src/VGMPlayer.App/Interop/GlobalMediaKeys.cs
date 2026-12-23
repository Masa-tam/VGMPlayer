using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace VGMPlayer.App.Interop;

public sealed class GlobalMediaKeys : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const uint ModNoRepeat = 0x4000;

    private const int IdPlayPause = 0x5101;
    private const int IdNext = 0x5102;
    private const int IdPrev = 0x5103;
    private const int IdStop = 0x5104;

    private const uint VkMediaNextTrack = 0xB0;
    private const uint VkMediaPrevTrack = 0xB1;
    private const uint VkMediaStop = 0xB2;
    private const uint VkMediaPlayPause = 0xB3;

    private readonly HwndSource _source;
    private readonly IntPtr _hwnd;
    private readonly List<int> _registeredIds = [];
    private bool _disposed;

    public event Action? PlayPausePressed;
    public event Action? NextPressed;
    public event Action? PreviousPressed;
    public event Action? StopPressed;

    public GlobalMediaKeys(Window window)
    {
        var helper = new WindowInteropHelper(window);
        _hwnd = helper.EnsureHandle();
        _source = HwndSource.FromHwnd(_hwnd) ?? throw new InvalidOperationException("Window handle unavailable.");
        _source.AddHook(WndProc);

        TryRegister(IdPlayPause, VkMediaPlayPause);
        TryRegister(IdNext, VkMediaNextTrack);
        TryRegister(IdPrev, VkMediaPrevTrack);
        TryRegister(IdStop, VkMediaStop);
    }

    private void TryRegister(int id, uint vk)
    {
        if (RegisterHotKey(_hwnd, id, ModNoRepeat, vk))
            _registeredIds.Add(id);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey)
        {
            switch (wParam.ToInt32())
            {
                case IdPlayPause:
                    PlayPausePressed?.Invoke();
                    handled = true;
                    break;
                case IdNext:
                    NextPressed?.Invoke();
                    handled = true;
                    break;
                case IdPrev:
                    PreviousPressed?.Invoke();
                    handled = true;
                    break;
                case IdStop:
                    StopPressed?.Invoke();
                    handled = true;
                    break;
            }
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        foreach (int id in _registeredIds)
            UnregisterHotKey(_hwnd, id);
        _registeredIds.Clear();

        _source.RemoveHook(WndProc);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
