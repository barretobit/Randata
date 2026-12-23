using System.Reflection;

namespace RandataApi;

/// <summary>The running build, shown on /health.</summary>
public static class ApiVersion
{
    public static string Version { get; }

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
