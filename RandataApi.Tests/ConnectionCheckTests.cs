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
