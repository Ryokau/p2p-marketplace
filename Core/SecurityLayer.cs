using Sodium;
using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace P2PMarketplace.Core;

public sealed class SecurityLayer : IDisposable
{
    private readonly byte[] _privateKey;
    private readonly byte[] _publicKey;
    private readonly byte[] _x25519PrivateKey;
    private readonly byte[] _x25519PublicKey;

    private readonly ConcurrentDictionary<string, DateTime> _usedNonces = new();
    private static readonly TimeSpan NonceExpiration = TimeSpan.FromMinutes(6);
    private bool _disposed;

    public byte[] PublicKey => _publicKey;
    public byte[] NodeId => _publicKey;

    public SecurityLayer()
    {
        var keyPair = PublicKeyAuth.GenerateKeyPair();
        _privateKey = keyPair.PrivateKey;
        _publicKey = keyPair.PublicKey;

        var x25519Pair = PublicKeyBox.GenerateKeyPair();
        _x25519PrivateKey = x25519Pair.PrivateKey;
        _x25519PublicKey = x25519Pair.PublicKey;
    }

    public SecurityLayer(byte[] privateKey, byte[] x25519PrivateKey)
    {
        _privateKey = privateKey;
        _publicKey = PublicKeyAuth.ExtractEd25519PublicKeyFromEd25519SecretKey(privateKey);
        _x25519PrivateKey = x25519PrivateKey;
        _x25519PublicKey = ScalarMult.Base(_x25519PrivateKey);
    }

    public (byte[] Ed25519Private, byte[] X25519Private) ExportPrivateKeys()
        => (_privateKey, _x25519PrivateKey);

    public byte[] GetX25519PublicKey() => _x25519PublicKey;

    public byte[] Sign(byte[] data)
    {
        return PublicKeyAuth.SignDetached(data, _privateKey);
    }

    public static bool Verify(byte[] data, byte[] signature, byte[] publicKey)
    {
        try
        {
            return PublicKeyAuth.VerifyDetached(signature, data, publicKey);
        }
        catch
        {
            return false;
        }
    }

    public byte[] Encrypt(byte[] plaintext, byte[] recipientX25519PublicKey)
    {
        var sharedSecret = ScalarMult.Mult(_x25519PrivateKey, recipientX25519PublicKey);
        var aesKey = DeriveAesKey(sharedSecret);
        var nonce = new byte[12];
        RandomNumberGenerator.Fill(nonce);

        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[16];
        
        using var aes = new AesGcm(aesKey, 16);
        aes.Encrypt(nonce, plaintext, ciphertext, tag);

        var result = new byte[12 + ciphertext.Length + 16];
        Buffer.BlockCopy(nonce, 0, result, 0, 12);
        Buffer.BlockCopy(ciphertext, 0, result, 12, ciphertext.Length);
        Buffer.BlockCopy(tag, 0, result, 12 + ciphertext.Length, 16);

        return result;
    }

    public byte[] Decrypt(byte[] encryptedData, byte[] senderX25519PublicKey)
    {
        if (encryptedData.Length < 28)
            throw new CryptographicException("Dados criptografados inválidos");

        var sharedSecret = ScalarMult.Mult(_x25519PrivateKey, senderX25519PublicKey);
        var aesKey = DeriveAesKey(sharedSecret);

        var nonce = new byte[12];
        var ciphertext = new byte[encryptedData.Length - 28];
        var tag = new byte[16];
        
        Buffer.BlockCopy(encryptedData, 0, nonce, 0, 12);
        Buffer.BlockCopy(encryptedData, 12, ciphertext, 0, ciphertext.Length);
        Buffer.BlockCopy(encryptedData, encryptedData.Length - 16, tag, 0, 16);

        var plaintext = new byte[ciphertext.Length];
        using var aes = new AesGcm(aesKey, 16);
        aes.Decrypt(nonce, ciphertext, tag, plaintext);

        return plaintext;
    }

    public byte[] EncryptLocal(byte[] plaintext)
    {
        var key = DeriveAesKey(_privateKey);
        var nonce = new byte[12];
        RandomNumberGenerator.Fill(nonce);

        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[16];
        
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(nonce, plaintext, ciphertext, tag);

        var result = new byte[12 + ciphertext.Length + 16];
        Buffer.BlockCopy(nonce, 0, result, 0, 12);
        Buffer.BlockCopy(ciphertext, 0, result, 12, ciphertext.Length);
        Buffer.BlockCopy(tag, 0, result, 12 + ciphertext.Length, 16);

        return result;
    }

    public byte[] DecryptLocal(byte[] encryptedData)
    {
        if (encryptedData.Length < 28)
            throw new CryptographicException("Dados inválidos");

        var key = DeriveAesKey(_privateKey);

        var nonce = new byte[12];
        var ciphertext = new byte[encryptedData.Length - 28];
        var tag = new byte[16];
        
        Buffer.BlockCopy(encryptedData, 0, nonce, 0, 12);
        Buffer.BlockCopy(encryptedData, 12, ciphertext, 0, ciphertext.Length);
        Buffer.BlockCopy(encryptedData, encryptedData.Length - 16, tag, 0, 16);

        var plaintext = new byte[ciphertext.Length];
        using var aes = new AesGcm(key, 16);
        aes.Decrypt(nonce, ciphertext, tag, plaintext);

        return plaintext;
    }

    public static byte[] ComputeNodeId(byte[] publicKey)
    {
        return SHA256.HashData(publicKey);
    }

    public static byte[] XorDistance(byte[] id1, byte[] id2)
    {
        if (id1.Length != id2.Length)
            throw new ArgumentException("IDs devem ter mesmo tamanho");

        var result = new byte[id1.Length];
        for (int i = 0; i < id1.Length; i++)
            result[i] = (byte)(id1[i] ^ id2[i]);
        return result;
    }

    public static int CompareDistance(byte[] dist1, byte[] dist2)
    {
        for (int i = 0; i < dist1.Length; i++)
        {
            if (dist1[i] < dist2[i]) return -1;
            if (dist1[i] > dist2[i]) return 1;
        }
        return 0;
    }

    public bool IsNonceUsed(byte[] nonce)
    {
        var key = Convert.ToHexString(nonce);
        CleanExpiredNonces();
        return _usedNonces.ContainsKey(key);
    }

    public void MarkNonceUsed(byte[] nonce)
    {
        var key = Convert.ToHexString(nonce);
        _usedNonces[key] = DateTime.UtcNow;
    }

    private void CleanExpiredNonces()
    {
        var cutoff = DateTime.UtcNow - NonceExpiration;
        foreach (var kvp in _usedNonces)
        {
            if (kvp.Value < cutoff)
                _usedNonces.TryRemove(kvp.Key, out _);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        CryptographicOperations.ZeroMemory(_privateKey);
        CryptographicOperations.ZeroMemory(_x25519PrivateKey);
        _usedNonces.Clear();
    }

    private static byte[] DeriveAesKey(byte[] secret)
    {
        return HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            secret,
            32,
            info: "P2PMarketplace-AES"u8.ToArray()
        );
    }
}
