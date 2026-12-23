using BCrypt.Net;

namespace RandataApi.Infrastructure;

public static class Passwords
{
    /// <summary>Some old users still have a plain text password.</summary>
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
