using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Meety.Nexus.Server.Accounts;

/// <summary>One-time codes and device tokens. Only their hashes are stored; they are random and long
/// enough that a plain hash cannot be calculated back.</summary>
public static class Secrets
{
    /// <summary>32 characters without I, L, O and U, so 5 bits each.</summary>
    private const string CodeCharacters = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    private const int CodeLength = 12;
    private const int TokenBytes = 32;

    /// <summary>60 random bits as <c>XXXX-XXXX-XXXX</c>.</summary>
    public static string NewCode()
    {
        string plain = RandomNumberGenerator.GetString(CodeCharacters, CodeLength);
        return $"{plain[..4]}-{plain[4..8]}-{plain[8..]}";
    }

    internal static (string Code, byte[] Hash) NewCodeWithHash()
    {
        string code = NewCode();
        return (code, HashCode(code)!);
    }

    /// <summary>Accepts a code as people type it: any case, with or without hyphens and spaces, and
    /// with the letters that are easily mistaken for digits.</summary>
    /// <returns><c>null</c> if it cannot be a code.</returns>
    public static byte[]? HashCode(string? typed)
    {
        if (typed is null || typed.Length > 64)
        {
            return null;
        }

        StringBuilder plain = new(CodeLength);
        foreach (char character in typed.ToUpperInvariant())
        {
            char read = character switch { 'O' => '0', 'I' or 'L' => '1', _ => character };
            if (CodeCharacters.Contains(read, StringComparison.Ordinal))
            {
                plain.Append(read);
            }
            else if (read is not ('-' or ' '))
            {
                return null;
            }
        }

        return plain.Length == CodeLength ? Hash(plain.ToString()) : null;
    }

    /// <summary>256 random bits as text.</summary>
    public static string NewToken() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(TokenBytes));

    /// <returns><c>null</c> if it cannot be a token.</returns>
    public static byte[]? HashToken(string? token) =>
        token is { Length: 43 } && Base64Url.IsValid(token) ? Hash(token) : null;

    private static byte[] Hash(string secret) => SHA256.HashData(Encoding.UTF8.GetBytes(secret));
}
