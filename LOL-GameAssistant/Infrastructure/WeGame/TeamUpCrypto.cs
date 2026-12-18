using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace LOL_GameAssistant.Infrastructure.WeGame;

/// <summary>
/// 人才市场 room_id 解密。
///
/// 逆向结论（2026-12-03，9 组真实样本 9/9、12 个实时房间 12/12）：
///   room_id = base64( AES-128-CBC(party_id, key, iv) )
///   iv      = "d41d8cd98f00b204"（固定，即 MD5("") 前 16 字符）
///   key     = roleid &gt;= 2^32 ? MD5(roleid 十进制)[:16] : "d41d8cd98f00b204"
/// 其中 roleid 是房主成员在 members[] 里的 64 位 WeGame id，不是 room_info.owner（10 位 QQ 号）。
///
/// pallas 的 decryptionRoomId(out, room_id, host_lo, host_hi) 收的是 64 位 host_id 拆成的两半：
/// 高 32 位为 0 时拼出来的串为空，key 退化成常量。
/// </summary>
public static class TeamUpCrypto
{
    /// <summary>固定 IV，同时是 host_id &lt; 2^32 时的退化 key。</summary>
    public const string DefaultKey = "d41d8cd98f00b204";

    private const int UuidLength = 36;

    /// <summary>按房主 roleid 派生 AES-128 key（16 个 ASCII 字符）。</summary>
    public static string KeyForHost(long hostId)
    {
        if (hostId < (1L << 32)) return DefaultKey;
        byte[] hash = MD5.HashData(Encoding.ASCII.GetBytes(
            hostId.ToString(CultureInfo.InvariantCulture)));
        return Convert.ToHexString(hash).ToLowerInvariant()[..16];
    }

    /// <summary>用当前房主 roleid 把 LCU party_id 加密成人才市场 room_id。</summary>
    public static string EncryptPartyId(string partyId, long hostId)
    {
        if (!IsUuid(partyId)) throw new ArgumentException("party_id 必须是 UUID 形式", nameof(partyId));
        using Aes aes = Aes.Create();
        aes.KeySize = 128;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        aes.Key = Encoding.ASCII.GetBytes(KeyForHost(hostId));
        aes.IV = Encoding.ASCII.GetBytes(DefaultKey);
        byte[] plain = Encoding.ASCII.GetBytes(partyId.ToLowerInvariant());
        byte[] cipher = aes.CreateEncryptor().TransformFinalBlock(plain, 0, plain.Length);
        return Convert.ToBase64String(cipher);
    }

    /// <summary>用房主 roleid 解 room_id，成功返回 party_id（UUID）。</summary>
    public static bool TryDecryptPartyId(string? roomId, long hostId, out string partyId)
        => TryDecryptPartyId(roomId, hostId, out partyId, out _);

    /// <summary>同上，额外给出实际生效的 key，便于排障与打点。</summary>
    public static bool TryDecryptPartyId(string? roomId, long hostId, out string partyId, out string usedKey)
    {
        partyId = "";
        usedKey = "";
        if (string.IsNullOrWhiteSpace(roomId)) return false;

        byte[] cipher;
        try
        {
            string padded = roomId + new string('=', (4 - (roomId.Length % 4)) % 4);
            cipher = Convert.FromBase64String(padded);
        }
        catch (FormatException)
        {
            return false;
        }
        if (cipher.Length == 0 || cipher.Length % 16 != 0) return false;

        foreach (string key in CandidateKeys(hostId))
        {
            if (TryDecrypt(cipher, key, out partyId))
            {
                usedKey = key;
                return true;
            }
        }
        return false;
    }

    /// <summary>UUID 形状校验（8-4-4-4-12，全 hex）。</summary>
    public static bool IsUuid(string? value)
    {
        if (value is null || value.Length != UuidLength) return false;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (i is 8 or 13 or 18 or 23)
            {
                if (c != '-') return false;
            }
            else if (!Uri.IsHexDigit(c))
            {
                return false;
            }
        }
        return true;
    }

    private static IEnumerable<string> CandidateKeys(long hostId)
    {
        string primary = KeyForHost(hostId);
        yield return primary;

        // 兜底：host_id 位宽判断失手时，再试一次 md5 与常量
        string md5 = Convert.ToHexString(MD5.HashData(Encoding.ASCII.GetBytes(
            hostId.ToString(CultureInfo.InvariantCulture)))).ToLowerInvariant()[..16];
        if (md5 != primary) yield return md5;
        if (DefaultKey != primary && DefaultKey != md5) yield return DefaultKey;
    }

    private static bool TryDecrypt(byte[] cipher, string key, out string partyId)
    {
        partyId = "";
        if (key.Length != 16) return false;
        try
        {
            using Aes aes = Aes.Create();
            aes.KeySize = 128;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            aes.Key = Encoding.ASCII.GetBytes(key);
            aes.IV = Encoding.ASCII.GetBytes(DefaultKey);
            byte[] plain = aes.CreateDecryptor().TransformFinalBlock(cipher, 0, cipher.Length);
            if (plain.Length < UuidLength) return false;
            string text = Encoding.ASCII.GetString(plain, 0, UuidLength);
            if (!IsUuid(text)) return false;
            partyId = text.ToLowerInvariant();
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }
}
