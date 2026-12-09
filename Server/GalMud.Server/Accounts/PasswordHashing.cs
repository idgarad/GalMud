using System.Security.Cryptography;
using System.Text;

namespace GalMud.Server.Accounts;

/// <summary>A stored password verifier: never the password itself.</summary>
public sealed record PasswordHash(byte[] Hash, byte[] Salt, int Iterations);

/// <summary>
/// PBKDF2-HMAC-SHA256 password hashing using only the .NET base library.
/// 600,000 iterations follows the OWASP Password Storage Cheat Sheet recommendation for
/// PBKDF2-HMAC-SHA256. The iteration count is stored per account so it can be raised later.
/// </summary>
public static class PasswordHashing
{
    private const int CurrentIterations = 600_000;
    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    /// <summary>Creates a new salted hash for <paramref name="password"/>.</summary>
    public static PasswordHash Create(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        return new PasswordHash(Derive(password, salt, CurrentIterations), salt, CurrentIterations);
    }

    /// <summary>Checks <paramref name="password"/> against a stored hash in constant time.</summary>
    public static bool Verify(string password, PasswordHash stored) =>
        CryptographicOperations.FixedTimeEquals(Derive(password, stored.Salt, stored.Iterations), stored.Hash);

    /// <summary>
    /// Performs the same work as a real verification and discards it. Used when an account does
    /// not exist, so response time does not reveal which account names are registered.
    /// </summary>
    public static void BurnEquivalentWork(string password) =>
        Derive(password, new byte[SaltBytes], CurrentIterations);

    private static byte[] Derive(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, HashBytes);
}
