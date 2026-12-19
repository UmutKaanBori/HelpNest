using System.Security.Cryptography;
using System.Text;

namespace HelpNestApp;

/// <summary>
/// Parola özeti: PBKDF2-HMAC-SHA256, 100.000 tur, 16 baytlık rastgele tuz, 32 baytlık özet.
/// Saklama biçimi "tuzHex$özetHex" (küçük harf). HelpNest yönetim kullanıcıları (users.password_hash) ve
/// mağaza müşterileri (kullanicilar.sifre) aynı biçimi kullanır; mevcut kayıtlar değişmeden doğrulanır.
/// </summary>
public static class PasswordHasher
{
    const int Iterations = 100_000;
    const int SaltBytes = 16;
    const int HashBytes = 32;

    /// <summary>Parolayı özetler. <paramref name="saltHex"/> verilmezse yeni rastgele tuz üretilir.</summary>
    public static string Hash(string password, string? saltHex = null)
    {
        saltHex ??= Convert.ToHexString(RandomNumberGenerator.GetBytes(SaltBytes)).ToLowerInvariant();
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), Convert.FromHexString(saltHex),
            Iterations, HashAlgorithmName.SHA256, HashBytes);
        return saltHex + "$" + Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>Parolayı saklanan özetle sabit zamanlı karşılaştırır. Biçimi bozuk kayıt (ör. silinmiş hesap) eşleşmez.</summary>
    public static bool Verify(string password, string stored)
    {
        var parts = stored.Split('$');
        if (parts.Length != 2) return false;
        try
        {
            return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(Hash(password, parts[0])), Encoding.UTF8.GetBytes(stored));
        }
        catch (FormatException) { return false; }
    }
}
