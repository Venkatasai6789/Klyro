using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Klyro.Core.Persistence;

/// <summary>
/// Windows DPAPI (CurrentUser scope) token protector backed by Win32 crypt32.dll.
/// Encrypts OAuth refresh/access tokens at rest without requiring extra external packages.
/// </summary>
public sealed class WindowsDpapiTokenProtector : ITokenProtector
{
    private const uint CRYPTPROTECT_UI_FORBIDDEN = 0x01;
    private static readonly byte[] KlyroEntropy = Encoding.UTF8.GetBytes("Klyro.SecureAssessmentBrowser.OAuthSession.v1");

    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DATA_BLOB pDataIn,
        string? szDataDescr,
        ref DATA_BLOB pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DATA_BLOB pDataIn,
        IntPtr ppszDataDescr,
        ref DATA_BLOB pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    public byte[] Protect(byte[] plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Windows DPAPI token protection is supported only on Windows.");
        }

        DATA_BLOB dataIn = default;
        DATA_BLOB entropyBlob = default;
        DATA_BLOB dataOut = default;

        try
        {
            dataIn = AllocateBlob(plaintext);
            entropyBlob = AllocateBlob(KlyroEntropy);

            if (!CryptProtectData(
                ref dataIn,
                "Klyro OAuth Session",
                ref entropyBlob,
                IntPtr.Zero,
                IntPtr.Zero,
                CRYPTPROTECT_UI_FORBIDDEN,
                out dataOut))
            {
                int err = Marshal.GetLastWin32Error();
                throw new InvalidOperationException($"DPAPI CryptProtectData failed with Win32 error {err}.");
            }

            byte[] protectedBytes = new byte[dataOut.cbData];
            Marshal.Copy(dataOut.pbData, protectedBytes, 0, dataOut.cbData);
            return protectedBytes;
        }
        finally
        {
            FreeHGlobalBlob(ref dataIn);
            FreeHGlobalBlob(ref entropyBlob);
            if (dataOut.pbData != IntPtr.Zero)
            {
                LocalFree(dataOut.pbData);
            }
        }
    }

    public byte[] Unprotect(byte[] ciphertext)
    {
        ArgumentNullException.ThrowIfNull(ciphertext);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Windows DPAPI token unprotection is supported only on Windows.");
        }

        DATA_BLOB dataIn = default;
        DATA_BLOB entropyBlob = default;
        DATA_BLOB dataOut = default;

        try
        {
            dataIn = AllocateBlob(ciphertext);
            entropyBlob = AllocateBlob(KlyroEntropy);

            if (!CryptUnprotectData(
                ref dataIn,
                IntPtr.Zero,
                ref entropyBlob,
                IntPtr.Zero,
                IntPtr.Zero,
                CRYPTPROTECT_UI_FORBIDDEN,
                out dataOut))
            {
                int err = Marshal.GetLastWin32Error();
                throw new InvalidOperationException($"DPAPI CryptUnprotectData failed with Win32 error {err}.");
            }

            byte[] plaintext = new byte[dataOut.cbData];
            Marshal.Copy(dataOut.pbData, plaintext, 0, dataOut.cbData);
            return plaintext;
        }
        finally
        {
            FreeHGlobalBlob(ref dataIn);
            FreeHGlobalBlob(ref entropyBlob);
            if (dataOut.pbData != IntPtr.Zero)
            {
                LocalFree(dataOut.pbData);
            }
        }
    }

    private static DATA_BLOB AllocateBlob(byte[] bytes)
    {
        IntPtr ptr = Marshal.AllocHGlobal(Math.Max(1, bytes.Length));
        if (bytes.Length > 0)
        {
            Marshal.Copy(bytes, 0, ptr, bytes.Length);
        }
        return new DATA_BLOB { cbData = bytes.Length, pbData = ptr };
    }

    private static void FreeHGlobalBlob(ref DATA_BLOB blob)
    {
        if (blob.pbData != IntPtr.Zero)
        {
            if (blob.cbData > 0)
            {
                byte[] zeros = new byte[blob.cbData];
                Marshal.Copy(zeros, 0, blob.pbData, zeros.Length);
            }
            Marshal.FreeHGlobal(blob.pbData);
            blob.pbData = IntPtr.Zero;
            blob.cbData = 0;
        }
    }
}
