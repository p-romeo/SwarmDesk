using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using SwarmDesk.Models;

namespace SwarmDesk.E2ETests.Infrastructure;

public static class SyntheticFixtures
{
    public static List<MonitorInfo> CreateDual200DpiNegativeXMonitors() => new()
    {
        new MonitorInfo
        {
            Index = 1,
            DeviceName = @"\\.\DISPLAY1",
            IsPrimary = true,
            BoundsPx = new IntRect(0, 0, 3456, 2160),
            WorkAreaPx = new IntRect(0, 0, 3456, 2064),
            DpiX = 192,
            DpiY = 192
        },
        new MonitorInfo
        {
            Index = 2,
            DeviceName = @"\\.\DISPLAY2",
            IsPrimary = false,
            BoundsPx = new IntRect(-3840, 940, 0, 3100),
            WorkAreaPx = new IntRect(-3840, 940, 0, 3004),
            DpiX = 192,
            DpiY = 192
        }
    };

    public static List<MonitorInfo> CreateMixedDpiNegativeXMonitors() => new()
    {
        new MonitorInfo
        {
            Index = 1,
            DeviceName = @"\\.\DISPLAY1",
            IsPrimary = true,
            BoundsPx = new IntRect(0, 0, 1728, 1080),
            WorkAreaPx = new IntRect(0, 24, 1728, 1032),
            DpiX = 120,
            DpiY = 120
        },
        new MonitorInfo
        {
            Index = 2,
            DeviceName = @"\\.\DISPLAY2",
            IsPrimary = false,
            BoundsPx = new IntRect(-1920, 470, 0, 1550),
            WorkAreaPx = new IntRect(-1920, 470, 0, 1502),
            DpiX = 96,
            DpiY = 96
        }
    };

    public static List<MonitorInfo> CreateSmall1280x720Monitors() => new()
    {
        new MonitorInfo
        {
            Index = 1,
            DeviceName = @"\\.\DISPLAY1",
            IsPrimary = true,
            BoundsPx = new IntRect(0, 0, 1280, 720),
            WorkAreaPx = new IntRect(0, 0, 1280, 680),
            DpiX = 96,
            DpiY = 96
        }
    };

    public static List<DesktopItem> CreateAllCategoryItems(IReadOnlyList<MonitorInfo>? monitors = null)
    {
        var mon1 = monitors is { Count: > 0 } ? monitors[0] : CreateDual200DpiNegativeXMonitors()[0];
        var mon2 = monitors is { Count: > 1 } ? monitors[1] : mon1;

        return new List<DesktopItem>
        {
            new() { ListViewIndex = 0, DisplayName = "Projects", FullPath = @"C:\FakeDesktop\Projects", Extension = "", Category = ItemCategory.Folder, X = mon1.WorkAreaPx.Left + 24, Y = mon1.WorkAreaPx.Top + 24, MonitorIndex = mon1.Index, MonitorLabel = $"Display {mon1.Index}", IsFolder = true, CanMoveToFolder = false },
            new() { ListViewIndex = 1, DisplayName = "Visual Studio.lnk", FullPath = @"C:\FakeDesktop\Visual Studio.lnk", Extension = ".lnk", Category = ItemCategory.Shortcut, X = mon1.WorkAreaPx.Left + 120, Y = mon1.WorkAreaPx.Top + 24, MonitorIndex = mon1.Index, MonitorLabel = $"Display {mon1.Index}", CanMoveToFolder = true },
            new() { ListViewIndex = 2, DisplayName = "Q4 Report.pdf", FullPath = @"C:\FakeDesktop\Q4 Report.pdf", Extension = ".pdf", Category = ItemCategory.Document, X = mon1.WorkAreaPx.Left + 24, Y = mon1.WorkAreaPx.Top + 128, MonitorIndex = mon1.Index, MonitorLabel = $"Display {mon1.Index}", CanMoveToFolder = true },
            new() { ListViewIndex = 3, DisplayName = "Screenshot.png", FullPath = @"C:\FakeDesktop\Screenshot.png", Extension = ".png", Category = ItemCategory.Image, X = mon2.WorkAreaPx.Left + 24, Y = mon2.WorkAreaPx.Top + 24, MonitorIndex = mon2.Index, MonitorLabel = $"Display {mon2.Index}", CanMoveToFolder = true },
            new() { ListViewIndex = 4, DisplayName = "Demo.mp4", FullPath = @"C:\FakeDesktop\Demo.mp4", Extension = ".mp4", Category = ItemCategory.Media, X = mon2.WorkAreaPx.Left + 120, Y = mon2.WorkAreaPx.Top + 24, MonitorIndex = mon2.Index, MonitorLabel = $"Display {mon2.Index}", CanMoveToFolder = true },
            new() { ListViewIndex = 5, DisplayName = "Program.cs", FullPath = @"C:\FakeDesktop\Program.cs", Extension = ".cs", Category = ItemCategory.Code, X = mon2.WorkAreaPx.Left + 24, Y = mon2.WorkAreaPx.Top + 128, MonitorIndex = mon2.Index, MonitorLabel = $"Display {mon2.Index}", CanMoveToFolder = true },
            new() { ListViewIndex = 6, DisplayName = "Backup.zip", FullPath = @"C:\FakeDesktop\Backup.zip", Extension = ".zip", Category = ItemCategory.Archive, X = mon1.WorkAreaPx.Left + 216, Y = mon1.WorkAreaPx.Top + 24, MonitorIndex = mon1.Index, MonitorLabel = $"Display {mon1.Index}", CanMoveToFolder = true },
            new() { ListViewIndex = 7, DisplayName = "Recycle Bin", FullPath = null, Extension = "", Category = ItemCategory.SystemIcon, X = mon1.WorkAreaPx.Left + 216, Y = mon1.WorkAreaPx.Top + 128, MonitorIndex = mon1.Index, MonitorLabel = $"Display {mon1.Index}", IsSystemIcon = true, CanMoveToFolder = false },
            new() { ListViewIndex = 8, DisplayName = "notes.dat", FullPath = @"C:\FakeDesktop\notes.dat", Extension = ".dat", Category = ItemCategory.Other, X = mon2.WorkAreaPx.Left + 216, Y = mon2.WorkAreaPx.Top + 24, MonitorIndex = mon2.Index, MonitorLabel = $"Display {mon2.Index}", CanMoveToFolder = true }
        };
    }

    public static List<DesktopItem> CreateSyntheticBatch(int count, IReadOnlyList<MonitorInfo> monitors)
    {
        var cats = new[]
        {
            ItemCategory.Document, ItemCategory.Image, ItemCategory.Media,
            ItemCategory.Code, ItemCategory.Archive, ItemCategory.Shortcut,
            ItemCategory.Folder, ItemCategory.Other
        };
        var exts = new[] { ".pdf", ".png", ".mp4", ".cs", ".zip", ".lnk", "", ".bin" };

        var list = new List<DesktopItem>(count);
        for (int i = 0; i < count; i++)
        {
            var mon = monitors[i % monitors.Count];
            var cat = i == 0 ? ItemCategory.SystemIcon : cats[i % cats.Length];
            var ext = i == 0 ? "" : exts[i % exts.Length];
            bool isFolder = cat == ItemCategory.Folder;
            bool isSystem = cat == ItemCategory.SystemIcon;

            list.Add(new DesktopItem
            {
                ListViewIndex = i,
                DisplayName = isSystem ? "Recycle Bin" : $"Item_{i:D3}{ext}",
                FullPath = isSystem ? null : $@"C:\FakeDesktop\Item_{i:D3}{ext}",
                Extension = ext,
                Category = cat,
                X = mon.WorkAreaPx.Left + 24 + (i % 8) * 96,
                Y = mon.WorkAreaPx.Top + 24 + ((i / 8) % 6) * 104,
                MonitorIndex = mon.Index,
                MonitorLabel = $"Display {mon.Index}",
                IsFolder = isFolder,
                IsSystemIcon = isSystem,
                CanMoveToFolder = !isFolder && !isSystem
            });
        }
        return list;
    }

    public static OrganizationPlan CreateEmptyMovablePlan() => new()
    {
        ThemeName = "HUD Safe Test",
        Summary = "Safe zero-task HUD plan",
        FoldersToCreate = new(),
        FileMoves = new(),
        IconPlacements = new()
    };

    /// <summary>
    /// Deterministic local TCP listener on 127.0.0.1 (bypasses http_proxy) that accepts connections
    /// and stalls responses until disposed, allowing LoadingOverlay / ESC cancellation tests to run reliably.
    /// </summary>
    public sealed class StallingLoopbackServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly List<TcpClient> _accepted = new();

        public string BaseUrl { get; }

        public StallingLoopbackServer()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            int port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            BaseUrl = $"http://127.0.0.1:{port}/v1";

            _ = Task.Run(async () =>
            {
                while (!_cts.IsCancellationRequested)
                {
                    try
                    {
                        var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                        lock (_accepted)
                            _accepted.Add(client);
                    }
                    catch
                    {
                        break;
                    }
                }
            });
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { }
            lock (_accepted)
            {
                foreach (var c in _accepted)
                {
                    try { c.Dispose(); } catch { }
                }
                _accepted.Clear();
            }
            _cts.Dispose();
        }
    }
}
