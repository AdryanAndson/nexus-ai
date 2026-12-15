using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using Nexus.Core.Data;

namespace Nexus.Core.Platform;

/// <summary>
/// Chave do banco protegida pela DPAPI do Windows: só a sua conta de usuário, neste computador,
/// consegue abrir. Se o arquivo da chave for copiado para outro PC, não serve.
/// </summary>
[SupportedOSPlatform("windows")]
public static class DpapiKeyStore
{
    [StructLayout(LayoutKind.Sequential)] struct DATA_BLOB { public int cbData; public IntPtr pbData; }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CryptProtectData(ref DATA_BLOB input, string? description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, ref DATA_BLOB output);
    [DllImport("crypt32.dll", SetLastError = true)]
    static extern bool CryptUnprotectData(ref DATA_BLOB input, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, ref DATA_BLOB output);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr h);

    const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;

    static byte[] Run(byte[] data, bool protect)
    {
        var input = new DATA_BLOB { cbData = data.Length, pbData = Marshal.AllocHGlobal(Math.Max(1, data.Length)) };
        var output = new DATA_BLOB();
        try
        {
            Marshal.Copy(data, 0, input.pbData, data.Length);
            bool ok = protect
                ? CryptProtectData(ref input, "NEXUS AI", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, ref output)
                : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, ref output);
            if (!ok) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            var result = new byte[output.cbData];
            Marshal.Copy(output.pbData, result, 0, output.cbData);
            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(input.pbData);
            if (output.pbData != IntPtr.Zero) LocalFree(output.pbData);
        }
    }

    public static byte[] Protect(byte[] data) => Run(data, true);
    public static byte[] Unprotect(byte[] data) => Run(data, false);

    /// <summary>Carrega (ou cria) a chave AES do banco e devolve a cifra pronta.</summary>
    public static ICipher LoadOrCreateCipher(string keyFile)
    {
        byte[] key;
        if (File.Exists(keyFile)) key = Unprotect(File.ReadAllBytes(keyFile));
        else
        {
            key = AesGcmCipher.NewKey();
            Directory.CreateDirectory(Path.GetDirectoryName(keyFile)!);
            File.WriteAllBytes(keyFile, Protect(key));
        }
        return new AesGcmCipher(key);
    }
}

/// <summary>Inicialização com o Windows: só existe se o usuário ativar nas configurações.</summary>
[SupportedOSPlatform("windows")]
public static class StartupRegistration
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = "NexusAI";

    public static bool IsEnabled()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        return k?.GetValue(Name) is string;
    }

    public static void Set(bool enabled, string exePath)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) k.SetValue(Name, $"\"{exePath}\" --minimizado");
        else k.DeleteValue(Name, throwOnMissingValue: false);
    }
}
