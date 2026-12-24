using System.Threading.Channels;
using Microsoft.Extensions.Options;
using RandataApi.Data;
using RandataApi.Models;

namespace RandataApi.Services;

/// <summary>
/// Writes the request log in the background, so no answer waits for it. When the database is away or too many requests
/// come, rows are left out: the log must never harm the API.
/// </summary>
public sealed class RequestLogWriter(
    RequestLogStore store, VisitorLocations locations, IOptions<RandataOptions> options, ILogger<RequestLogWriter> logger) : BackgroundService
{
    private const int MaxWaiting = 1_000;

    private static readonly TimeSpan PauseBetweenWrites = TimeSpan.FromSeconds(10);

    private readonly Channel<RequestLogEntry> waiting = Channel.CreateBounded<RequestLogEntry>(
        new BoundedChannelOptions(MaxWaiting) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    public void Add(RequestLogEntry entry) => waiting.Writer.TryWrite(entry);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (await waiting.Reader.WaitToReadAsync(stoppingToken))
        {
            await WriteWaitingAsync(stoppingToken);
            await Task.Delay(PauseBetweenWrites, stoppingToken);
        }
    }

    private async Task WriteWaitingAsync(CancellationToken cancellationToken)
    {
        var entries = new List<RequestLogEntry>();
        while (waiting.Reader.TryRead(out var entry)) entries.Add(entry);
        try
        {
            var rowsLeftToday = options.Value.RequestLogRowsPerDay - await store.CountSinceAsync(DateTime.UtcNow.Date);
            if (rowsLeftToday < entries.Count)
                logger.LogWarning("The request log is full for today: {Count} requests are not logged.", entries.Count - Math.Max(0, rowsLeftToday));

            var located = new List<RequestLogEntry>();
            foreach (var entry in entries.Take(rowsLeftToday))
                located.Add(await AddLocationAsync(entry, cancellationToken));
            await store.AddAsync(located);
            await store.DeleteOldAsync();
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("{Count} requests are not logged: {Error}", entries.Count, error.Message);
        }
    }

    private async Task<RequestLogEntry> AddLocationAsync(RequestLogEntry entry, CancellationToken cancellationToken)
    {
        var location = await locations.FindAsync(entry.ClientAddress, cancellationToken);
        return entry with
        {
            Country = location?.Country, Region = location?.Region, City = location?.City, Organization = location?.Organization,
        };
    }
}
