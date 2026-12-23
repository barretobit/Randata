using RandataApi.Infrastructure;
using RandataApi.Services;

namespace RandataApi.Tests;

public sealed class ConnectionCheckTests
{
    [Theory]
    [InlineData(true, true, true, "Randata reaches the database")]
    [InlineData(true, true, false, "login fails")]
    [InlineData(false, true, false, "the database server cannot be reached")]
    [InlineData(false, false, false, "port 3306 is probably blocked")]
    public void The_conclusion_names_what_fails(bool database, bool comparison, bool login, string expected) =>
        Assert.Contains(expected, ConnectionCheck.Conclude(database, comparison, login));
}

public sealed class PasswordsTests
{
    [Fact]
    public void A_password_matches_its_own_hash_only()
    {
        var hash = BCrypt.Net.BCrypt.HashPassword("secret");

        Assert.True(Passwords.Matches("secret", hash));
        Assert.False(Passwords.Matches("other", hash));
        Assert.False(Passwords.Matches("secret", "$2-broken"));
        Assert.True(Passwords.Matches("plain", "plain"));
    }
}
