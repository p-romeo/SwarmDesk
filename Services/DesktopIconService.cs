using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace SwarmDesk.Services;

public record RawDesktopIcon(int Index, string Name, int ScreenX, int ScreenY);

public sealed class DesktopIconService
{
    public IntPtr FindDesktopListView(out IntPtr defViewHwnd)
    {
        defViewHwnd = IntPtr.Zero;

        IntPtr progman = Win32Native.FindWindow("Progman", null);
        if (progman != IntPtr.Zero)
        {
            IntPtr defView = Win32Native.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (defView == IntPtr.Zero)
            {
                // Windows 11 24H2+ can host WorkerW as a child of Progman
                IntPtr workerChild = Win32Native.FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
                while (workerChild != IntPtr.Zero && defView == IntPtr.Zero)
                {
                    defView = Win32Native.FindWindowEx(workerChild, IntPtr.Zero, "SHELLDLL_DefView", null);
                    if (defView == IntPtr.Zero)
                        workerChild = Win32Native.FindWindowEx(progman, workerChild, "WorkerW", null);
                }
            }

            if (defView != IntPtr.Zero)
            {
                IntPtr lv = Win32Native.FindWindowEx(defView, IntPtr.Zero, "SysListView32", "FolderView");
                if (lv == IntPtr.Zero)
                    lv = Win32Native.FindWindowEx(defView, IntPtr.Zero, "SysListView32", null);
                if (lv != IntPtr.Zero)
                {
                    defViewHwnd = defView;
                    return lv;
                }
            }
        }

        IntPtr foundLv = IntPtr.Zero;
        IntPtr foundDef = IntPtr.Zero;
        Win32Native.EnumWindows((hwnd, _) =>
        {
            IntPtr defView = Win32Native.FindWindowEx(hwnd, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (defView != IntPtr.Zero)
            {
                IntPtr lv = Win32Native.FindWindowEx(defView, IntPtr.Zero, "SysListView32", "FolderView");
                if (lv == IntPtr.Zero)
                    lv = Win32Native.FindWindowEx(defView, IntPtr.Zero, "SysListView32", null);
                if (lv != IntPtr.Zero)
                {
                    foundLv = lv;
                    foundDef = defView;
                    return false;
                }
            }
            return true;
        }, IntPtr.Zero);

        defViewHwnd = foundDef;
        return foundLv;
    }

    public IntPtr FindDesktopListView() => FindDesktopListView(out _);

    public bool IsAutoArrangeEnabled()
    {
        IntPtr lv = FindDesktopListView();
        if (lv == IntPtr.Zero) return false;
        long style = Win32Native.GetWindowLongPtr(lv, Win32Native.GWL_STYLE).ToInt64();
        return (style & Win32Native.LVS_AUTOARRANGE) != 0;
    }

    public bool IsSnapToGridEnabled()
    {
        IntPtr lv = FindDesktopListView();
        if (lv == IntPtr.Zero) return false;
        long exStyle = Win32Native.SendMessage(lv, Win32Native.LVM_GETEXTENDEDLISTVIEWSTYLE, IntPtr.Zero, IntPtr.Zero).ToInt64();
        return (exStyle & Win32Native.LVS_EX_SNAPTOGRID) != 0;
    }

    public void SetSnapToGrid(bool enabled)
    {
        IntPtr lv = FindDesktopListView();
        if (lv == IntPtr.Zero) return;
        Win32Native.SendMessage(
            lv,
            Win32Native.LVM_SETEXTENDEDLISTVIEWSTYLE,
            (IntPtr)Win32Native.LVS_EX_SNAPTOGRID,
            enabled ? (IntPtr)Win32Native.LVS_EX_SNAPTOGRID : IntPtr.Zero);
    }

    public (int SpacingX, int SpacingY) GetIconSpacing()
    {
        IntPtr lv = FindDesktopListView();
        if (lv == IntPtr.Zero) return (96, 104);

        long packed = Win32Native.SendMessage(lv, Win32Native.LVM_GETITEMSPACING, IntPtr.Zero, IntPtr.Zero).ToInt64();
        int sx = (int)(packed & 0xFFFF);
        int sy = (int)((packed >> 16) & 0xFFFF);

        if (sx < 48 || sx > 500) sx = 96;
        if (sy < 48 || sy > 500) sy = 104;
        return (sx, sy);
    }

    public List<RawDesktopIcon> GetDesktopIcons()
    {
        var result = new List<RawDesktopIcon>();
        IntPtr lv = FindDesktopListView();
        if (lv == IntPtr.Zero) return result;

        int count = Win32Native.SendMessage(lv, Win32Native.LVM_GETITEMCOUNT, IntPtr.Zero, IntPtr.Zero).ToInt32();
        if (count <= 0) return result;

        Win32Native.GetWindowThreadProcessId(lv, out uint pid);
        if (pid == 0) return result;

        IntPtr hProc = Win32Native.OpenProcess(Win32Native.PROCESS_VM_ALL, false, pid);
        if (hProc == IntPtr.Zero) return result;

        int lvItemSize = Marshal.SizeOf<Win32Native.LVITEM64>();
        const int maxChars = 512;
        int textBufferBytes = maxChars * 2;
        int pointBytes = Marshal.SizeOf<Win32Native.POINT>();
        int totalAlloc = lvItemSize + textBufferBytes + pointBytes;

        IntPtr remoteMem = Win32Native.VirtualAllocEx(
            hProc,
            IntPtr.Zero,
            (UIntPtr)totalAlloc,
            Win32Native.MEM_COMMIT | Win32Native.MEM_RESERVE,
            Win32Native.PAGE_READWRITE);

        if (remoteMem == IntPtr.Zero)
        {
            Win32Native.CloseHandle(hProc);
            return result;
        }

        try
        {
            IntPtr remoteLvItem = remoteMem;
            IntPtr remoteText = IntPtr.Add(remoteMem, lvItemSize);
            IntPtr remotePoint = IntPtr.Add(remoteMem, lvItemSize + textBufferBytes);

            byte[] lvBytes = new byte[lvItemSize];
            byte[] textBytes = new byte[textBufferBytes];
            byte[] pointBytesBuf = new byte[pointBytes];

            for (int i = 0; i < count; i++)
            {
                var lvi = new Win32Native.LVITEM64
                {
                    mask = 0x0001, // LVIF_TEXT
                    iItem = i,
                    iSubItem = 0,
                    pszText = remoteText,
                    cchTextMax = maxChars
                };

                StructToBytes(lvi, lvBytes);
                Win32Native.WriteProcessMemory(hProc, remoteLvItem, lvBytes, (UIntPtr)lvItemSize, out _);

                int charCount = Win32Native.SendMessage(lv, Win32Native.LVM_GETITEMTEXTW, (IntPtr)i, remoteLvItem).ToInt32();
                string name = string.Empty;
                if (charCount > 0)
                {
                    int bytesToRead = Math.Min(charCount * 2, textBufferBytes);
                    if (Win32Native.ReadProcessMemory(hProc, remoteText, textBytes, (UIntPtr)bytesToRead, out _))
                    {
                        name = Encoding.Unicode.GetString(textBytes, 0, bytesToRead).TrimEnd('\0');
                    }
                }

                Win32Native.SendMessage(lv, Win32Native.LVM_GETITEMPOSITION, (IntPtr)i, remotePoint);
                int screenX = 0, screenY = 0;
                if (Win32Native.ReadProcessMemory(hProc, remotePoint, pointBytesBuf, (UIntPtr)pointBytes, out _))
                {
                    var pt = BytesToStruct<Win32Native.POINT>(pointBytesBuf);
                    Win32Native.ClientToScreen(lv, ref pt);
                    screenX = pt.X;
                    screenY = pt.Y;
                }

                result.Add(new RawDesktopIcon(i, name, screenX, screenY));
            }
        }
        finally
        {
            Win32Native.VirtualFreeEx(hProc, remoteMem, UIntPtr.Zero, Win32Native.MEM_RELEASE);
            Win32Native.CloseHandle(hProc);
        }

        return result;
    }

    public void RefreshDesktop()
    {
        string userDesktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        // Notify Explorer of filesystem additions/removals without sending VK_F5.
        // Posting VK_F5 to SHELLDLL_DefView causes Explorer to reload its cached layout
        // and scatter/re-pack icons that were positioned via LVM_SETITEMPOSITION.
        Win32Native.SHChangeNotify(Win32Native.SHCNE_UPDATEDIR, Win32Native.SHCNF_PATHW | Win32Native.SHCNF_FLUSH, userDesktop, IntPtr.Zero);
    }

    public DesktopAnimationSession? BeginAnimationSession(bool disableSnapToGrid = true)
    {
        IntPtr lv = FindDesktopListView();
        if (lv == IntPtr.Zero) return null;

        Win32Native.GetWindowThreadProcessId(lv, out uint pid);
        if (pid == 0) return null;

        IntPtr hProc = Win32Native.OpenProcess(Win32Native.PROCESS_VM_ALL, false, pid);
        if (hProc == IntPtr.Zero) return null;

        IntPtr remotePt = Win32Native.VirtualAllocEx(
            hProc,
            IntPtr.Zero,
            (UIntPtr)Marshal.SizeOf<Win32Native.POINT>(),
            Win32Native.MEM_COMMIT | Win32Native.MEM_RESERVE,
            Win32Native.PAGE_READWRITE);

        if (remotePt == IntPtr.Zero)
        {
            Win32Native.CloseHandle(hProc);
            return null;
        }

        bool restoreSnapToGrid = false;
        if (disableSnapToGrid)
        {
            long exStyle = Win32Native.SendMessage(lv, Win32Native.LVM_GETEXTENDEDLISTVIEWSTYLE, IntPtr.Zero, IntPtr.Zero).ToInt64();
            if ((exStyle & Win32Native.LVS_EX_SNAPTOGRID) != 0)
            {
                Win32Native.SendMessage(lv, Win32Native.LVM_SETEXTENDEDLISTVIEWSTYLE, (IntPtr)Win32Native.LVS_EX_SNAPTOGRID, IntPtr.Zero);
                restoreSnapToGrid = true;
            }
        }

        return new DesktopAnimationSession(lv, hProc, remotePt, restoreSnapToGrid);
    }

    internal static void StructToBytes<T>(T value, byte[] dest) where T : struct
    {
        IntPtr ptr = Marshal.AllocHGlobal(dest.Length);
        try
        {
            Marshal.StructureToPtr(value, ptr, false);
            Marshal.Copy(ptr, dest, 0, dest.Length);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    internal static T BytesToStruct<T>(byte[] src) where T : struct
    {
        IntPtr ptr = Marshal.AllocHGlobal(src.Length);
        try
        {
            Marshal.Copy(src, 0, ptr, src.Length);
            return Marshal.PtrToStructure<T>(ptr);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }
}

public sealed class DesktopAnimationSession : IDisposable
{
    private readonly IntPtr _lvHwnd;
    private readonly IntPtr _hProc;
    private readonly IntPtr _remotePt;
    private readonly bool _restoreSnapToGrid;
    private readonly byte[] _ptBuffer = new byte[8];
    private bool _disposed;

    internal DesktopAnimationSession(IntPtr lvHwnd, IntPtr hProc, IntPtr remotePt, bool restoreSnapToGrid)
    {
        _lvHwnd = lvHwnd;
        _hProc = hProc;
        _remotePt = remotePt;
        _restoreSnapToGrid = restoreSnapToGrid;
    }

    /// <summary>
    /// Non-blocking icon move for smooth 60fps animation. Uses PostMessage(LVM_SETITEMPOSITION)
    /// when client coordinates fit in 16-bit signed integers (zero cross-process blocking).
    /// </summary>
    public void PostIconScreenPosition(int index, int screenX, int screenY)
    {
        if (_disposed || index < 0) return;

        var pt = new Win32Native.POINT(screenX, screenY);
        Win32Native.ScreenToClient(_lvHwnd, ref pt);

        if (pt.X is >= short.MinValue and <= short.MaxValue &&
            pt.Y is >= short.MinValue and <= short.MaxValue)
        {
            Win32Native.PostMessage(_lvHwnd, Win32Native.LVM_SETITEMPOSITION, (IntPtr)index, Win32Native.MakeLParam(pt.X, pt.Y));
            return;
        }

        SetIconClientPosition32(index, pt);
    }

    /// <summary>
    /// Synchronous icon move for exact final lock-in placement or snapshot restore.
    /// </summary>
    public void SetIconScreenPosition(int index, int screenX, int screenY)
    {
        if (_disposed || index < 0) return;

        var pt = new Win32Native.POINT(screenX, screenY);
        Win32Native.ScreenToClient(_lvHwnd, ref pt);

        if (pt.X is >= short.MinValue and <= short.MaxValue &&
            pt.Y is >= short.MinValue and <= short.MaxValue)
        {
            Win32Native.SendMessage(_lvHwnd, Win32Native.LVM_SETITEMPOSITION, (IntPtr)index, Win32Native.MakeLParam(pt.X, pt.Y));
            return;
        }

        SetIconClientPosition32(index, pt);
    }

    private void SetIconClientPosition32(int index, Win32Native.POINT pt)
    {
        BitConverter.TryWriteBytes(_ptBuffer.AsSpan(0, 4), pt.X);
        BitConverter.TryWriteBytes(_ptBuffer.AsSpan(4, 4), pt.Y);

        Win32Native.WriteProcessMemory(_hProc, _remotePt, _ptBuffer, (UIntPtr)8, out _);
        Win32Native.SendMessage(_lvHwnd, Win32Native.LVM_SETITEMPOSITION32, (IntPtr)index, _remotePt);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_restoreSnapToGrid)
        {
            Win32Native.SendMessage(
                _lvHwnd,
                Win32Native.LVM_SETEXTENDEDLISTVIEWSTYLE,
                (IntPtr)Win32Native.LVS_EX_SNAPTOGRID,
                (IntPtr)Win32Native.LVS_EX_SNAPTOGRID);
        }

        Win32Native.VirtualFreeEx(_hProc, _remotePt, UIntPtr.Zero, Win32Native.MEM_RELEASE);
        Win32Native.CloseHandle(_hProc);
    }
}
