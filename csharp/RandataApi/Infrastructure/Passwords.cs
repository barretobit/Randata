using BCrypt.Net;

namespace RandataApi.Infrastructure;

public static class Passwords
{
    public static string Hash(string password) => BCrypt.Net.BCrypt.HashPassword(password);

    /// <summary>Whether a password is the stored one. Some old users have their password stored as plain text.</summary>
    public static bool Matches(string password, string stored)
    {
        if (!stored.StartsWith("$2", StringComparison.Ordinal)) return stored == password;
        try
        {
            return BCrypt.Net.BCrypt.Verify(password, stored);
        }
        catch (SaltParseException)
        {
            return false;
        }
    }
}
