using System;
using System.Runtime.InteropServices;
using System.Text;
using SwarmDesk.Models;

namespace SwarmDesk.Services;

public static class SecretStore
{
    private const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DATA_BLOB pDataIn,
        string? szDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DATA_BLOB pDataIn,
        IntPtr ppszDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    public static string Protect(string? plaintext)
    {
        if (string.IsNullOrEmpty(plaintext))
            return string.Empty;

        byte[] inputBytes = Encoding.UTF8.GetBytes(plaintext);
        var inBlob = new DATA_BLOB
        {
            cbData = inputBytes.Length,
            pbData = Marshal.AllocHGlobal(inputBytes.Length)
        };
        var outBlob = new DATA_BLOB();

        try
        {
            Marshal.Copy(inputBytes, 0, inBlob.pbData, inputBytes.Length);
            if (!CryptProtectData(
                    ref inBlob,
                    "SwarmDeskAPIKey",
                    IntPtr.Zero,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    CRYPTPROTECT_UI_FORBIDDEN,
                    out outBlob))
            {
                throw new InvalidOperationException($"CryptProtectData failed (Win32 error {Marshal.GetLastWin32Error()}).");
            }

            byte[] encrypted = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, encrypted, 0, outBlob.cbData);
            return Convert.ToBase64String(encrypted);
        }
        finally
        {
            if (inBlob.pbData != IntPtr.Zero)
            {
                Array.Clear(inputBytes, 0, inputBytes.Length);
                Marshal.FreeHGlobal(inBlob.pbData);
            }
            if (outBlob.pbData != IntPtr.Zero)
            {
                LocalFree(outBlob.pbData);
            }
        }
    }

    public static string Unprotect(string? protectedBase64)
    {
        if (string.IsNullOrWhiteSpace(protectedBase64))
            return string.Empty;

        byte[] encrypted;
        try
        {
            encrypted = Convert.FromBase64String(protectedBase64.Trim());
        }
        catch
        {
            return string.Empty;
        }

        if (encrypted.Length == 0)
            return string.Empty;

        var inBlob = new DATA_BLOB
        {
            cbData = encrypted.Length,
            pbData = Marshal.AllocHGlobal(encrypted.Length)
        };
        var outBlob = new DATA_BLOB();

        try
        {
            Marshal.Copy(encrypted, 0, inBlob.pbData, encrypted.Length);
            if (!CryptUnprotectData(
                    ref inBlob,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    CRYPTPROTECT_UI_FORBIDDEN,
                    out outBlob))
            {
                return string.Empty;
            }

            byte[] plain = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, plain, 0, outBlob.cbData);
            string result = Encoding.UTF8.GetString(plain);
            Array.Clear(plain, 0, plain.Length);
            return result;
        }
        catch
        {
            return string.Empty;
        }
        finally
        {
            if (inBlob.pbData != IntPtr.Zero)
                Marshal.FreeHGlobal(inBlob.pbData);
            if (outBlob.pbData != IntPtr.Zero)
                LocalFree(outBlob.pbData);
        }
    }

    public static string? GetEnvironmentApiKey(LlmProvider provider, out string? envVarName)
    {
        envVarName = null;

        switch (provider)
        {
            case LlmProvider.Gemini:
                foreach (var name in new[] { "GEMINI_API_KEY", "GOOGLE_API_KEY" })
                {
                    string? val = Environment.GetEnvironmentVariable(name);
                    if (!string.IsNullOrWhiteSpace(val))
                    {
                        envVarName = name;
                        return val.Trim();
                    }
                }
                break;

            case LlmProvider.OpenAI:
                {
                    string? val = Environment.GetEnvironmentVariable("OPENAI_API_KEY");
                    if (!string.IsNullOrWhiteSpace(val))
                    {
                        envVarName = "OPENAI_API_KEY";
                        return val.Trim();
                    }
                }
                break;

            case LlmProvider.Anthropic:
                {
                    string? val = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
                    if (!string.IsNullOrWhiteSpace(val))
                    {
                        envVarName = "ANTHROPIC_API_KEY";
                        return val.Trim();
                    }
                }
                break;
        }

        return null;
    }
}
