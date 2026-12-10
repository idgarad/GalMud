using GalMud.Server.World;

namespace GalMud.Server.Simulation;

/// <summary>A ship's live kinematics, as the simulation has them now. A ship in H-Space is outside C-Space.</summary>
public sealed record LiveShip(Vec3 PositionKm, Vec3 VelocityKmS, bool InTransit = false);

/// <summary>Read access to live ship positions, for reports that would otherwise show the last save.</summary>
public interface ILiveShips
{
    /// <summary>The ship's live state, or null if its system is not active.</summary>
    LiveShip? Live(long shipId);
}

/// <summary>
/// Runs the active systems (ADR 004): a fixed 20 ticks per second, one lock around all simulation state.
/// A system becomes active when a player connection attaches to it and freezes when the last one detaches;
/// it is saved about once a second, when it freezes and when the server stops.
/// If the server falls behind, ticks are skipped rather than run faster, so simulated time runs slow.
/// </summary>
public sealed class SimulationHost : BackgroundService, ILiveShips
{
    public const int TicksPerSecond = 20;
    private const int SaveEveryTicks = TicksPerSecond;

    private readonly SimStore _store;
    private readonly ILogger<SimulationHost> _logger;

    private readonly object _lock = new();
    private readonly Dictionary<long, SystemState> _systems = new();
    private readonly Dictionary<long, int> _presence = new();
    private readonly Dictionary<long, SystemState> _shipSystems = new();

    // Activation and freezing are serialised, so a system is never loaded while it is being saved.
    private readonly SemaphoreSlim _activation = new(1, 1);
    // Saves are serialised and snapshot inside the gate, so an older snapshot never overwrites a newer one.
    private readonly SemaphoreSlim _saveGate = new(1, 1);

    public SimulationHost(SimStore store, ILogger<SimulationHost> logger)
    {
        _store = store;
        _logger = logger;
    }

    /// <summary>Registers a connection's presence in a system, activating the system if it was frozen.</summary>
    public async Task AttachAsync(long systemId, CancellationToken ct)
    {
        await _activation.WaitAsync(ct);
        try
        {
            lock (_lock)
            {
                if (_presence.TryGetValue(systemId, out var n))
                {
                    _presence[systemId] = n + 1;
                    return;
                }
            }
            var sys = await _store.LoadAsync(systemId, ct);
            lock (_lock)
            {
                _systems[systemId] = sys;
                _presence[systemId] = 1;
                foreach (var ship in sys.Ships.Values) _shipSystems[ship.Id] = sys;
            }
            _logger.LogInformation("System {System} active with {Ships} ships.", systemId, sys.Ships.Count);
        }
        finally
        {
            _activation.Release();
        }
    }

    /// <summary>Removes a connection's presence. The last one out freezes and saves the system.</summary>
    public async Task DetachAsync(long systemId)
    {
        await _activation.WaitAsync();
        try
        {
            await _saveGate.WaitAsync();
            try
            {
                List<ShipSnapshot> snapshot;
                lock (_lock)
                {
                    if (!_presence.TryGetValue(systemId, out var n)) return;
                    if (n > 1)
                    {
                        _presence[systemId] = n - 1;
                        return;
                    }
                    _presence.Remove(systemId);
                    var sys = _systems[systemId];
                    _systems.Remove(systemId);
                    foreach (var id in sys.Ships.Keys) _shipSystems.Remove(id);
                    snapshot = sys.Ships.Values.Select(s => Snapshot(sys, s)).ToList();
                }
                await _store.SaveAsync(snapshot);
                _logger.LogInformation("System {System} frozen.", systemId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Saving system {System} on freeze failed.", systemId);
            }
            finally
            {
                _saveGate.Release();
            }
        }
        finally
        {
            _activation.Release();
        }
    }

    /// <summary>Runs <paramref name="action"/> on a live ship under the simulation lock; <paramref name="notLive"/> if its system is frozen.</summary>
    public T WithShip<T>(long shipId, Func<SystemState, ShipState, T> action, T notLive)
    {
        lock (_lock)
        {
            return _shipSystems.TryGetValue(shipId, out var sys) && sys.Ships.TryGetValue(shipId, out var ship)
                ? action(sys, ship)
                : notLive;
        }
    }

    /// <summary>
    /// Every active system with its ships' true positions and velocities (ADR 006: the server-only positions
    /// channel). The ship's own id is the server's truth, so this never goes to a client.
    /// </summary>
    public IReadOnlyList<(long SystemId, IReadOnlyList<(long ShipId, Vec3 PositionKm, Vec3 VelocityKmS)> Ships)> ActiveSystems()
    {
        lock (_lock)
        {
            return _systems.Values.Select(sys => (sys.Id,
                (IReadOnlyList<(long, Vec3, Vec3)>)sys.Ships.Values.Select(s => (s.Id, s.PositionKm, s.VelocityKmS)).ToList())).ToList();
        }
    }

    /// <summary>Whether the ship is in an active system now.</summary>
    public bool IsLive(long shipId)
    {
        lock (_lock) return _shipSystems.ContainsKey(shipId);
    }

    /// <inheritdoc />
    public LiveShip? Live(long shipId) =>
        WithShip<LiveShip?>(shipId, (_, s) => new LiveShip(s.PositionKm, s.VelocityKmS, s.InTransit), null);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1.0 / TicksPerSecond));
        long tick = 0;
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                lock (_lock)
                {
                    foreach (var sys in _systems.Values)
                    {
                        try
                        {
                            NavEngine.Step(sys, NavEngine.Dt);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, "Tick failed in system {System}.", sys.Id);
                        }
                    }
                }
                if (++tick % SaveEveryTicks == 0) _ = SaveDirtyAsync(wait: false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await SaveDirtyAsync(wait: true);
    }

    /// <summary>Saves every ship that changed since its last save. A periodic save skips if one is still running.</summary>
    private async Task SaveDirtyAsync(bool wait)
    {
        if (wait) await _saveGate.WaitAsync();
        else if (!await _saveGate.WaitAsync(0)) return;
        List<ShipSnapshot> snapshot;
        try
        {
            lock (_lock)
            {
                snapshot = _systems.Values.SelectMany(sys => sys.Ships.Values.Where(s => s.Dirty).Select(s => Snapshot(sys, s))).ToList();
            }
            await _store.SaveAsync(snapshot);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Periodic save failed.");
            lock (_lock)
            {
                // Make sure what failed is written next time.
                foreach (var sys in _systems.Values)
                foreach (var ship in sys.Ships.Values) ship.Dirty = true;
            }
        }
        finally
        {
            _saveGate.Release();
        }
    }

    // Call under _lock.
    private static ShipSnapshot Snapshot(SystemState sys, ShipState s)
    {
        s.Dirty = false;
        // Charges are saved as time left, since simulated time restarts when the system is next loaded.
        var left = s.ExReadyAt.Select(t => Math.Max(0, t - sys.Time)).ToArray();
        return new ShipSnapshot(s.Id, s.PositionKm, s.VelocityKmS, s.Facing, s.Alert, s.HullStress, s.Order?.ToJson(), left,
            OrderRecord.ToJson(s.History, sys.Time, DateTimeOffset.UtcNow));
    }
}
