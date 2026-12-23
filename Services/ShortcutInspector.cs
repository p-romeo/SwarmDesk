using System;
using System.IO;
using System.Text;

namespace SwarmDesk.Services;

/// <summary>
/// Pure-managed inspector for Windows .lnk (MS-SHLLINK) and .url shortcut files.
/// Resolves local filesystem targets without COM/WScript dependencies so broken shortcuts
/// can be safely flagged during desktop scans.
/// </summary>
public static class ShortcutInspector
{
    public sealed record ShortcutCheckResult(bool IsBroken, string? ResolvedTarget);

    public static ShortcutCheckResult Inspect(string? shortcutPath)
    {
        if (string.IsNullOrWhiteSpace(shortcutPath) || !File.Exists(shortcutPath))
            return new ShortcutCheckResult(false, null);

        string ext = Path.GetExtension(shortcutPath);
        if (ext.Equals(".url", StringComparison.OrdinalIgnoreCase))
            return InspectUrlShortcut(shortcutPath);

        if (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
            return InspectLnkShortcut(shortcutPath);

        return new ShortcutCheckResult(false, null);
    }

    private static ShortcutCheckResult InspectUrlShortcut(string path)
    {
        try
        {
            foreach (var rawLine in File.ReadLines(path))
            {
                string line = rawLine.Trim();
                if (line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))
                {
                    string target = line.Substring(4).Trim();
                    if (string.IsNullOrWhiteSpace(target))
                        return new ShortcutCheckResult(true, null);

                    if (target.StartsWith("file://", StringComparison.OrdinalIgnoreCase) &&
                        Uri.TryCreate(target, UriKind.Absolute, out var fileUri))
                    {
                        string local = fileUri.LocalPath;
                        bool exists = File.Exists(local) || Directory.Exists(local);
                        return new ShortcutCheckResult(!exists, local);
                    }

                    return new ShortcutCheckResult(false, target);
                }
            }

            return new ShortcutCheckResult(true, null);
        }
        catch
        {
            return new ShortcutCheckResult(false, null);
        }
    }

    private static ShortcutCheckResult InspectLnkShortcut(string path)
    {
        try
        {
            byte[] data = File.ReadAllBytes(path);
            string? target = TryExtractLnkLocalTarget(data);
            if (string.IsNullOrWhiteSpace(target))
            {
                // Shell-virtual / UWP / network-only shortcuts may not embed a local base path;
                // never falsely flag those as broken.
                return new ShortcutCheckResult(false, null);
            }

            string expanded = Environment.ExpandEnvironmentVariables(target);
            bool exists = File.Exists(expanded) || Directory.Exists(expanded);
            return new ShortcutCheckResult(!exists, expanded);
        }
        catch
        {
            return new ShortcutCheckResult(false, null);
        }
    }

    /// <summary>
    /// Parses the MS-SHLLINK header and LinkInfo structure to extract LocalBasePath + CommonPathSuffix.
    /// </summary>
    public static string? TryExtractLnkLocalTarget(byte[] data)
    {
        // ShellLinkHeader is 76 bytes (0x4C)
        if (data.Length < 76)
            return null;

        uint headerSize = BitConverter.ToUInt32(data, 0);
        if (headerSize != 0x0000004C)
            return null;

        uint linkFlags = BitConverter.ToUInt32(data, 20);
        bool hasLinkTargetIdList = (linkFlags & 0x00000001) != 0;
        bool hasLinkInfo = (linkFlags & 0x00000002) != 0;

        int offset = 76;
        if (hasLinkTargetIdList)
        {
            if (offset + 2 > data.Length)
                return null;
            ushort idListSize = BitConverter.ToUInt16(data, offset);
            offset += 2 + idListSize;
        }

        if (!hasLinkInfo || offset + 28 > data.Length)
            return null;

        int linkInfoStart = offset;
        uint linkInfoSize = BitConverter.ToUInt32(data, linkInfoStart);
        uint linkInfoHeaderSize = BitConverter.ToUInt32(data, linkInfoStart + 4);
        uint linkInfoFlags = BitConverter.ToUInt32(data, linkInfoStart + 8);
        if (linkInfoSize < 28 || linkInfoStart + linkInfoSize > data.Length)
            return null;

        bool volumeIdAndLocalBasePath = (linkInfoFlags & 0x00000001) != 0;
        if (!volumeIdAndLocalBasePath)
            return null;

        string? localBasePath = null;
        string? commonPathSuffix = null;

        // Extended LinkInfo header (>= 0x24) includes Unicode offsets
        if (linkInfoHeaderSize >= 0x24 && linkInfoStart + 36 <= data.Length)
        {
            uint localBasePathOffsetUnicode = BitConverter.ToUInt32(data, linkInfoStart + 28);
            uint commonPathSuffixOffsetUnicode = BitConverter.ToUInt32(data, linkInfoStart + 32);
            if (localBasePathOffsetUnicode > 0)
                localBasePath = ReadNullTerminatedUtf16(data, linkInfoStart + (int)localBasePathOffsetUnicode, linkInfoStart + (int)linkInfoSize);
            if (commonPathSuffixOffsetUnicode > 0)
                commonPathSuffix = ReadNullTerminatedUtf16(data, linkInfoStart + (int)commonPathSuffixOffsetUnicode, linkInfoStart + (int)linkInfoSize);
        }

        if (string.IsNullOrEmpty(localBasePath))
        {
            uint localBasePathOffset = BitConverter.ToUInt32(data, linkInfoStart + 16);
            uint commonPathSuffixOffset = BitConverter.ToUInt32(data, linkInfoStart + 24);
            if (localBasePathOffset > 0)
                localBasePath = ReadNullTerminatedAscii(data, linkInfoStart + (int)localBasePathOffset, linkInfoStart + (int)linkInfoSize);
            if (commonPathSuffixOffset > 0)
                commonPathSuffix = ReadNullTerminatedAscii(data, linkInfoStart + (int)commonPathSuffixOffset, linkInfoStart + (int)linkInfoSize);
        }

        if (string.IsNullOrWhiteSpace(localBasePath))
            return null;

        if (!string.IsNullOrWhiteSpace(commonPathSuffix))
            return Path.Combine(localBasePath, commonPathSuffix);

        return localBasePath;
    }

    private static string? ReadNullTerminatedAscii(byte[] data, int start, int limit)
    {
        if (start < 0 || start >= limit || limit > data.Length)
            return null;
        int end = start;
        while (end < limit && data[end] != 0)
            end++;
        return end > start ? Encoding.Default.GetString(data, start, end - start) : null;
    }

    private static string? ReadNullTerminatedUtf16(byte[] data, int start, int limit)
    {
        if (start < 0 || start + 1 >= limit || limit > data.Length)
            return null;
        int end = start;
        while (end + 1 < limit && !(data[end] == 0 && data[end + 1] == 0))
            end += 2;
        return end > start ? Encoding.Unicode.GetString(data, start, end - start) : null;
    }
}
