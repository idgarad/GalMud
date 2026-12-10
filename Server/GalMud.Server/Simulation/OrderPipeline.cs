namespace GalMud.Server.Simulation;

/// <summary>What an XO legality rule sees. Read it only: rules run under the simulation lock and must not block.</summary>
public sealed record OrderContext(long AccountId, SystemState System, ShipState Ship, PendingAction Action);

/// <summary>
/// An XO legality rule (product.md, Piloting): the diegetic check that keeps orders inside the server's rules,
/// such as where PvP is allowed. Home systems have none yet; rules are registered in DI.
/// </summary>
public interface IOrderRule
{
    /// <summary>The reason the XO refuses the order, or null to let it through.</summary>
    string? Refusal(OrderContext context);
}

/// <summary>The outcome of an order or a confirmation. <see cref="Status"/> is "pending", "engaged" or "error".</summary>
public sealed record OrderOutcome(string Status, PendingAction? Action, IReadOnlyList<string> Notes,
    string? ErrorCode = null, string? Message = null, double? ReadyInS = null)
{
    public static OrderOutcome Error(string code, string message, double? readyInS = null) =>
        new("error", null, Array.Empty<string>(), code, message, readyInS);
}

/// <summary>
/// The order pipeline (architecture.md): grants, XO legality, alert gate, plan, then execution by the engine.
/// </summary>
public sealed class OrderPipeline
{
    public static readonly string[] ConfirmVerbs = { "ENGAGE", "ACCEPT", "CONFIRM" };

    private readonly SimulationHost _host;
    private readonly IReadOnlyList<IOrderRule> _rules;

    public OrderPipeline(SimulationHost host, IEnumerable<IOrderRule> rules)
    {
        _host = host;
        _rules = rules.ToList();
    }

    /// <summary>
    /// Submits an order. <paramref name="build"/> turns the parsed command into an action against the live
    /// system, or returns null if its target is not there.
    /// </summary>
    public OrderOutcome Submit(long accountId, long shipId, Func<SystemState, ShipState, PendingAction?> build) =>
        _host.WithShip(shipId, (sys, ship) =>
        {
            if (!Granted(accountId, ship)) return NotPermitted;
            if (ship.InTransit) return InTransit;
            var action = build(sys, ship);
            if (action is null) return OrderOutcome.Error("unknown_target", "No such target in this system.");
            if (action is ChangeSpeed && ship.Order is null or StopOrder)
                return OrderOutcome.Error("no_active_order", "There is no active order to change the speed of.");

            if (Check(accountId, sys, ship, action) is { } refused) return refused;

            var plan = NavEngine.Plan(sys, ship, action);
            if (!plan.Valid) return Refused(plan);

            // An emergency stop cannot wait for ENGAGE: it takes effect at any alert.
            var emergency = action is ReplaceOrder { Order: StopOrder { Emergency: true } };
            if (ship.Alert == Alert.Green && !emergency)
            {
                // A new order replaces any order still waiting.
                ship.Pending = action;
                ship.PendingExpiresAt = sys.Time + NavEngine.PendingLifetimeS;
                return new OrderOutcome("pending", action, plan.Notes);
            }
            NavEngine.Engage(sys, ship, action);
            return new OrderOutcome("engaged", action, plan.Notes);
        }, NotActive);

    /// <summary>ENGAGE / ACCEPT / CONFIRM: carries out the pending order, checked again against the system as it is now.</summary>
    public OrderOutcome Confirm(long accountId, long shipId) =>
        _host.WithShip(shipId, (sys, ship) =>
        {
            if (!Granted(accountId, ship)) return NotPermitted;
            if (ship.Pending is not { } action) return OrderOutcome.Error("no_pending_order", "No order is waiting for confirmation.");
            if (ship.InTransit) return InTransit;
            ship.Pending = null;
            ship.Dirty = true;

            if (Check(accountId, sys, ship, action) is { } refused) return refused;
            var plan = NavEngine.Plan(sys, ship, action);
            if (!plan.Valid) return Refused(plan);
            NavEngine.Engage(sys, ship, action);
            return new OrderOutcome("engaged", action, plan.Notes);
        }, NotActive);

    /// <summary>Sets the alert status. Not a navigation order, so it needs no confirmation.</summary>
    public OrderOutcome SetAlert(long accountId, long shipId, Alert alert) =>
        _host.WithShip(shipId, (_, ship) =>
        {
            if (!Granted(accountId, ship)) return NotPermitted;
            ship.Alert = alert;
            ship.AlertBeforeAuto = null; // the pilot's choice outlasts any automatic alert (INC-022)
            ship.Dirty = true;
            return new OrderOutcome("engaged", null, Array.Empty<string>());
        }, NotActive);

    // Grants: only the owner may command the ship, for now.
    private static bool Granted(long accountId, ShipState ship) => ship.AccountId == accountId;

    private OrderOutcome? Check(long accountId, SystemState sys, ShipState ship, PendingAction action)
    {
        var context = new OrderContext(accountId, sys, ship, action);
        foreach (var rule in _rules)
        {
            if (rule.Refusal(context) is { } reason)
                return OrderOutcome.Error("order_refused", $"The XO refuses the order: {reason}");
        }
        return null;
    }

    private static readonly OrderOutcome NotPermitted =
        OrderOutcome.Error("not_permitted", "You do not command this ship.");

    private static OrderOutcome Refused(PlanResult plan) =>
        plan.Code is null ? InvalidDestination : OrderOutcome.Error(plan.Code, plan.Message ?? plan.Code, plan.ReadyInS);

    // A ship in H-Space cannot change course until it drops out.
    private static readonly OrderOutcome InTransit =
        OrderOutcome.Error("in_transit", "The ship is in H-Space and cannot change course until it drops out.");

    // No cause is given: the crew does not say what makes the destination invalid.
    private static readonly OrderOutcome InvalidDestination =
        OrderOutcome.Error("invalid_destination", "Not a valid navigation destination.");

    private static readonly OrderOutcome NotActive =
        OrderOutcome.Error("ship_not_active", "The ship is not in an active system.");
}
