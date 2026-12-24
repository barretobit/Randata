using System.Net;
using Microsoft.Extensions.Options;
using RandataApi.Infrastructure;

namespace RandataApi.Services;

public sealed record VisitorLocation(string? Country, string? Region, string? City, string? Organization);

/// <summary>
/// Asks ipwho.is where a visitor is: free, without a key, 1,000 requests per day. It gets the network of the visitor,
/// not the full address, which is enough for the city. Used by one thread only.
/// </summary>
public sealed class VisitorLocations(HttpClient httpClient, IOptions<RandataOptions> options, ILogger<VisitorLocations> logger)
{
    private const int MaxKept = 1_000;

    /// <summary>After a failure, such as a used up daily limit. The requests are logged without a place until then.</summary>
    private static readonly TimeSpan PauseAfterFailure = TimeSpan.FromHours(1);

    private readonly Dictionary<IPAddress, VisitorLocation?> locationByNetwork = [];

    private DateTime pausedUntil;

    /// <summary>Null when the place is not known. Never throws, except when the app shuts down.</summary>
    public async Task<VisitorLocation?> FindAsync(string? clientAddress, CancellationToken cancellationToken)
    {
        if (!options.Value.VisitorLocationsEnabled || !IPAddress.TryParse(clientAddress, out var address)) return null;

        var network = ClientAddress.NetworkOf(address, ipv4Bits: 24, ipv6Bits: 48);
        if (locationByNetwork.TryGetValue(network, out var location)) return location;
        if (DateTime.UtcNow < pausedUntil) return null;

        try
        {
            location = await AskAsync(network, cancellationToken);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            pausedUntil = DateTime.UtcNow + PauseAfterFailure;
            logger.LogWarning("No visitor locations until {PausedUntil:HH:mm} UTC: {Error}", pausedUntil, error.Message);
            return null;
        }
        if (locationByNetwork.Count >= MaxKept) locationByNetwork.Clear();
        return locationByNetwork[network] = location;
    }

    private async Task<VisitorLocation?> AskAsync(IPAddress network, CancellationToken cancellationToken)
    {
        var answer = await httpClient.GetFromJsonAsync<Answer>(
            $"{network}?fields=success,country,region,city,connection.org,connection.isp", cancellationToken);
        // No success: for example an address of a private network.
        return answer is { Success: true }
            ? new VisitorLocation(answer.Country, answer.Region, answer.City, answer.Connection?.Org ?? answer.Connection?.Isp)
            : null;
    }

    private sealed record Answer(bool Success, string? Country, string? Region, string? City, Connection? Connection);

    private sealed record Connection(string? Org, string? Isp);
}
