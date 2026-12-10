using Npgsql;
using GalMud.Server.Simulation;

namespace GalMud.Server.Channels;

/// <summary>
/// Runs the channels' source methods (ADR 006). Every <see cref="Tick"/> it publishes an entry on each channel that
/// has a subscriber and is due by its interval, and on each active system's server-only positions channel.
/// </summary>
public sealed class ChannelPump : BackgroundService
{
    public static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(50);

    private readonly ChannelHub _hub;
    private readonly ChannelSources _sources;
    private readonly SimulationHost _sim;
    private readonly ILogger<ChannelPump> _logger;

    public ChannelPump(ChannelHub hub, ChannelSources sources, SimulationHost sim, ILogger<ChannelPump> logger)
    {
        _hub = hub;
        _sources = sources;
        _sim = sim;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Tick);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await PumpOnceAsync(DateTimeOffset.UtcNow, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Running the channel sources failed.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>One pass: every due channel gets an entry. Public for tests.</summary>
    public async Task PumpOnceAsync(DateTimeOffset now, CancellationToken ct)
    {
        // Server-only truth for every active system, whether or not anyone is subscribed: the archive needs it.
        foreach (var (systemId, ships) in _sim.ActiveSystems())
        {
            var positions = _hub.Instance(StockChannels.Positions, ChannelHub.SystemOwner(systemId));
            if (!Due(positions, now)) continue;
            positions.LastProduced = now;
            _hub.Publish(positions, positions.Owner, ChannelSources.Positions(ships), now);
        }

        // Player channels only while someone is listening.
        foreach (var instance in _hub.Instances)
        {
            if (instance.Spec.ServerOnly || instance.Subscribers == 0 || !Due(instance, now)) continue;
            instance.LastProduced = now;
            if (await _sources.ProduceAsync(instance.Spec, instance.Owner, ct) is { } data)
                _hub.Publish(instance, instance.Owner, data, now);
        }
    }

    // Small slack, so a 200 ms channel is not skipped for a tick that came a millisecond early.
    private static bool Due(ChannelInstance i, DateTimeOffset now) =>
        i.Spec.Interval is { } every && now - i.LastProduced >= every - TimeSpan.FromMilliseconds(5);
}

/// <summary>
/// Writes channel entries to the archive (ADR 006), in batches, so events can be reconstructed later. Memory keeps
/// entries only for their time to live; the archive keeps them for the life of the data (no pruning yet).
/// </summary>
public sealed class ChannelArchive : BackgroundService
{
    public static readonly TimeSpan FlushEvery = TimeSpan.FromSeconds(1);
    private const int Batch = 500;

    private readonly ChannelHub _hub;
    private readonly NpgsqlDataSource _db;
    private readonly ILogger<ChannelArchive> _logger;

    public ChannelArchive(ChannelHub hub, NpgsqlDataSource db, ILogger<ChannelArchive> logger)
    {
        _hub = hub;
        _db = db;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(FlushEvery);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken)) await FlushAsync(CancellationToken.None);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await FlushAsync(CancellationToken.None); // what was published before the stop
    }

    /// <summary>Writes everything waiting. Public for tests.</summary>
    public async Task FlushAsync(CancellationToken ct)
    {
        while (_hub.TakeForArchive(Batch) is { Count: > 0 } entries)
        {
            try
            {
                await using var conn = await _db.OpenConnectionAsync(ct);
                await using var batch = new NpgsqlBatch(conn);
                foreach (var e in entries)
                {
                    var c = new NpgsqlBatchCommand(
                        "INSERT INTO channel_archive (channel, owner, seq, utc, type, source, data) VALUES ($1, $2, $3, $4, $5, $6, $7::jsonb)");
                    foreach (var v in new object[] { e.Channel, e.Owner, e.Seq, e.Utc, e.Type, e.Source, System.Text.Json.JsonSerializer.Serialize(e.Data) })
                        c.Parameters.Add(new NpgsqlParameter { Value = v });
                    batch.BatchCommands.Add(c);
                }
                await batch.ExecuteNonQueryAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A lost batch loses history, not game state: log it and carry on.
                _logger.LogError(ex, "Archiving {Count} channel entries failed.", entries.Count);
            }
        }
    }
}
