using System.Security.Cryptography;
using System.Text;

namespace RemoteHub.Core;

/// <summary>
/// Decrypts passwords stored in Xshell/Xftp session files (NetSarang), when a master password is set.
///
/// Scheme (Xshell 5.1+): the field is base64 of  RC4(key, password) || SHA256(password),
/// key = SHA256(secret); the secret is the master password, or without one the Windows account
/// (Xshell 7+: reverse(reverse(user) + SID), 5.2–6: user + SID, 5.1: SID).
/// An AES/HMAC layout is kept as a fallback for unusual builds.
///
/// Every candidate is accepted ONLY when its checksum matches, so a wrong master password or a changed
/// format yields nothing rather than garbage — the result is self-verifying.
/// </summary>
public sealed class XshellSecret
{
    readonly List<byte[]> _keys = new();
    public int Decrypted { get; private set; }
    public int Failed { get; private set; }
    public bool AnySuccess => Decrypted > 0;

    XshellSecret() { }

    static void AddKey(List<byte[]> keys, byte[] material)
    {
        if (material == null || material.Length == 0) return;
        using var sha = SHA256.Create();
        var k = sha.ComputeHash(material);
        if (!keys.Any(x => x.AsSpan().SequenceEqual(k))) keys.Add(k);
        // double hash — used by some builds
        var k2 = sha.ComputeHash(k);
        if (!keys.Any(x => x.AsSpan().SequenceEqual(k2))) keys.Add(k2);
    }

    /// <summary>
    /// Builds candidate keys from a master password (empty = none) plus the current Windows account
    /// (what Xshell uses when no master password is set).
    /// </summary>
    public static XshellSecret FromMaster(string master, bool includeWindowsAccount = true)
    {
        var s = new XshellSecret();
        if (!string.IsNullOrEmpty(master))
        {
            AddKey(s._keys, Encoding.UTF8.GetBytes(master));      // Xshell 5.1+: RC4 key = SHA256(master password)
            AddKey(s._keys, Encoding.Unicode.GetBytes(master));
            try { AddKey(s._keys, Encoding.GetEncoding(1251).GetBytes(master)); } catch { }
        }
        if (includeWindowsAccount)
        {
            try
            {
                var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
                var user = Environment.UserName;
                if (!string.IsNullOrEmpty(sid))
                {
                    static string Rev(string x) { var a = x.ToCharArray(); Array.Reverse(a); return new string(a); }
                    AddKey(s._keys, Encoding.UTF8.GetBytes(Rev(Rev(user) + sid)));   // Xshell 7 / 8
                    AddKey(s._keys, Encoding.UTF8.GetBytes(user + sid));             // Xshell 5.2 – 6
                    AddKey(s._keys, Encoding.UTF8.GetBytes(sid));                    // Xshell 5.1 – 5.2
                }
            }
            catch { }
        }
        return s;
    }

    /// <summary>
    /// For fields that may be plain or encrypted (Xshell 8 encrypts user names in credential profiles):
    /// returns the decrypted value, the plain value as is, or "" for an encrypted value that can't be decrypted.
    /// Doesn't touch the password counters.
    /// </summary>
    public string MaybeDecrypt(string value)
    {
        if (string.IsNullOrEmpty(value)) return value;
        var v = value.Trim();
        if (!LooksEncrypted(v)) return value;
        int d = Decrypted, f = Failed;
        var r = Decrypt(v);
        Decrypted = d; Failed = f;
        return r ?? "";
    }

    /// <summary>Base64 of at least 33 bytes (ciphertext + 32-byte checksum) — not something a user name looks like.</summary>
    public static bool LooksEncrypted(string v)
    {
        if (v.Length < 44 || v.Length % 4 != 0) return false;
        foreach (var c in v)
            if (!(char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '=')) return false;
        try { return Convert.FromBase64String(v).Length >= 33; } catch { return false; }
    }

    /// <summary>Returns the plaintext password, or null if it can't be verified with the given secret.</summary>
    public string Decrypt(string base64)
    {
        if (string.IsNullOrWhiteSpace(base64) || _keys.Count == 0) return null;
        byte[] blob;
        try { blob = Convert.FromBase64String(base64.Trim()); }
        catch { return null; }
        if (blob.Length < 33) { Failed++; return null; }

        // NetSarang scheme (Xshell 5.1+): base64( RC4(key, password) || SHA256(password) ), key = SHA256(secret)
        foreach (var key in _keys)
            if (TryRc4(key, blob, out var p)) { Decrypted++; return p; }

        foreach (var key in _keys)
        {
            // Layout A: [ ciphertext | hmac(32) ], IV = 0
            if (TryLayout(key, blob, 0, out var p)) { Decrypted++; return p; }
            // Layout B: [ iv(16) | ciphertext | hmac(32) ]
            if (blob.Length >= 49 && TryLayout(key, blob, 16, out p)) { Decrypted++; return p; }
        }
        Failed++;
        return null;
    }

    static bool TryRc4(byte[] key, byte[] blob, out string plain)
    {
        plain = null;
        int n = blob.Length - 32;
        var plainBytes = Rc4(key, blob.AsSpan(0, n));
        var sum = SHA256.HashData(plainBytes);
        if (!sum.AsSpan().SequenceEqual(blob.AsSpan(n))) return false;
        plain = Encoding.UTF8.GetString(plainBytes);
        return true;
    }

    internal static byte[] Rc4(byte[] key, ReadOnlySpan<byte> data)
    {
        var S = new byte[256];
        for (int i = 0; i < 256; i++) S[i] = (byte)i;
        for (int i = 0, j = 0; i < 256; i++)
        {
            j = (j + S[i] + key[i % key.Length]) & 255;
            (S[i], S[j]) = (S[j], S[i]);
        }
        var res = new byte[data.Length];
        for (int k = 0, i = 0, j = 0; k < data.Length; k++)
        {
            i = (i + 1) & 255;
            j = (j + S[i]) & 255;
            (S[i], S[j]) = (S[j], S[i]);
            res[k] = (byte)(data[k] ^ S[(S[i] + S[j]) & 255]);
        }
        return res;
    }

    /// <summary>Test helper: encrypts like Xshell does with a master password.</summary>
    internal static string EncryptForTest(string master, string password)
    {
        var key = SHA256.HashData(Encoding.UTF8.GetBytes(master));
        var p = Encoding.UTF8.GetBytes(password);
        return Convert.ToBase64String(Rc4(key, p).Concat(SHA256.HashData(p)).ToArray());
    }

    static bool TryLayout(byte[] key, byte[] blob, int ivLen, out string plain)
    {
        plain = null;
        int bodyLen = blob.Length - 32;
        if (bodyLen <= ivLen || (bodyLen - ivLen) % 16 != 0) return false;
        var tag = blob.AsSpan(bodyLen).ToArray();

        using var hmac = new HMACSHA256(key);
        // the integrity tag covers either the whole body (iv+ct) or just the ciphertext — accept either
        var full = hmac.ComputeHash(blob, 0, bodyLen);
        bool ok = full.AsSpan().SequenceEqual(tag);
        if (!ok && ivLen > 0)
        {
            var ctOnly = hmac.ComputeHash(blob, ivLen, bodyLen - ivLen);
            ok = ctOnly.AsSpan().SequenceEqual(tag);
        }
        if (!ok) return false;

        var iv = new byte[16];
        if (ivLen == 16) Array.Copy(blob, 0, iv, 0, 16);
        var ct = blob.AsSpan(ivLen, bodyLen - ivLen).ToArray();

        foreach (var keySize in new[] { 32, 16 })
        {
            if (key.Length < keySize) continue;
            try
            {
                using var aes = Aes.Create();
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.None;
                aes.Key = key.AsSpan(0, keySize).ToArray();
                aes.IV = iv;
                using var dec = aes.CreateDecryptor();
                var buf = dec.TransformFinalBlock(ct, 0, ct.Length);
                var text = Unpad(buf);
                if (text != null) { plain = text; return true; }
            }
            catch { }
        }
        return false;
    }

    static string Unpad(byte[] buf)
    {
        if (buf.Length == 0) return "";
        int pad = buf[^1];
        int len = buf.Length;
        if (pad is > 0 and <= 16 && pad <= buf.Length)
        {
            bool valid = true;
            for (int i = buf.Length - pad; i < buf.Length; i++) if (buf[i] != pad) { valid = false; break; }
            if (valid) len = buf.Length - pad;
        }
        var body = buf.AsSpan(0, len);
        // Xshell stores passwords as UTF-16LE; fall back to UTF-8
        if (len % 2 == 0)
        {
            var u = Encoding.Unicode.GetString(body);
            if (Printable(u)) return u;
        }
        var utf8 = Encoding.UTF8.GetString(body);
        return Printable(utf8) ? utf8 : "";
    }

    static bool Printable(string s)
    {
        foreach (var c in s) if (c < 0x20 && c is not ('\t' or '\r' or '\n')) return false;
        return true;
    }
}
