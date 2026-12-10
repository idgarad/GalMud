using System.Globalization;
using GalMud.Server.Accounts;
using GalMud.Server.Simulation;
using GalMud.Server.World;

namespace GalMud.Server.Protocol;

/// <summary>
/// State and command handling for one client connection. Takes one text command, returns one
/// JSON-serializable reply. Replies are data only; presentation is the client's job.
/// Commands arrive one at a time from the endpoint; feed pushes are built between them (ADR 005). While logged on, the session counts as the
/// player's presence in the ship's system (ADR 004); <see cref="CloseAsync"/> ends it.
/// </summary>
public sealed class GameSession
{
    /// <summary>How many Channel 1 objects WHERE reports, nearest first.</summary>
    private const int WhereNearestCount = 5;

    private readonly AccountStore _accounts;
    private readonly WorldStore _world;
    private readonly BookmarkStore _bookmarks;
    private readonly SimulationHost _sim;
    private readonly OrderPipeline _orders;
    private long? _shipId;
    private long _accountId;
    /// <summary>The system this session is attached to, keeping it active.</summary>
    private long? _systemId;

    /// <summary>Session-scoped short references ("TARGET 1"), assigned on first appearance and never reused.</summary>
    private readonly Dictionary<string, int> _indexes = new();

    /// <summary>
    /// Opaque session-scoped references for scan contacts, keyed by the server's ship ID. A contact keeps
    /// its reference across scans (the crew is tracking it), but the reference never reveals the ship's ID.
    /// </summary>
    private readonly Dictionary<long, string> _contactIds = new();

    public GameSession(AccountStore accounts, WorldStore world, BookmarkStore bookmarks, SimulationHost sim, OrderPipeline orders)
    {
        _accounts = accounts;
        _world = world;
        _bookmarks = bookmarks;
        _sim = sim;
        _orders = orders;
    }

    /// <summary>Ends the session's presence; the last connection out freezes the system.</summary>
    public async Task CloseAsync()
    {
        if (_systemId is { } systemId)
        {
            _systemId = null;
            await _sim.DetachAsync(systemId);
        }
    }

    /// <summary>Executes one command line and returns its reply.</summary>
    public async Task<object> HandleAsync(string line, CancellationToken ct)
    {
        await _sync.WaitAsync(ct);
        try
        {
            return await HandleCoreAsync(line, ct);
        }
        finally
        {
            _sync.Release();
        }
    }

    // Commands and feed pushes share the session's indexes, so they take turns.
    private readonly SemaphoreSlim _sync = new(1, 1);

    private async Task<object> HandleCoreAsync(string line, CancellationToken ct)
    {
        var args = CommandLine.Tokenize(line);
        if (args.Count == 0) return Reply.Error("", "invalid_arguments", "Empty command.");
        var verb = args[0].ToUpperInvariant();
        var cmd = verb.ToLowerInvariant();
        if (!Verbs.Contains(verb)) return Reply.Error(cmd, "unknown_command", $"Unknown command '{args[0]}'. Try MAN.");

        return verb switch
        {
            "MAN" => Man(cmd, args),
            "REGISTER" => await RegisterAsync(cmd, args, ct),
            "LOGON" => await LogonAsync(cmd, args, ct),
            "WHERE" => _shipId is { } s1 ? await WhereAsync(cmd, s1, ct) : Reply.NotLoggedOn(cmd),
            "LIST" => _shipId is { } s2 ? await ListAsync(cmd, s2, args, ct) : Reply.NotLoggedOn(cmd),
            "SCAN" => _shipId is { } s3 ? await ScanAsync(cmd, s3, args, ct) : Reply.NotLoggedOn(cmd),
            "ORBIT" or "APPROACH" or "KEEP" or "GOTO" or "HOLD" or "ALL" or "EMERGENCY" or "SPEED" or "WARPTO" or "ALIGN" =>
                _shipId is { } s4 ? await NavOrderAsync(verb, s4, args, ct) : Reply.NotLoggedOn(cmd),
            "ENGAGE" or "ACCEPT" or "CONFIRM" =>
                _shipId is { } s5 ? OrderReply(cmd, s5, _orders.Confirm(_accountId, s5)) : Reply.NotLoggedOn(cmd),
            "ALERT" => _shipId is { } s6 ? Alert(cmd, s6, args) : Reply.NotLoggedOn(cmd),
            "COURSE" => _shipId is { } s7 ? Course(cmd, s7) : Reply.NotLoggedOn(cmd),
            "SUBSCRIBE" or "UNSUBSCRIBE" => _shipId is not null ? Subscription(cmd, args, verb == "SUBSCRIBE") : Reply.NotLoggedOn(cmd),
            "BOOKMARK" => _shipId is { } s8 ? await BookmarkAsync(cmd, s8, args, ct) : Reply.NotLoggedOn(cmd),
            "BOOKMARKS" => _shipId is { } s9 ? await BookmarksAsync(cmd, s9, args, ct) : Reply.NotLoggedOn(cmd),
            "UNBOOKMARK" => _shipId is not null ? await UnbookmarkAsync(cmd, args, ct) : Reply.NotLoggedOn(cmd),
            _ => throw new InvalidOperationException($"Command word {verb} is listed in Verbs but not handled."),
        };
    }

    /// <summary>
    /// The first word of every command the server accepts. Only these reach the dispatcher, and every one has a
    /// manual page (a test holds the two in step).
    /// </summary>
    public static readonly IReadOnlySet<string> Verbs = new HashSet<string>(StringComparer.Ordinal)
    {
        "REGISTER", "LOGON", "WHERE", "LIST", "SCAN", "ORBIT", "APPROACH", "KEEP", "GOTO", "HOLD", "ALL",
        "EMERGENCY", "SPEED", "WARPTO", "ENGAGE", "ACCEPT", "CONFIRM", "ALERT", "COURSE", "SUBSCRIBE",
        "UNSUBSCRIBE", "MAN", "ALIGN", "BOOKMARK", "BOOKMARKS", "UNBOOKMARK",
    };

    // MAN [<topic>]: the in-game manual (INC-009). Works before LOGON.
    private static object Man(string cmd, IReadOnlyList<string> args)
    {
        if (args.Count == 1)
            return new { cmd, ok = true, topics = Manual.Pages.Select(p => new { name = p.Name, summary = p.Summary }) };
        var topic = string.Join(' ', args.Skip(1));
        var (page, candidates) = Manual.Find(topic);
        if (page is null)
            return Reply.Error(cmd, "unknown_topic", candidates.Count > 0
                ? $"'{topic}' could be: {string.Join(", ", candidates)}."
                : $"No manual page for '{topic}'. MAN lists them all.");
        return new
        {
            cmd, ok = true, name = page.Name, aliases = page.Aliases, summary = page.Summary, usage = page.Usage,
            seeAlso = page.SeeAlso, text = page.Text,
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

        var fix = await _world.GetFixAsync(result.ShipId, ct)
            ?? throw new InvalidOperationException($"Account's ship {result.ShipId} does not exist.");
        if (_systemId != fix.SystemId)
        {
            // Attach to the new system before leaving the old, so a re-logon never freezes what it returns to.
            await _sim.AttachAsync(fix.SystemId, ct);
            await CloseAsync();
            _systemId = fix.SystemId;
        }
        _shipId = result.ShipId;
        _accountId = result.AccountId;
        _indexes.Clear();
        _contactIds.Clear();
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

    // ------------------------------------------------------------------ navigation (INC-005)

    private const string OrderUsage =
        "Usage: ORBIT <target> ATDISTANCE <distance> [SPEED <m/s>] | ORBIT <target> ATSPEED <m/s> | APPROACH <target> [WITHIN <distance>] | " +
        "KEEP RANGE <target> <distance> | GOTO <target> [R <distance>] | GOTO B<deg> P<deg> R<distance> | GOTO <x> <y> <z> | HOLD | ALL STOP | " +
        "EMERGENCY STOP | SPEED <m/s> | MAX [OVERRIDE] | WARPTO <target> [AT <distance>] | WARPTO <x> <y> <z> | WARPTO B<deg> P<deg> R<distance> | " +
        "ALIGN TO <target> | ALIGN TO <x> <y> <z> | ALIGN TO B<deg> P<deg> R<distance>. Distances: 8m, 1.5km, 2au or MIN; a bare number is km. Speeds may be MAX.";

    /// <summary>Parses a navigation order and submits it to the order pipeline.</summary>
    private async Task<object> NavOrderAsync(string verb, long shipId, IReadOnlyList<string> args, CancellationToken ct)
    {
        var n = args.Count;
        bool Word(int i, string w) => i < n && args[i].Equals(w, StringComparison.OrdinalIgnoreCase);
        // MIN and MAX (INC-012). MIN distance is 0 (TryDistanceKm). MIN speed and MAX distance have no meaning yet.
        bool IsMax(int i) => Word(i, "MAX");
        bool IsMin(int i) => Word(i, "MIN");

        switch (verb)
        {
            case "ORBIT":
            {
                const string cmd = "orbit";
                // ATDISTANCE (or AT) gives the radius beyond the safe radius; ATSPEED sizes the orbit for a speed (INC-011).
                double? speed = null, radius = null, atSpeed = null;
                bool atSpeedMax = false, speedMax = false;
                if (n == 4 && Word(2, "ATSPEED") && IsMin(3)) return NoMinSpeed(cmd);
                if ((n is 4 or 6) && (Word(2, "ATDISTANCE") || Word(2, "AT")) && IsMax(3)) return NoMaxDistance(cmd);
                if (n == 6 && Word(4, "SPEED") && IsMin(5)) return NoMinSpeed(cmd);
                if (n == 4 && Word(2, "ATSPEED") && (IsMax(3) ? atSpeedMax = true : TryPositive(args[3], out var v) && (atSpeed = v) is not null))
                    atSpeed ??= 0; // ATSPEED MAX: resolved from the hull below
                else if ((n is 4 or 6) && (Word(2, "ATDISTANCE") || Word(2, "AT")) && TryDistanceKm(args[3], out var d)
                         && (n == 4 || (Word(4, "SPEED") && (IsMax(5) ? speedMax = true : TryPositive(args[5], out var s) && (speed = s) is not null))))
                    radius = d;
                if (radius is null && atSpeed is null)
                    return Reply.Error(cmd, "invalid_arguments",
                        "Usage: ORBIT <target> ATDISTANCE <distance> [SPEED <m/s>] | ORBIT <target> ATSPEED <m/s>. Distances: 8m, 1.5km, 2au; a bare number is km.");
                if (await ResolveTargetAsync(args[1], ct) is not { } target) return UnknownTarget(cmd);
                if (target.Kind == TargetKind.Point) return PointNotAllowed(cmd);
                var seed = Random.Shared.Next();
                return Submit(cmd, shipId, (sys, ship) => sys.PositionOf(target) is null ? null
                    : new ReplaceOrder(cmd, atSpeed is { } ms
                        ? NavEngine.OrbitAtSpeed(sys, ship, target, atSpeedMax ? ship.Hull.TopSpeedMs : ms, seed) with { SpeedMax = atSpeedMax }
                        : OrbitAtDistance(sys, ship, target, radius!.Value, seed, speed, speedMax)));
            }
            case "APPROACH":
            {
                const string cmd = "approach";
                double? within = null;
                if (n == 4 && Word(2, "WITHIN") && IsMax(3)) return NoMaxDistance(cmd);
                if (!(n is 2 or 4) || (n == 4 && (!Word(2, "WITHIN") || !TryDistanceKm(args[3], out var w) || (within = w) is null)))
                    return Reply.Error(cmd, "invalid_arguments", "Usage: APPROACH <target> [WITHIN <distance>]. Distances: 8m, 1.5km, 2au; a bare number is km.");
                if (await ResolveTargetAsync(args[1], ct) is not { } target) return UnknownTarget(cmd);
                if (target.Kind == TargetKind.Point) return PointNotAllowed(cmd);
                return Submit(cmd, shipId, (sys, ship) => sys.PositionOf(target) is null ? null
                    : new ReplaceOrder(cmd, new KeepRangeOrder(target,
                        NavEngine.FromSafeKm(sys, ship, target, within ?? NavEngine.DefaultClearanceKm), Approach: true) { GivenKm = within }));
            }
            case "KEEP":
            {
                const string cmd = "keep range";
                if (n == 4 && Word(1, "RANGE") && IsMax(3)) return NoMaxDistance(cmd);
                if (n != 4 || !Word(1, "RANGE") || !TryDistanceKm(args[3], out var range))
                    return Reply.Error(cmd, "invalid_arguments", "Usage: KEEP RANGE <target> <distance>. Distances: 8m, 1.5km, 2au; a bare number is km.");
                if (await ResolveTargetAsync(args[2], ct) is not { } target) return UnknownTarget(cmd);
                if (target.Kind == TargetKind.Point) return PointNotAllowed(cmd);
                return Submit(cmd, shipId, (sys, ship) => sys.PositionOf(target) is null ? null
                    : new ReplaceOrder(cmd, new KeepRangeOrder(target, NavEngine.FromSafeKm(sys, ship, target, range), Approach: false)
                        { GivenKm = range }));
            }
            case "GOTO":
                return await GotoAsync(shipId, args, ct);
            case "HOLD":
                return n == 1
                    ? Submit("hold", shipId, (_, _) => new ReplaceOrder("hold", new HoldOrder(null)))
                    : Reply.Error("hold", "invalid_arguments", "Usage: HOLD.");
            case "ALL":
                return n == 2 && Word(1, "STOP")
                    ? Submit("all stop", shipId, (_, _) => new ReplaceOrder("all stop", new StopOrder()))
                    : Reply.Error("all stop", "invalid_arguments", "Usage: ALL STOP.");
            case "EMERGENCY":
                return n == 2 && Word(1, "STOP")
                    ? Submit("emergency stop", shipId, (_, _) => new ReplaceOrder("emergency stop", new StopOrder { Emergency = true }))
                    : Reply.Error("emergency stop", "invalid_arguments", "Usage: EMERGENCY STOP.");
            case "WARPTO":
            {
                const string cmd = "warpto";
                const string usage = "Usage: WARPTO <target> [AT <distance>] | WARPTO <x> <y> <z> | WARPTO B<deg> P<deg> R<distance>. " +
                                     "Distances: 8m, 1.5km, 2au; a bare number is km.";
                // The arrival point is fixed now: on the line from the target toward the ship, or the point given (INC-014),
                // backed off and scattered (INC-017).
                static PendingAction? Warp(SystemState sys, ShipState ship, TargetRef target, double? at) =>
                    NavEngine.WarpPoint(sys, ship, target, at, Random.Shared.Next()) is { } point ? new ReplaceOrder(cmd, new WarpOrder(target, point, at)) : null;
                if (TryPointTarget(cmd, usage, args, 1, out var place, out var placeError))
                    return placeError ?? Submit(cmd, shipId, (sys, ship) => Warp(sys, ship, place(ship.PositionKm), null));
                double? at = null;
                if (n == 4 && Word(2, "AT") && IsMax(3)) return NoMaxDistance(cmd);
                if (!(n is 2 or 4) || (n == 4 && (!Word(2, "AT") || !TryDistanceKm(args[3], out var km) || (at = km) is null)))
                    return Reply.Error(cmd, "invalid_arguments", usage);
                if (await ResolveTargetAsync(args[1], ct) is not { } target) return UnknownTarget(cmd);
                return Submit(cmd, shipId, (sys, ship) => Warp(sys, ship, target, at));
            }
            case "ALIGN":
            {
                // ALIGN TO (INC-014): line up for a warp without spinning up.
                const string cmd = "align";
                const string usage = "Usage: ALIGN TO <target> | ALIGN TO <x> <y> <z> | ALIGN TO B<deg> P<deg> R<distance>.";
                if (n < 3 || !Word(1, "TO")) return Reply.Error(cmd, "invalid_arguments", usage);
                if (TryPointTarget(cmd, usage, args, 2, out var place, out var placeError))
                    return placeError ?? Submit(cmd, shipId, (_, ship) => new ReplaceOrder(cmd, new AlignOrder(place(ship.PositionKm))));
                if (n != 3) return Reply.Error(cmd, "invalid_arguments", usage);
                if (await ResolveTargetAsync(args[2], ct) is not { } target) return UnknownTarget(cmd);
                return Submit(cmd, shipId, (sys, _) => sys.PositionOf(target) is null ? null : new ReplaceOrder(cmd, new AlignOrder(target)));
            }
            case "SPEED":
            {
                if (n is 2 or 3 && IsMin(1)) return NoMinSpeed("speed");
                var max = n is 2 or 3 && IsMax(1);
                var speed = 0.0;
                if (!(n is 2 or 3) || !(max || TryPositive(args[1], out speed)) || (n == 3 && !Word(2, "OVERRIDE")))
                    return Reply.Error("speed", "invalid_arguments", "Usage: SPEED <m/s> | MAX [OVERRIDE].");
                var over = n == 3;
                // SPEED MAX is resolved against the active order (with no active order the pipeline refuses it).
                return Submit("speed", shipId, (_, ship) =>
                    new ChangeSpeed("speed", max ? NavEngine.MaxSpeedMs(ship, ship.Order, over) : speed, over) { Max = max });
            }
            default:
                return Reply.Error(verb.ToLowerInvariant(), "invalid_arguments", OrderUsage);
        }
    }

    // GOTO <target> [R <km>] | GOTO B<deg> P<deg> R<km> | GOTO <x> <y> <z>
    private async Task<object> GotoAsync(long shipId, IReadOnlyList<string> args, CancellationToken ct)
    {
        const string cmd = "goto";
        const string usage = "Usage: GOTO <target> [R <distance>] | GOTO B<deg> P<deg> R<distance> | GOTO <x> <y> <z> (grid, km). Distances: 8m, 1.5km, 2au; a bare number is km.";
        var n = args.Count;

        if (n == 4 && TryNumber(args[1], out var x) && TryNumber(args[2], out var y) && TryNumber(args[3], out var z))
        {
            var point = new Vec3(x, y, z);
            return Submit(cmd, shipId, (_, _) => new ReplaceOrder(cmd, new GotoOrder(point, "grid")));
        }

        if (n == 4 && TryBearing(cmd, usage, args, 1, out var offset, out var bearingError))
        {
            var label = string.Join(' ', args.Skip(1)).ToUpperInvariant();
            return bearingError ?? Submit(cmd, shipId, (_, ship) => new ReplaceOrder(cmd, new GotoOrder(ship.PositionKm + offset, label)));
        }

        double? standoff = null;
        if (n == 4 && args[2].Equals("R", StringComparison.OrdinalIgnoreCase) && args[3].Equals("MAX", StringComparison.OrdinalIgnoreCase))
            return NoMaxDistance(cmd);
        if (!(n is 2 or 4) || (n == 4 && (!args[2].Equals("R", StringComparison.OrdinalIgnoreCase)
                                          || !TryDistanceKm(args[3], out var sr) || (standoff = sr) is null)))
            return Reply.Error(cmd, "invalid_arguments", usage);
        if (await ResolveTargetAsync(args[1], ct) is not { } target) return UnknownTarget(cmd);
        return Submit(cmd, shipId, (sys, ship) =>
        {
            if (sys.PositionOf(target) is not { } at) return null;
            // On a bookmark (INC-014) the default is the point itself, and R is from the point.
            var range = standoff is { } given ? NavEngine.FromSafeKm(sys, ship, target, given) : NavEngine.DefaultStandoffKm(sys, ship, target);
            var point = at + (ship.PositionKm - at).Normalized(Vec3.UnitX) * range;
            return new ReplaceOrder(cmd, new GotoOrder(point, target.Label) { GivenKm = standoff, OffPoint = target.Kind == TargetKind.Point });
        });
    }

    private object Submit(string cmd, long shipId, Func<SystemState, ShipState, PendingAction?> build) =>
        OrderReply(cmd, shipId, _orders.Submit(_accountId, shipId, build));

    private object OrderReply(string cmd, long shipId, OrderOutcome outcome)
    {
        if (outcome.Status == "error")
            return outcome.ReadyInS is { } readyInS
                ? new { cmd, ok = false, error = new { code = outcome.ErrorCode!, message = outcome.Message!, readyInS } }
                : Reply.Error(cmd, outcome.ErrorCode!, outcome.Message!);
        // An engaged ALIGN TO is shown as the ship has it, with the line fixed when it took effect (INC-014).
        var order = outcome.Action is { } action
            ? _sim.WithShip<object?>(shipId, (_, ship) =>
                outcome.Status == "engaged" && action is ReplaceOrder { Order: AlignOrder } && ship.Order is AlignOrder engaged
                    ? DescribeOrder(ship, engaged)
                    : DescribeAction(ship, action), null)
            : null;
        return outcome.Status == "pending"
            ? new
            {
                cmd, ok = true, status = "pending", order, confirm = OrderPipeline.ConfirmVerbs,
                expiresInS = NavEngine.PendingLifetimeS, notes = outcome.Notes, messages = NavMessages(outcome.Notes),
            }
            : new { cmd, ok = true, status = "engaged", order, notes = outcome.Notes, messages = NavMessages(outcome.Notes) };
    }

    /// <summary>What the nav computer says about each note on an order, for players; notes stay as codes for scripts.</summary>
    private static IReadOnlyList<string> NavMessages(IReadOnlyList<string> notes) => notes.Select(n => n switch
    {
        "safe_radius_added" => "Adding safe radius of destination object to the distance to correct destination.",
        "dropout_margin" => "Dropping out 10 ship diameters short of the destination, scattered by up to one diameter, to stay clear of its safe space.",
        "orbit_radius_from_speed" => "Setting orbit radius for the requested speed.",
        "speed_max" => "Using the maximum speed for this order.",
        "speed_capped_at_top_speed" => "Speed capped at the hull's top speed. Add OVERRIDE to exceed it.",
        "speed_capped_at_override_limit" => "Speed capped at three times the hull's top speed.",
        "orbit_speed_limited_by_acceleration" => "Orbit speed limited to what the drive can turn at this radius.",
        _ => n,
    }).ToList();

    // ALERT [GREEN|YELLOW|RED]
    private object Alert(string cmd, long shipId, IReadOnlyList<string> args)
    {
        if (args.Count == 1)
        {
            var current = _sim.WithShip<string?>(shipId, (_, ship) => SimStore.AlertName(ship.Alert), null);
            return current is null ? Reply.Error(cmd, "ship_not_active", "The ship is not in an active system.")
                : new { cmd, ok = true, alert = current };
        }
        if (args.Count != 2 || args[1].ToLowerInvariant() is not ("green" or "yellow" or "red"))
            return Reply.Error(cmd, "invalid_arguments", "Usage: ALERT [GREEN|YELLOW|RED].");
        var alert = SimStore.ParseAlert(args[1].ToLowerInvariant());
        var outcome = _orders.SetAlert(_accountId, shipId, alert);
        return outcome.Status == "error"
            ? Reply.Error(cmd, outcome.ErrorCode!, outcome.Message!)
            : new { cmd, ok = true, alert = SimStore.AlertName(alert) };
    }

    // COURSE: the navigation report. Collision avoidance is reported as acting, never with its cause.
    private object Course(string cmd, long shipId) =>
        _sim.WithShip<object>(shipId, (sys, ship) =>
        {
            var reply = new Dictionary<string, object?> { ["cmd"] = cmd, ["ok"] = true };
            foreach (var (key, value) in CourseFields(sys, ship)) reply[key] = value;
            return reply;
        }, Reply.Error(cmd, "ship_not_active", "The ship is not in an active system."));

    /// <summary>The navigation report shared by COURSE and the NAV feed. Call under the simulation lock.</summary>
    private static IEnumerable<KeyValuePair<string, object?>> CourseFields(SystemState sys, ShipState ship) =>
        new Dictionary<string, object?>
        {
            ["alert"] = SimStore.AlertName(ship.Alert),
            ["order"] = ship.Order is null ? null : DescribeOrder(ship, ship.Order),
            ["pending"] = ship.Pending is not { } p ? null : new
            {
                verb = p.Verb,
                order = DescribeAction(ship, p),
                expiresInS = Math.Max(0, ship.PendingExpiresAt - sys.Time),
            },
            ["phase"] = ship.Phase,
            ["speedMs"] = ship.SpeedKmS * 1000,
            ["velocityKmS"] = ship.VelocityKmS.ToArray(),
            ["facing"] = ship.Facing.ToArray(),
            ["cas"] = new { engaged = ship.CasEngaged, warnings = ship.CasWarnings },
            ["flipAndBurn"] = ship.FlipAndBurn,
            ["hullStress"] = ship.HullStress,
            ["warp"] = ship.Order is WarpOrder { Progress: { Arrived: false } wp } w ? new
            {
                destination = w.Target.Label,
                phase = wp.InTransit ? "in_transit" : "aligning",
                spinupLeftS = wp.SpinupLeftS,
                aligned = wp.InTransit || Vec3.Dot(ship.Facing, (w.Point - ship.PositionKm).Normalized(ship.Facing)) >= Math.Cos(5 * Math.PI / 180),
                transitLeftS = wp.InTransit ? NavEngine.TransitTimeS((w.Point - wp.FromKm).Length, wp.EntrySpeedKmS, ship.Hull) - wp.ElapsedS : (double?)null,
            } : null,
            ["exCharges"] = new
            {
                ready = NavEngine.ReadyCharges(sys, ship),
                total = ship.ExReadyAt.Length,
                nextReadyInS = NavEngine.NextChargeInS(sys, ship),
            },
            // The orders that took effect, newest first (INC-021). The active one is the ship's order now.
            ["orders"] = Enumerable.Range(0, ship.History.Count).Select(i => ship.History[ship.History.Count - 1 - i]).Select(r => new
            {
                verb = r.Verb,
                order = DescribeOrder(ship, r.Order),
                agoS = sys.Time - r.AtS,
                active = ReferenceEquals(r.Order, ship.Order),
            }).ToList(),
        };

    // ------------------------------------------------------------------ feeds (INC-006, ADR 005)

    /// <summary>The feeds a connection can subscribe to.</summary>
    public static readonly IReadOnlyList<string> KnownFeeds = new[] { "nav", "grid", "ch1" };

    /// <summary>How often the CH1 feed is pushed (INC-015): Channel 1 is system-scale and changes slowly.</summary>
    public static readonly TimeSpan Ch1Interval = TimeSpan.FromSeconds(1);

    /// <summary>How often the GRID feed re-reads object identities from the database; positions are live.</summary>
    private static readonly TimeSpan GridRefresh = TimeSpan.FromSeconds(5);

    private readonly SortedSet<string> _feeds = new(StringComparer.Ordinal);
    private (DateTime At, long SystemId, IReadOnlyList<Channel1Object> Objects, IReadOnlyList<PassiveContact> Ships)? _grid;
    private (DateTime At, long SystemId, string SystemName, IReadOnlyList<Channel1Object> Objects)? _ch1;
    private DateTime _ch1PushedAt = DateTime.MinValue;

    // SUBSCRIBE <feed> | UNSUBSCRIBE <feed>
    private object Subscription(string cmd, IReadOnlyList<string> args, bool on)
    {
        if (args.Count != 2)
            return Reply.Error(cmd, "invalid_arguments", $"Usage: {cmd.ToUpperInvariant()} <feed>. Feeds: {string.Join(", ", KnownFeeds.Select(f => f.ToUpperInvariant()))}.");
        var feed = args[1].ToLowerInvariant();
        if (!KnownFeeds.Contains(feed)) return Reply.Error(cmd, "unknown_feed", $"There is no feed '{args[1]}'.");
        if (on) _feeds.Add(feed); else _feeds.Remove(feed);
        return new { cmd, ok = true, feed, feeds = _feeds.ToArray() };
    }

    /// <summary>
    /// Builds this connection's feed messages for one push, one per subscribed feed. Called by the endpoint's
    /// feed loop; serialised with command handling, because both use the session's indexes.
    /// </summary>
    public async Task<IReadOnlyList<object>> BuildPushesAsync(CancellationToken ct)
    {
        await _sync.WaitAsync(ct);
        try
        {
            if (_shipId is not { } shipId || _feeds.Count == 0) return Array.Empty<object>();
            var pushes = new List<object>();
            foreach (var feed in _feeds)
            {
                var push = feed switch
                {
                    "nav" => NavPush(shipId),
                    "grid" => await GridPushAsync(shipId, ct),
                    "ch1" => await Ch1PushAsync(shipId, ct),
                    _ => null,
                };
                if (push is not null) pushes.Add(push);
            }
            return pushes;
        }
        finally
        {
            _sync.Release();
        }
    }

    private object? NavPush(long shipId) =>
        _sim.WithShip<object?>(shipId, (sys, ship) =>
        {
            var push = new Dictionary<string, object?> { ["feed"] = "nav", ["time"] = sys.Time, ["km"] = ship.PositionKm.ToArray() };
            foreach (var (key, value) in CourseFields(sys, ship)) push[key] = value;
            return push;
        }, null);

    /// <summary>
    /// The local grid: Channel 1 objects and passive contacts, with live geometry relative to the ship.
    /// Identities are re-read every <see cref="GridRefresh"/>; positions come from the simulation each push.
    /// </summary>
    private async Task<object?> GridPushAsync(long shipId, CancellationToken ct)
    {
        if (_systemId is not { } systemId) return null;
        if (_grid is not { } grid || grid.SystemId != systemId || DateTime.UtcNow - grid.At > GridRefresh)
        {
            grid = (DateTime.UtcNow, systemId,
                await _world.GetChannel1Async(systemId, shipId, ct),
                await _world.GetShipsAsync(systemId, shipId, ct));
            _grid = grid;
        }

        if (_sim.Live(shipId) is not { } own) return null;
        var objects = new List<(double Range, object Entry)>();

        foreach (var o in grid.Objects)
        {
            var live = ShipIdOf(o.Id) is { } id ? _sim.Live(id) : null;
            var g = Geometry(own, live?.PositionKm ?? o.PositionKm, live?.VelocityKmS ?? Vec3.Zero);
            objects.Add((g.Range, new
            {
                index = IndexOf(o.Id), id = o.Id, source = "ch1", kind = o.Kind, name = o.Name,
                rangeKm = g.Range, bearing = g.Bearing, pitch = g.Pitch, relKm = g.Rel, closingMs = g.ClosingMs,
            }));
        }
        foreach (var c in grid.Ships)
        {
            var live = _sim.Live(c.ShipId);
            var g = Geometry(own, live?.PositionKm ?? c.PositionKm, live?.VelocityKmS ?? Vec3.Zero);
            if (g.Range > Sensors.PassiveRangeKm) continue;
            var id = ContactIdOf(c.ShipId);
            objects.Add((g.Range, new
            {
                index = IndexOf(id), id, source = "scan:passive",
                rangeKm = g.Range, bearing = g.Bearing, pitch = g.Pitch, relKm = g.Rel, closingMs = g.ClosingMs,
            }));
        }

        return new
        {
            feed = "grid",
            rangeKm = Sensors.PassiveRangeKm,
            objects = objects.OrderBy(x => x.Range).Select(x => x.Entry).ToArray(),
        };
    }

    /// <summary>
    /// Channel 1 for the ship's system (INC-015), at most once per <see cref="Ch1Interval"/>: every object with
    /// its star-centred position; bodies also give their parent and radius. Identities are re-read every
    /// <see cref="GridRefresh"/>; ship and beacon positions come from the simulation each push.
    /// </summary>
    private async Task<object?> Ch1PushAsync(long shipId, CancellationToken ct)
    {
        if (_systemId is not { } systemId) return null;
        var now = DateTime.UtcNow;
        if (now - _ch1PushedAt < Ch1Interval) return null;
        if (_ch1 is not { } ch1 || ch1.SystemId != systemId || now - ch1.At > GridRefresh)
        {
            if (await _world.GetFixAsync(shipId, ct) is not { } fix || fix.SystemId != systemId) return null;
            ch1 = (now, systemId, fix.SystemName, await _world.GetChannel1Async(systemId, shipId, ct));
            _ch1 = ch1;
        }
        _ch1PushedAt = now;

        return new
        {
            feed = "ch1",
            system = new { id = systemId, name = ch1.SystemName },
            objects = ch1.Objects.Select(o => new
            {
                index = IndexOf(o.Id), id = o.Id, kind = o.Kind, name = o.Name, parent = o.ParentId, radiusKm = o.RadiusKm,
                km = ((ShipIdOf(o.Id) is { } id ? _sim.Live(id)?.PositionKm : null) ?? o.PositionKm).ToArray(),
            }).ToArray(),
        };
    }

    private static (double Range, double Bearing, double Pitch, double[] Rel, double ClosingMs) Geometry(
        LiveShip own, Vec3 at, Vec3 velocity)
    {
        var rel = at - own.PositionKm;
        var r = Relative.From(own.PositionKm, at);
        var closing = r.RangeKm > 1e-12 ? -Vec3.Dot(velocity - own.VelocityKmS, rel / r.RangeKm) * 1000 : 0;
        return (r.RangeKm, r.Bearing, r.Pitch, rel.ToArray(), closing);
    }

    /// <summary>The ship behind a Channel 1 reference (<c>ship:N</c> or <c>beacon:N</c>), if any.</summary>
    private static long? ShipIdOf(string id)
    {
        var colon = id.IndexOf(':');
        return colon > 0 && id[..colon] is "ship" or "beacon"
               && long.TryParse(id[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
    }

    private static object DescribeAction(ShipState ship, PendingAction action) => action switch
    {
        ReplaceOrder r => DescribeOrder(ship, r.Order),
        ChangeSpeed c => new
        {
            type = "speed",
            speedMs = Math.Min(c.SpeedMs, ship.Hull.TopSpeedMs * (c.Override ? NavEngine.OverrideMaxFactor : 1)),
            @override = c.Override,
        },
        _ => new { type = action.Verb },
    };

    /// <summary>An order as reports show it: targets by the reference the player used, never by server ID.</summary>
    private static object DescribeOrder(ShipState ship, NavOrder order)
    {
        var speedMs = NavEngine.EffectiveSpeedKmS(ship, order) * 1000;
        return order switch
        {
            // Ranges as the player gave them (beyond the safe radius), and the distance between centres flown to.
            OrbitOrder o => new { type = o.Type, target = o.Target.Label, radiusKm = o.GivenKm ?? o.RadiusKm, centreKm = o.RadiusKm, speedMs, @override = o.Override },
            KeepRangeOrder k => new { type = k.Type, target = k.Target.Label, rangeKm = k.GivenKm ?? NavEngine.DefaultClearanceKm, centreKm = k.RangeKm, speedMs, @override = k.Override },
            GotoOrder g => new { type = g.Type, destination = g.Destination, rangeKm = g.GivenKm, km = g.Point.ToArray(), speedMs, @override = g.Override },
            HoldOrder h => new { type = h.Type, km = h.Anchor?.ToArray() },
            WarpOrder w => new { type = w.Type, target = w.Target.Label, km = w.Point.ToArray(), atKm = w.AtKm, speedMs, @override = w.Override },
            // The line's bearing and pitch once the order has taken effect; a point target's grid position.
            AlignOrder al => new
            {
                type = al.Type, target = al.Target.Label, km = al.Target.PointKm?.ToArray(),
                bearing = al.Direction is { } d ? Relative.From(Vec3.Zero, d).Bearing : (double?)null,
                pitch = al.Direction is { } d2 ? Relative.From(Vec3.Zero, d2).Pitch : (double?)null,
                speedMs, @override = al.Override,
            },
            _ => (object)new { type = order.Type },
        };
    }

    /// <summary>
    /// Resolves a target the player named: a session index from LIST, SCAN or BOOKMARKS, a reference the session
    /// has shown (such as <c>contact:2</c>), one of the account's bookmarks in this system (<c>bookmark:N</c>), or a
    /// name: on Channel 1 first, then among the account's bookmarks here (INC-014). Null if none matches exactly one.
    /// A bookmark is a <see cref="TargetKind.Point"/> target.
    /// </summary>
    private async Task<TargetRef?> ResolveTargetAsync(string token, CancellationToken ct)
    {
        string? id;
        var lower = token.ToLowerInvariant();
        if (int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var index))
            id = _indexes.FirstOrDefault(kv => kv.Value == index).Key;
        else if (lower.StartsWith(BookmarkPrefix, StringComparison.Ordinal))
            id = lower; // the account's own: no need to have been listed
        else if (token.Contains(':'))
            id = _indexes.ContainsKey(lower) ? lower : null;
        else
        {
            var matches = (await _world.GetChannel1Async(_systemId!.Value, _shipId!.Value, ct))
                .Where(o => string.Equals(o.Name, token, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 0)
                return await _bookmarks.FindAsync(_accountId, _systemId!.Value, token, ct) is { } named ? PointOf(named, token) : null;
            id = matches.Count == 1 ? matches[0].Id : null;
        }
        if (id is null) return null;

        var colon = id.IndexOf(':');
        var kind = id[..colon];
        if (!long.TryParse(id[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var number)) return null;
        return kind switch
        {
            "body" => new TargetRef(TargetKind.Body, number, token),
            "ship" or "beacon" => new TargetRef(TargetKind.Ship, number, token),
            "contact" => _contactIds.FirstOrDefault(kv => kv.Value == id) is { Value: not null } c
                ? new TargetRef(TargetKind.Ship, c.Key, token) : null,
            "bookmark" => await _bookmarks.GetAsync(_accountId, number, ct) is { } b && b.SystemId == _systemId ? PointOf(b, token) : null,
            _ => null,
        };
    }

    private const string BookmarkPrefix = "bookmark:";

    private static TargetRef PointOf(Bookmark b, string label) => new(TargetKind.Point, b.Id, label, b.PositionKm);

    private static object PointNotAllowed(string cmd) =>
        Reply.Error(cmd, "invalid_target", "A bookmark or a point can only be used with WARPTO, GOTO and ALIGN TO.");

    /// <summary>
    /// A point given as grid coordinates <c>&lt;x&gt; &lt;y&gt; &lt;z&gt;</c> (km) or <c>B&lt;deg&gt; P&lt;deg&gt; R&lt;distance&gt;</c>
    /// from the ship (INC-014): the three words of <paramref name="args"/> from <paramref name="start"/> to the end.
    /// False if they are neither. <paramref name="error"/> is set if they are a bearing that cannot be used.
    /// <paramref name="target"/> makes the target from the ship's position.
    /// </summary>
    private static bool TryPointTarget(string cmd, string usage, IReadOnlyList<string> args, int start,
        out Func<Vec3, TargetRef> target, out object? error)
    {
        target = _ => throw new InvalidOperationException("Not a point.");
        error = null;
        if (args.Count - start != 3) return false;
        var label = string.Join(' ', args.Skip(start)).ToUpperInvariant();
        if (TryNumber(args[start], out var x) && TryNumber(args[start + 1], out var y) && TryNumber(args[start + 2], out var z))
        {
            var grid = new Vec3(x, y, z);
            target = _ => new TargetRef(TargetKind.Point, 0, label, grid);
            return true;
        }
        if (!TryBearing(cmd, usage, args, start, out var offset, out error)) return false;
        target = from => new TargetRef(TargetKind.Point, 0, label, from + offset);
        return true;
    }

    /// <summary>
    /// <c>B&lt;deg&gt; P&lt;deg&gt; R&lt;distance&gt;</c> at <paramref name="start"/>: the offset from the ship. False if the words are not
    /// in that form; <paramref name="error"/> is set if they are, but the pitch or range cannot be used.
    /// </summary>
    private static bool TryBearing(string cmd, string usage, IReadOnlyList<string> args, int start, out Vec3 offsetKm, out object? error)
    {
        offsetKm = Vec3.Zero;
        error = null;
        if (args.Count < start + 3 || !TryPrefixed(args[start], 'B', out var b) || !TryPrefixed(args[start + 1], 'P', out var p)
            || args[start + 2].Length < 2 || char.ToUpperInvariant(args[start + 2][0]) != 'R')
            return false;
        var range = args[start + 2][1..];
        if (range.Equals("MAX", StringComparison.OrdinalIgnoreCase)) error = NoMaxDistance(cmd);
        else if (!TryDistanceKm(range, out var r) || p is < -90 or > 90) error = Reply.Error(cmd, "invalid_arguments", usage);
        else offsetKm = Vec3.FromBearingPitch(b, p) * r;
        return true;
    }

    // ------------------------------------------------------------------ bookmarks (INC-014)

    private const string BookmarkNameRule = "A bookmark name is 1 to 32 letters, digits, '-', '_' or '.', starting with a letter.";

    // BOOKMARK <name> [B<deg> P<deg> R<distance>]
    private async Task<object> BookmarkAsync(string cmd, long shipId, IReadOnlyList<string> args, CancellationToken ct)
    {
        const string usage = "Usage: BOOKMARK <name> [B<deg> P<deg> R<distance>]. Distances: 8m, 1.5km, 2au; a bare number is km.";
        if (args.Count is not (2 or 5)) return Reply.Error(cmd, "invalid_arguments", usage);
        var offset = Vec3.Zero;
        if (args.Count == 5)
        {
            if (!TryBearing(cmd, usage, args, 2, out offset, out var error)) return Reply.Error(cmd, "invalid_arguments", usage);
            if (error is not null) return error;
        }
        if (!BookmarkStore.ValidName(args[1])) return Reply.Error(cmd, "invalid_name", BookmarkNameRule);

        var fix = await _world.GetFixAsync(shipId, ct)
            ?? throw new InvalidOperationException($"Session ship {shipId} does not exist.");
        var (status, bookmark) = await _bookmarks.AddAsync(_accountId, fix.SystemId, args[1], fix.PositionKm + offset, ct);
        return status switch
        {
            AddBookmarkStatus.NameTaken => Reply.Error(cmd, "bookmark_exists", $"You already have a bookmark called '{args[1]}' in this system."),
            AddBookmarkStatus.LimitReached => Reply.Error(cmd, "bookmark_limit",
                $"You have {BookmarkStore.MaxPerAccount} bookmarks, the most allowed. Delete one with UNBOOKMARK."),
            _ => new { cmd, ok = true, bookmark = DescribeBookmark(fix, bookmark!) },
        };
    }

    // BOOKMARKS: the account's bookmarks in this system, nearest first.
    private async Task<object> BookmarksAsync(string cmd, long shipId, IReadOnlyList<string> args, CancellationToken ct)
    {
        if (args.Count != 1) return Reply.Error(cmd, "invalid_arguments", "Usage: BOOKMARKS.");
        var fix = await _world.GetFixAsync(shipId, ct)
            ?? throw new InvalidOperationException($"Session ship {shipId} does not exist.");
        var bookmarks = (await _bookmarks.ListAsync(_accountId, fix.SystemId, ct))
            .OrderBy(b => (b.PositionKm - fix.PositionKm).Length)
            .ThenBy(b => b.Id)
            .Select(b => DescribeBookmark(fix, b))
            .ToArray();
        return new { cmd, ok = true, bookmarks };
    }

    // UNBOOKMARK <bookmark>: by index, id or name.
    private async Task<object> UnbookmarkAsync(string cmd, IReadOnlyList<string> args, CancellationToken ct)
    {
        if (args.Count != 2) return Reply.Error(cmd, "invalid_arguments", "Usage: UNBOOKMARK <bookmark>.");
        var token = args[1].ToLowerInvariant();
        if (int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var index))
            token = _indexes.FirstOrDefault(kv => kv.Value == index).Key ?? "";
        Bookmark? bookmark = null;
        if (token.StartsWith(BookmarkPrefix, StringComparison.Ordinal))
        {
            if (long.TryParse(token[BookmarkPrefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                bookmark = await _bookmarks.GetAsync(_accountId, id, ct);
        }
        else if (BookmarkStore.ValidName(args[1]))
            bookmark = await _bookmarks.FindAsync(_accountId, _systemId!.Value, args[1], ct);
        if (bookmark is null || !await _bookmarks.DeleteAsync(_accountId, bookmark.Id, ct))
            return Reply.Error(cmd, "unknown_bookmark", "No such bookmark.");
        return new { cmd, ok = true, id = bookmark.Ref, name = bookmark.Name };
    }

    private object DescribeBookmark(ShipFix observer, Bookmark b)
    {
        var rel = Relative.From(observer.PositionKm, b.PositionKm);
        return new
        {
            index = IndexOf(b.Ref), id = b.Ref, name = b.Name, km = b.PositionKm.ToArray(),
            rangeKm = rel.RangeKm, bearing = rel.Bearing, pitch = rel.Pitch,
        };
    }

    private static object UnknownTarget(string cmd) => Reply.Error(cmd, "unknown_target", "No such target.");

    // INC-012: words reserved for limits that do not exist yet (a minimum orbit speed under gravity, a lock or weapon range).
    private static object NoMinSpeed(string cmd) => Reply.Error(cmd, "no_limit", "There is no minimum speed for this order yet.");
    private static object NoMaxDistance(string cmd) => Reply.Error(cmd, "no_limit", "There is no maximum distance for this order yet.");

    /// <summary>ORBIT ATDISTANCE: <paramref name="givenKm"/> beyond the safe radius, at a speed, MAX, or the default.</summary>
    private static OrbitOrder OrbitAtDistance(SystemState sys, ShipState ship, TargetRef target, double givenKm, int seed, double? speedMs, bool speedMax)
    {
        var order = new OrbitOrder(target, NavEngine.FromSafeKm(sys, ship, target, givenKm), seed) { SpeedMs = speedMs, GivenKm = givenKm };
        return speedMax ? order with { SpeedMs = NavEngine.MaxSpeedMs(ship, order, overrideLimit: false), SpeedMax = true } : order;
    }

    private static bool TryNumber(string s, out double value) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    private static bool TryPositive(string s, out double value) => TryNumber(s, out value) && value > 0;

    /// <summary>
    /// A distance with an optional unit, in km (INC-010): <c>8m</c>, <c>1.5km</c>, <c>2au</c>; a bare number is km.
    /// Zero (right at the safe radius, INC-011) or more, and finite. MIN is 0 (INC-012).
    /// </summary>
    public static bool TryDistanceKm(string s, out double km)
    {
        km = 0;
        var lower = s.Trim().ToLowerInvariant();
        if (lower == "min") return true; // MIN (INC-012): right at the safe radius
        var (number, scale) = lower.EndsWith("km", StringComparison.Ordinal) ? (lower[..^2], 1.0)
            : lower.EndsWith("au", StringComparison.Ordinal) ? (lower[..^2], AuKm)
            : lower.EndsWith('m') ? (lower[..^1], 0.001)
            : (lower, 1.0);
        if (number.Length == 0 || !char.IsAsciiDigit(number[^1]) || !TryNumber(number, out var value) || value < 0) return false;
        km = value * scale;
        return double.IsFinite(km);
    }

    private const double AuKm = 149_597_870.7;

    private static bool TryPrefixed(string s, char prefix, out double value)
    {
        value = 0;
        return s.Length > 1 && char.ToUpperInvariant(s[0]) == prefix && TryNumber(s[1..], out value);
    }

    // ------------------------------------------------------------------ helpers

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
