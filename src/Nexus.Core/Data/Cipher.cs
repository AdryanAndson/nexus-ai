using System.Security.Cryptography;
using System.Text;

namespace Nexus.Core.Data;

/// <summary>Proteção do conteúdo sensível no banco (texto das memórias).</summary>
public interface ICipher
{
    bool Enabled { get; }
    string Protect(string plain);
    string Unprotect(string stored);
}

public sealed class NoCipher : ICipher
{
    public static readonly NoCipher Instance = new();
    public bool Enabled => false;
    public string Protect(string plain) => plain;
    public string Unprotect(string stored) => stored;
}

/// <summary>
/// AES-256-GCM. A chave é gerada uma vez e, no Windows, guardada protegida pela DPAPI do usuário
/// (somente a sua conta do Windows consegue abri-la). Formato: "enc1:" + base64(nonce|tag|cifra).
/// Textos antigos sem o prefixo continuam legíveis.
/// </summary>
public sealed class AesGcmCipher : ICipher
{
    const string Prefix = "enc1:";
    readonly byte[] key;

    public AesGcmCipher(byte[] key)
    {
        if (key.Length != 32) throw new ArgumentException("a chave precisa ter 32 bytes");
        this.key = (byte[])key.Clone();
    }

    public bool Enabled => true;

    public static byte[] NewKey() => RandomNumberGenerator.GetBytes(32);

    public string Protect(string plain)
    {
        var data = Encoding.UTF8.GetBytes(plain);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var enc = new byte[data.Length];
        using (var aes = new AesGcm(key, 16)) aes.Encrypt(nonce, data, enc, tag);
        var all = new byte[12 + 16 + enc.Length];
        Buffer.BlockCopy(nonce, 0, all, 0, 12);
        Buffer.BlockCopy(tag, 0, all, 12, 16);
        Buffer.BlockCopy(enc, 0, all, 28, enc.Length);
        return Prefix + Convert.ToBase64String(all);
    }

    public string Unprotect(string stored)
    {
        if (!stored.StartsWith(Prefix, StringComparison.Ordinal)) return stored;
        var all = Convert.FromBase64String(stored[Prefix.Length..]);
        if (all.Length < 28) throw new CryptographicException("dado cifrado inválido");
        var nonce = all.AsSpan(0, 12);
        var tag = all.AsSpan(12, 16);
        var enc = all.AsSpan(28);
        var plain = new byte[enc.Length];
        using (var aes = new AesGcm(key, 16)) aes.Decrypt(nonce, enc, tag, plain);
        return Encoding.UTF8.GetString(plain);
    }
}
