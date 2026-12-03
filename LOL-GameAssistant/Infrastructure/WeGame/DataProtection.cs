using System.ComponentModel;
using System.Runtime.InteropServices;

namespace LOL_GameAssistant.Infrastructure.WeGame;

/// <summary>
/// DPAPI 封装（当前用户范围），用于把 WeGame 凭据加密后落盘。
/// 没引 NuGet 包，直接走 crypt32，保持零新增依赖。
/// </summary>
internal static class DataProtection
{
    private const uint CryptprotectUiForbidden = 0x1;

    public static byte[] Protect(byte[] plain)
    {
        if (plain.Length == 0) return [];
        return Transform(plain, encrypt: true);
    }

    public static byte[]? Unprotect(byte[]? cipher)
    {
        if (cipher is null || cipher.Length == 0) return null;
        try
        {
            return Transform(cipher, encrypt: false);
        }
        catch (Win32Exception)
        {
            return null;
        }
    }

    private static byte[] Transform(byte[] input, bool encrypt)
    {
        IntPtr inputPtr = Marshal.AllocHGlobal(input.Length);
        try
        {
            Marshal.Copy(input, 0, inputPtr, input.Length);
            var dataIn = new DataBlob { CbData = input.Length, PbData = inputPtr };

            bool ok = encrypt
                ? CryptProtectData(ref dataIn, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                    CryptprotectUiForbidden, out DataBlob dataOut)
                : CryptUnprotectData(ref dataIn, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                    CryptprotectUiForbidden, out dataOut);

            if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error());

            try
            {
                var result = new byte[dataOut.CbData];
                Marshal.Copy(dataOut.PbData, result, 0, dataOut.CbData);
                return result;
            }
            finally
            {
                if (dataOut.PbData != IntPtr.Zero) LocalFree(dataOut.PbData);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(inputPtr);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int CbData;
        public IntPtr PbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn, string? szDataDescr, IntPtr pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, uint dwFlags, out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn, IntPtr ppszDataDescr, IntPtr pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, uint dwFlags, out DataBlob pDataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);
}
