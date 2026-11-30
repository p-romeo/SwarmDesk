using System;
using System.Collections.Generic;
using System.IO;

namespace SwarmDesk.E2ETests.Infrastructure;

/// <summary>
/// Snapshots and restores %LOCALAPPDATA%\SwarmDesk\ (settings.json, snapshots\, selftest.log)
/// because Environment.GetFolderPath(SpecialFolder.LocalApplicationData) ignores $env:LOCALAPPDATA.
/// </summary>
public sealed class LocalAppDataBackupGuard : IDisposable
{
    private readonly string _appDataDir;
    private readonly string _snapshotsDir;
    private readonly bool _appDataDirExisted;
    private readonly bool _snapshotsDirExisted;

    private readonly byte[]? _settingsBytes;
    private readonly byte[]? _latestSnapshotBytes;
    private readonly byte[]? _selfTestLogBytes;
    private readonly HashSet<string> _existingSnapshotFiles;
    private bool _disposed;

    public string AppDataDir => _appDataDir;
    public string SettingsPath => Path.Combine(_appDataDir, "settings.json");
    public string SnapshotsDir => _snapshotsDir;
    public string LatestSnapshotPath => Path.Combine(_snapshotsDir, "latest.json");
    public string SelfTestLogPath => Path.Combine(_appDataDir, "selftest.log");

    public LocalAppDataBackupGuard()
    {
        _appDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SwarmDesk");
        _snapshotsDir = Path.Combine(_appDataDir, "snapshots");

        _appDataDirExisted = Directory.Exists(_appDataDir);
        _snapshotsDirExisted = Directory.Exists(_snapshotsDir);

        _settingsBytes = File.Exists(SettingsPath) ? File.ReadAllBytes(SettingsPath) : null;
        _latestSnapshotBytes = File.Exists(LatestSnapshotPath) ? File.ReadAllBytes(LatestSnapshotPath) : null;
        _selfTestLogBytes = File.Exists(SelfTestLogPath) ? File.ReadAllBytes(SelfTestLogPath) : null;

        _existingSnapshotFiles = _snapshotsDirExisted
            ? new HashSet<string>(Directory.GetFiles(_snapshotsDir), StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        RestoreFile(SettingsPath, _settingsBytes);
        RestoreFile(LatestSnapshotPath, _latestSnapshotBytes);
        RestoreFile(SelfTestLogPath, _selfTestLogBytes);

        if (Directory.Exists(_snapshotsDir))
        {
            foreach (var file in Directory.GetFiles(_snapshotsDir))
            {
                if (!_existingSnapshotFiles.Contains(file))
                {
                    try { File.Delete(file); } catch { }
                }
            }

            if (!_snapshotsDirExisted)
            {
                try
                {
                    if (Directory.GetFileSystemEntries(_snapshotsDir).Length == 0)
                        Directory.Delete(_snapshotsDir, recursive: false);
                }
                catch { }
            }
        }

        if (!_appDataDirExisted && Directory.Exists(_appDataDir))
        {
            try
            {
                if (Directory.GetFileSystemEntries(_appDataDir).Length == 0)
                    Directory.Delete(_appDataDir, recursive: false);
            }
            catch { }
        }
    }

    private static void RestoreFile(string path, byte[]? originalBytes)
    {
        try
        {
            if (originalBytes is not null)
            {
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                File.WriteAllBytes(path, originalBytes);
            }
            else if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup
        }
    }
}
