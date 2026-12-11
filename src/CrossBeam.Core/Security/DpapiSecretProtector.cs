using System.ComponentModel;
using System.Runtime.InteropServices;

namespace CrossBeam.Core.Security;

/// <summary>Windows DPAPI encryption scoped to the current Windows user account.</summary>
public sealed class DpapiSecretProtector : ISecretProtector
{
    private const uint CryptProtectUiForbidden = 0x01;

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int cbData;
        public nint pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn,
        string? szDataDescr,
        nint pOptionalEntropy,
        nint pvReserved,
        nint pPromptStruct,
        uint dwFlags,
        out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn,
        nint ppszDataDescr,
        nint pOptionalEntropy,
        nint pvReserved,
        nint pPromptStruct,
        uint dwFlags,
        out DataBlob pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint LocalFree(nint hMem);

    public byte[] Protect(byte[] plainBytes)
    {
        ArgumentNullException.ThrowIfNull(plainBytes);
        return Transform(plainBytes, protect: true);
    }

    public byte[] Unprotect(byte[] cipherBytes)
    {
        ArgumentNullException.ThrowIfNull(cipherBytes);
        return Transform(cipherBytes, protect: false);
    }

    private static unsafe byte[] Transform(byte[] input, bool protect)
    {
        if (input.Length == 0)
            return [];

        fixed (byte* pIn = input)
        {
            var blobIn = new DataBlob { cbData = input.Length, pbData = (nint)pIn };
            var ok = protect
                ? CryptProtectData(ref blobIn, "CrossBeamBond", nint.Zero, nint.Zero, nint.Zero, CryptProtectUiForbidden, out var blobOut)
                : CryptUnprotectData(ref blobIn, nint.Zero, nint.Zero, nint.Zero, nint.Zero, CryptProtectUiForbidden, out blobOut);

            if (!ok)
                throw new Win32Exception(Marshal.GetLastWin32Error());

            try
            {
                var result = new byte[blobOut.cbData];
                if (blobOut.cbData > 0)
                    Marshal.Copy(blobOut.pbData, result, 0, blobOut.cbData);
                return result;
            }
            finally
            {
                if (blobOut.pbData != nint.Zero)
                    LocalFree(blobOut.pbData);
            }
        }
    }
}
