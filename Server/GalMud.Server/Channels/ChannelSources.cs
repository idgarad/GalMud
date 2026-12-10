using System.Globalization;
using GalMud.Server.Protocol;
using GalMud.Server.Simulation;
using GalMud.Server.World;

namespace GalMud.Server.Channels;

/// <summary>
/// The methods that feed the stock channels (ADR 006). Each returns one entry's data for its owner, or null when
/// there is nothing to say (the ship's system is frozen, say). Object identities are re-read from the database
/// every <see cref="IdentityRefresh"/>; positions are live from the simulation.
/// </summary>
public sealed class ChannelSources
{
    /// <summary>How often Channel 1 identities are re-read; positions are live on every entry.</summary>
    public static readonly TimeSpan IdentityRefresh = TimeSpan.FromSeconds(5);

    private readonly WorldStore _world;
    private readonly SimulationHost _sim;
    private readonly ChannelHub _hub;
    private readonly Dictionary<long, Cache> _caches = new();

    private sealed record Cache(DateTimeOffset At, long SystemId, string SystemName, IReadOnlyList<Channel1Object> Objects, IReadOnlyList<PassiveContact> Ships);

    public ChannelSources(WorldStore world, SimulationHost sim, ChannelHub hub)
    {
        _world = world;
        _sim = sim;
        _hub = hub;
    }

    /// <summary>Runs the source of <paramref name="spec"/> for one owner.</summary>
    public Task<object?> ProduceAsync(ChannelSpec spec, string owner, CancellationToken ct) => spec.Name switch
    {
        "nav" => Task.FromResult(Nav(ShipOf(owner))),
        "grid" => GridAsync(ShipOf(owner), ct),
        "ch1" => Ch1Async(ShipOf(owner), ct),
        _ => Task.FromResult<object?>(null),
    };

    private static long ShipOf(string owner) => long.Parse(owner["ship:".Length..], CultureInfo.InvariantCulture);

    /// <summary>The nav channel: the COURSE method, plus the ship's own fix.</summary>
    private object? Nav(long shipId) =>
        _sim.WithShip<object?>(shipId, (sys, ship) =>
        {
            var data = new Dictionary<string, object?> { ["time"] = sys.Time, ["km"] = ship.PositionKm.ToArray() };
            foreach (var (key, value) in GameSession.CourseFields(sys, ship)) data[key] = value;
            return data;
        }, null);

    private async Task<Cache?> CacheAsync(long shipId, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        Cache? cache;
        lock (_caches) _caches.TryGetValue(shipId, out cache);
        if (cache is not null && now - cache.At < IdentityRefresh) return cache;
        if (await _world.GetFixAsync(shipId, ct) is not { } fix) return null;
        cache = new Cache(now, fix.SystemId, fix.SystemName,
            await _world.GetChannel1Async(fix.SystemId, shipId, ct),
            await _world.GetShipsAsync(fix.SystemId, shipId, ct));
        lock (_caches) _caches[shipId] = cache;
        return cache;
    }

    /// <summary>
    /// The grid channel: Channel 1 objects and passive contacts near the ship, with live geometry relative to it.
    /// Contacts carry the ship's own contact references, never a ship's ID.
    /// </summary>
    private async Task<object?> GridAsync(long shipId, CancellationToken ct)
    {
        if (_sim.Live(shipId) is not { } own || await CacheAsync(shipId, ct) is not { } grid) return null;
        var objects = new List<(double Range, object Entry)>();
        foreach (var o in grid.Objects)
        {
            var live = ShipIdOf(o.Id) is { } id ? _sim.Live(id) : null;
            var g = Geometry(own, live?.PositionKm ?? o.PositionKm, live?.VelocityKmS ?? Vec3.Zero);
            objects.Add((g.Range, new
            {
                id = o.Id, source = "ch1", kind = o.Kind, name = o.Name,
                rangeKm = g.Range, bearing = g.Bearing, pitch = g.Pitch, relKm = g.Rel, closingMs = g.ClosingMs,
            }));
        }
        foreach (var c in grid.Ships)
        {
            var live = _sim.Live(c.ShipId);
            var g = Geometry(own, live?.PositionKm ?? c.PositionKm, live?.VelocityKmS ?? Vec3.Zero);
            if (g.Range > Sensors.PassiveRangeKm) continue;
            objects.Add((g.Range, new
            {
                id = _hub.ContactId(shipId, c.ShipId), source = "scan:passive",
                rangeKm = g.Range, bearing = g.Bearing, pitch = g.Pitch, relKm = g.Rel, closingMs = g.ClosingMs,
            }));
        }
        return new { rangeKm = Sensors.PassiveRangeKm, objects = objects.OrderBy(x => x.Range).Select(x => x.Entry).ToArray() };
    }

    /// <summary>Channel 1 as the ship receives it (INC-015): every object with its star-centred position.</summary>
    private async Task<object?> Ch1Async(long shipId, CancellationToken ct)
    {
        if (!_sim.IsLive(shipId) || await CacheAsync(shipId, ct) is not { } ch1) return null;
        return new
        {
            system = new { id = ch1.SystemId, name = ch1.SystemName },
            objects = ch1.Objects.Select(o => new
            {
                id = o.Id, kind = o.Kind, name = o.Name, parent = o.ParentId, radiusKm = o.RadiusKm,
                km = ((ShipIdOf(o.Id) is { } id ? _sim.Live(id)?.PositionKm : null) ?? o.PositionKm).ToArray(),
            }).ToArray(),
        };
    }

    /// <summary>The server-only positions channel for one active system: every ship's true state.</summary>
    public static object Positions(IReadOnlyList<(long ShipId, Vec3 PositionKm, Vec3 VelocityKmS)> ships) => new
    {
        ships = ships.Select(s => new { id = s.ShipId, km = s.PositionKm.ToArray(), velocityKmS = s.VelocityKmS.ToArray() }).ToArray(),
    };

    private static (double Range, double Bearing, double Pitch, double[] Rel, double ClosingMs) Geometry(LiveShip own, Vec3 at, Vec3 velocity)
    {
        var rel = at - own.PositionKm;
        var r = Relative.From(own.PositionKm, at);
        var closing = r.RangeKm > 1e-12 ? -Vec3.Dot(velocity - own.VelocityKmS, rel / r.RangeKm) * 1000 : 0;
        return (r.RangeKm, r.Bearing, r.Pitch, rel.ToArray(), closing);
    }

    /// <summary>The ship behind a Channel 1 reference (<c>ship:N</c> or <c>beacon:N</c>), if any.</summary>
    public static long? ShipIdOf(string id)
    {
        var colon = id.IndexOf(':');
        return colon > 0 && id[..colon] is "ship" or "beacon"
               && long.TryParse(id[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
    }
}
