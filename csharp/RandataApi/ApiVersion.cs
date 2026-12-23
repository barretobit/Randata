using System.Reflection;

namespace RandataApi;

/// <summary>
/// Which build is running, shown on GET /health to tell whether the latest code is deployed.
/// <see cref="Version"/> is &lt;Version&gt; in RandataApi.csproj: raise it with every API change.
/// <see cref="Commit"/> is the git commit the build was made from; the .NET SDK adds it.
/// </summary>
public static class ApiVersion
{
    public static string Version { get; }

    /// <summary>Short commit hash, or null when the build was made outside a git checkout.</summary>
    public static string? Commit { get; }

    static ApiVersion()
    {
        // The SDK writes "<Version>+<full commit hash>".
        var informationalVersion = typeof(ApiVersion).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        var parts = informationalVersion.Split('+', 2);
        Version = parts[0];
        Commit = parts.Length == 2 && parts[1].Length >= 7 ? parts[1][..7] : null;
    }
}
