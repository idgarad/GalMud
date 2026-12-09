using System.Globalization;
using GalMud.Server.Accounts;
using GalMud.Server.World;

namespace GalMud.Server.Protocol;

/// <summary>
/// State and command handling for one client connection. Takes one text command, returns one
/// JSON-serializable reply. Replies are data only; presentation is the client's job.
/// Not thread-safe: the endpoint feeds commands one at a time.
/// </summary>
public sealed class GameSession
{
    /// <summary>How many Channel 1 objects WHERE reports, nearest first.</summary>
    private const int WhereNearestCount = 5;

    private readonly AccountStore _accounts;
    private readonly WorldStore _world;
    private long? _shipId;

    /// <summary>Session-scoped short references ("TARGET 1"), assigned on first appearance and never reused.</summary>
    private readonly Dictionary<string, int> _indexes = new();

    /// <summary>
    /// Opaque session-scoped references for scan contacts, keyed by the server's ship ID. A contact keeps
    /// its reference across scans (the crew is tracking it), but the reference never reveals the ship's ID.
    /// </summary>
    private readonly Dictionary<long, string> _contactIds = new();

    public GameSession(AccountStore accounts, WorldStore world)
    {
        _accounts = accounts;
        _world = world;
    }

    /// <summary>Executes one command line and returns its reply.</summary>
    public async Task<object> HandleAsync(string line, CancellationToken ct)
    {
        var args = CommandLine.Tokenize(line);
        if (args.Count == 0) return Reply.Error("", "invalid_arguments", "Empty command.");
        var verb = args[0].ToUpperInvariant();
        var cmd = verb.ToLowerInvariant();

        return verb switch
        {
            "REGISTER" => await RegisterAsync(cmd, args, ct),
            "LOGON" => await LogonAsync(cmd, args, ct),
            "WHERE" => _shipId is { } s1 ? await WhereAsync(cmd, s1, ct) : Reply.NotLoggedOn(cmd),
            "LIST" => _shipId is { } s2 ? await ListAsync(cmd, s2, args, ct) : Reply.NotLoggedOn(cmd),
            "SCAN" => _shipId is { } s3 ? await ScanAsync(cmd, s3, args, ct) : Reply.NotLoggedOn(cmd),
            _ => Reply.Error(cmd, "unknown_command", $"Unknown command '{args[0]}'."),
        };
    }

    // REGISTER <name> <password>
    private async Task<object> RegisterAsync(string cmd, IReadOnlyList<string> args, CancellationToken ct)
    {
        if (args.Count != 3 || !AccountStore.IsValidName(args[1]) || !AccountStore.IsValidPassword(args[2]))
            return Reply.Error(cmd, "invalid_arguments",
                "Usage: REGISTER <name> <password>. Name: 3-24 letters, digits, _ or -. Password: 8-128 characters.");

        return await _accounts.RegisterAsync(args[1], args[2], ct) == RegisterResult.Created
            ? new { cmd, ok = true, account = new { name = args[1] } }
            : Reply.Error(cmd, "name_taken", "That name is already registered.");
    }

    // LOGON <name> <password> [SHIP <id>]
    private async Task<object> LogonAsync(string cmd, IReadOnlyList<string> args, CancellationToken ct)
    {
        long? requested = null;
        var valid = args.Count == 3;
        if (args.Count == 5 && args[3].Equals("SHIP", StringComparison.OrdinalIgnoreCase)
            && long.TryParse(args[4], NumberStyles.None, CultureInfo.InvariantCulture, out var id))
        {
            requested = id;
            valid = true;
        }
        if (!valid) return Reply.Error(cmd, "invalid_arguments", "Usage: LOGON <name> <password> [SHIP <id>].");

        var result = await _accounts.LogonAsync(args[1], args[2], requested, ct);
        switch (result.Status)
        {
            case LogonStatus.Failed:
                return Reply.Error(cmd, "logon_failed", "Unknown account or wrong password.");
            case LogonStatus.ShipNotAvailable:
                return Reply.Error(cmd, "ship_not_available", "That ship is not available to this account.");
        }

        _shipId = result.ShipId;
        _indexes.Clear();
        _contactIds.Clear();
        var fix = await _world.GetFixAsync(result.ShipId, ct)
            ?? throw new InvalidOperationException($"Account's ship {result.ShipId} does not exist.");
        return new { cmd, ok = true, ship = Reply.Ship(fix) };
    }

    private async Task<object> WhereAsync(string cmd, long shipId, CancellationToken ct)
    {
        var fix = await _world.GetFixAsync(shipId, ct)
            ?? throw new InvalidOperationException($"Session ship {shipId} does not exist.");
        var nearest = Describe(fix, await _world.GetChannel1Async(fix.SystemId, fix.Id, ct)).Take(WhereNearestCount);
        return new
        {
            cmd,
            ok = true,
            ship = Reply.Ship(fix),
            fix = new
            {
                source = "own",
                system = new { id = fix.SystemId, name = fix.SystemName },
                frame = "star",
                km = fix.PositionKm.ToArray(),
                velocityKmS = fix.VelocityKmS.ToArray(),
                state = fix.State,
            },
            objects = nearest.ToArray(),
        };
    }

    // LIST [CHANNEL <n>]
    private async Task<object> ListAsync(string cmd, long shipId, IReadOnlyList<string> args, CancellationToken ct)
    {
        var channel = 1;
        if (args.Count != 1)
        {
            if (args.Count != 3 || !args[1].Equals("CHANNEL", StringComparison.OrdinalIgnoreCase)
                || !int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out channel))
                return Reply.Error(cmd, "invalid_arguments", "Usage: LIST [CHANNEL <n>].");
        }

        switch (channel)
        {
            case 0:
                // Channel 0 (Collision Detection) is readable only by the Collision Avoidance System (CX-017).
                return Reply.Error(cmd, "channel_restricted", "Channel 0 is readable only by the Collision Avoidance System.");
            case 1:
                break;
            default:
                return Reply.Error(cmd, "unknown_channel", $"Channel {channel} does not exist.");
        }

        var fix = await _world.GetFixAsync(shipId, ct)
            ?? throw new InvalidOperationException($"Session ship {shipId} does not exist.");
        var objects = Describe(fix, await _world.GetChannel1Async(fix.SystemId, fix.Id, ct)).ToArray();
        return new { cmd, ok = true, channel, objects };
    }

    // SCAN [PASSIVE]
    private async Task<object> ScanAsync(string cmd, long shipId, IReadOnlyList<string> args, CancellationToken ct)
    {
        if (args.Count > 2 || (args.Count == 2 && !args[1].Equals("PASSIVE", StringComparison.OrdinalIgnoreCase)))
            return Reply.Error(cmd, "invalid_arguments", "Usage: SCAN [PASSIVE].");

        var fix = await _world.GetFixAsync(shipId, ct)
            ?? throw new InvalidOperationException($"Session ship {shipId} does not exist.");
        var found = await _world.GetPassiveContactsAsync(fix.SystemId, fix.Id, fix.PositionKm, Sensors.PassiveRangeKm, ct);

        // A passive contact carries presence and geometry only: no name, kind, hull or ship ID.
        // References are assigned after sorting, so new contacts are numbered nearest first.
        var contacts = found
            .Select(c => (c.ShipId, rel: Relative.From(fix.PositionKm, c.PositionKm)))
            .OrderBy(x => x.rel.RangeKm)
            .ThenBy(x => x.ShipId)
            .Select(x => (id: ContactIdOf(x.ShipId), x.rel))
            .Select(x => new
            {
                index = IndexOf(x.id),
                id = x.id,
                source = "scan:passive",
                rangeKm = x.rel.RangeKm,
                bearing = x.rel.Bearing,
                pitch = x.rel.Pitch,
            })
            .ToArray();
        return new { cmd, ok = true, mode = "passive", maxRangeKm = Sensors.PassiveRangeKm, contacts };
    }

    private string ContactIdOf(long shipId)
    {
        if (!_contactIds.TryGetValue(shipId, out var id))
        {
            id = "contact:" + (_contactIds.Count + 1).ToString(CultureInfo.InvariantCulture);
            _contactIds[shipId] = id;
        }
        return id;
    }

    /// <summary>Orders objects nearest-first, gives each its session index, and adds range, bearing and pitch.</summary>
    private IEnumerable<object> Describe(ShipFix observer, IReadOnlyList<Channel1Object> objects) =>
        objects
            .Select(o => (o, rel: Relative.From(observer.PositionKm, o.PositionKm)))
            .OrderBy(x => x.rel.RangeKm)
            .ThenBy(x => x.o.Id, StringComparer.Ordinal)
            .Select(x => (object)new
            {
                index = IndexOf(x.o.Id),
                id = x.o.Id,
                source = "ch1",
                kind = x.o.Kind,
                name = x.o.Name,
                rangeKm = x.rel.RangeKm,
                bearing = x.rel.Bearing,
                pitch = x.rel.Pitch,
            });

    private int IndexOf(string id)
    {
        if (!_indexes.TryGetValue(id, out var index))
        {
            index = _indexes.Count + 1;
            _indexes[id] = index;
        }
        return index;
    }
}

/// <summary>Shared reply shapes.</summary>
internal static class Reply
{
    public static object Error(string cmd, string code, string message) =>
        new { cmd, ok = false, error = new { code, message } };

    public static object NotLoggedOn(string cmd) => Error(cmd, "not_logged_on", "Log on first: LOGON <name> <password>.");

    public static object Ship(ShipFix fix) => new { id = fix.Id, name = fix.Name, hull = fix.Hull };
}
