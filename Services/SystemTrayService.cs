using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace SwarmDesk.Services;

/// <summary>
/// Pure Win32 Shell_NotifyIconW system tray integration (zero WinForms dependency).
/// Creates a lightweight message-only window so tray interactions and context menus work
/// even when the main WPF window is hidden/minimized to tray.
/// </summary>
public sealed class SystemTrayService : IDisposable
{
    private const uint TrayIconId = 1001;
    private const uint CmdOpen = 1;
    private const uint CmdQuickOrganize = 2;
    private const uint CmdQuickArrange = 3;
    private const uint CmdRestore = 4;
    private const uint CmdExit = 5;

    private HwndSource? _messageWindow;
    private IntPtr _customIconHandle = IntPtr.Zero;
    private bool _isAdded;
    private bool _disposed;

    public event Action? OpenRequested;
    public event Action? QuickOrganizeRequested;
    public event Action? QuickArrangeOnlyRequested;
    public event Action? RestoreSnapshotRequested;
    public event Action? ExitRequested;

    public bool IsVisible => _isAdded;

    public void Show(string tooltip = "SwarmDesk — AI Desktop Organizer")
    {
        if (_disposed || _isAdded)
            return;

        try
        {
            var parameters = new HwndSourceParameters("SwarmDeskTrayHost")
            {
                Width = 0,
                Height = 0,
                WindowStyle = 0
            };
            _messageWindow = new HwndSource(parameters);
            _messageWindow.AddHook(WndProc);

            IntPtr hIcon = LoadTrayIcon();
            var data = new Win32Native.NOTIFYICONDATAW
            {
                cbSize = Marshal.SizeOf<Win32Native.NOTIFYICONDATAW>(),
                hWnd = _messageWindow.Handle,
                uID = TrayIconId,
                uFlags = Win32Native.NIF_MESSAGE | Win32Native.NIF_ICON | Win32Native.NIF_TIP,
                uCallbackMessage = Win32Native.WM_TRAYICON,
                hIcon = hIcon,
                szTip = tooltip.Length > 127 ? tooltip[..127] : tooltip
            };

            _isAdded = Win32Native.Shell_NotifyIconW(Win32Native.NIM_ADD, ref data);
        }
        catch
        {
            _isAdded = false;
        }
    }

    public void Hide()
    {
        if (!_isAdded || _messageWindow is null)
            return;

        try
        {
            var data = new Win32Native.NOTIFYICONDATAW
            {
                cbSize = Marshal.SizeOf<Win32Native.NOTIFYICONDATAW>(),
                hWnd = _messageWindow.Handle,
                uID = TrayIconId
            };
            Win32Native.Shell_NotifyIconW(Win32Native.NIM_DELETE, ref data);
        }
        catch
        {
        }
        finally
        {
            _isAdded = false;
            _messageWindow.RemoveHook(WndProc);
            _messageWindow.Dispose();
            _messageWindow = null;

            if (_customIconHandle != IntPtr.Zero)
            {
                Win32Native.DestroyIcon(_customIconHandle);
                _customIconHandle = IntPtr.Zero;
            }
        }
    }

    private IntPtr LoadTrayIcon()
    {
        try
        {
            var uri = new Uri("pack://application:,,,/SwarmDesk;component/Assets/SwarmDesk.ico", UriKind.Absolute);
            var streamInfo = Application.GetResourceStream(uri);
            if (streamInfo is not null)
            {
                string tempIco = Path.Combine(Path.GetTempPath(), "SwarmDesk_tray.ico");
                using (var fs = File.Create(tempIco))
                {
                    streamInfo.Stream.CopyTo(fs);
                }

                IntPtr h = Win32Native.LoadImage(
                    IntPtr.Zero,
                    tempIco,
                    Win32Native.IMAGE_ICON,
                    16,
                    16,
                    Win32Native.LR_LOADFROMFILE);
                if (h != IntPtr.Zero)
                {
                    _customIconHandle = h;
                    return h;
                }
            }
        }
        catch
        {
        }

        return Win32Native.LoadIcon(IntPtr.Zero, Win32Native.IDI_APPLICATION);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if ((uint)msg == Win32Native.WM_TRAYICON)
        {
            int mouseMsg = lParam.ToInt32() & 0xFFFF;
            if (mouseMsg == Win32Native.WM_LBUTTONDBLCLK)
            {
                handled = true;
                OpenRequested?.Invoke();
            }
            else if (mouseMsg == Win32Native.WM_RBUTTONUP || mouseMsg == Win32Native.WM_CONTEXTMENU)
            {
                handled = true;
                ShowNativeContextMenu(hwnd);
            }
        }

        return IntPtr.Zero;
    }

    private void ShowNativeContextMenu(IntPtr hwnd)
    {
        IntPtr menu = Win32Native.CreatePopupMenu();
        if (menu == IntPtr.Zero)
            return;

        try
        {
            Win32Native.AppendMenu(menu, Win32Native.MF_STRING, new UIntPtr(CmdOpen), "Open SwarmDesk");
            Win32Native.AppendMenu(menu, Win32Native.MF_SEPARATOR, UIntPtr.Zero, null);
            Win32Native.AppendMenu(menu, Win32Native.MF_STRING, new UIntPtr(CmdQuickOrganize), "Quick Organize Now");
            Win32Native.AppendMenu(menu, Win32Native.MF_STRING, new UIntPtr(CmdQuickArrange), "Quick Arrange Icons Only");
            Win32Native.AppendMenu(menu, Win32Native.MF_STRING, new UIntPtr(CmdRestore), "Restore Last Snapshot");
            Win32Native.AppendMenu(menu, Win32Native.MF_SEPARATOR, UIntPtr.Zero, null);
            Win32Native.AppendMenu(menu, Win32Native.MF_STRING, new UIntPtr(CmdExit), "Exit SwarmDesk");

            Win32Native.GetCursorPos(out var pt);
            Win32Native.SetForegroundWindow(hwnd);
            uint cmd = Win32Native.TrackPopupMenuEx(
                menu,
                Win32Native.TPM_RIGHTBUTTON | Win32Native.TPM_RETURNCMD | Win32Native.TPM_NONOTIFY,
                pt.X,
                pt.Y,
                hwnd,
                IntPtr.Zero);

            switch (cmd)
            {
                case CmdOpen:
                    OpenRequested?.Invoke();
                    break;
                case CmdQuickOrganize:
                    QuickOrganizeRequested?.Invoke();
                    break;
                case CmdQuickArrange:
                    QuickArrangeOnlyRequested?.Invoke();
                    break;
                case CmdRestore:
                    RestoreSnapshotRequested?.Invoke();
                    break;
                case CmdExit:
                    ExitRequested?.Invoke();
                    break;
            }
        }
        finally
        {
            Win32Native.DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Hide();
    }
}
