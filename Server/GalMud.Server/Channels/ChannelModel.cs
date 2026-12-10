namespace GalMud.Server.Channels;

/// <summary>
/// One entry on a channel (ADR 006). Every subscriber receives exactly this; per-connection presentation, such as
/// LIST indexes, never goes in. <see cref="Type"/> names the entry's specification; <see cref="Data"/> holds its
/// fields, which a reader takes as it needs and ignores otherwise.
/// </summary>
public sealed record ChannelEntry(string Channel, string Owner, long Seq, DateTimeOffset Utc, double TtlS, string Type, string Source, object Data)
{
    public DateTimeOffset Expires => Utc.AddSeconds(TtlS);

    /// <summary>The entry as sent: the envelope fields, then <c>data</c>.</summary>
    public object ToMessage() => new Dictionary<string, object?>
    {
        ["channel"] = Channel,
        ["owner"] = Owner,
        ["seq"] = Seq,
        ["utc"] = Utc.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        ["ttlS"] = TtlS,
        ["type"] = Type,
        ["source"] = Source,
        ["data"] = Data,
    };
}

/// <summary>Who a channel belongs to (ADR 006): today a ship or a system; later devices, fleets and players.</summary>
public enum OwnerKind { Ship, System }

/// <summary>
/// A kind of channel (ADR 006): its name and stock aliases, who owns each instance, the type of its entries, how
/// they are produced (a method called every <see cref="Interval"/>, or events when null), how long each entry is
/// kept in memory, and how often entries go to the archive (every entry when zero).
/// </summary>
public sealed record ChannelSpec(
    string Name,
    IReadOnlyList<string> Aliases,
    OwnerKind Owner,
    string Type,
    TimeSpan? Interval,
    double TtlS,
    TimeSpan ArchiveEvery,
    bool ServerOnly = false,
    string Summary = "")
{
    public bool Answers(string name) =>
        string.Equals(Name, name, StringComparison.OrdinalIgnoreCase) || Aliases.Any(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// The stock channels (ADR 006). Rates, TTLs and archive sampling are JUDGMENT: smooth enough for the views, short
/// enough in memory for late subscribers, and archived often enough to reconstruct events.
/// </summary>
public static class StockChannels
{
    /// <summary>The ship's navigation report: the COURSE method five times a second, with the ship's own fix.</summary>
    public static readonly ChannelSpec Nav = new("nav", Array.Empty<string>(), OwnerKind.Ship, "nav.course",
        TimeSpan.FromMilliseconds(200), 10, TimeSpan.FromSeconds(1), Summary: "The ship's own fix and the COURSE report.");

    /// <summary>The local grid around the ship: Channel 1 objects and passive contacts, with live geometry.</summary>
    public static readonly ChannelSpec Grid = new("grid", Array.Empty<string>(), OwnerKind.Ship, "grid.local",
        TimeSpan.FromMilliseconds(200), 10, TimeSpan.FromSeconds(5), Summary: "Objects and contacts near the ship, relative to it.");

    /// <summary>Channel 1 as this ship receives it: every object in the system in star-centred km.</summary>
    public static readonly ChannelSpec Ch1 = new("ch1", new[] { "1", "channel1" }, OwnerKind.Ship, "ch1.system",
        TimeSpan.FromSeconds(1), 30, TimeSpan.FromSeconds(10), Summary: "Channel 1: the system's objects, star-centred.");

    /// <summary>
    /// Server-only truth: every ship's position and velocity in an active system (Channel 0). Never subscribed or
    /// granted; player channels are derived from what a ship could know.
    /// </summary>
    public static readonly ChannelSpec Positions = new("positions", new[] { "0", "channel0" }, OwnerKind.System, "positions.truth",
        TimeSpan.FromSeconds(1), 60, TimeSpan.FromSeconds(1), ServerOnly: true, Summary: "Every ship's true position (server only).");

    public static readonly IReadOnlyList<ChannelSpec> All = new[] { Nav, Grid, Ch1, Positions };

    public static ChannelSpec? Find(string name) => All.FirstOrDefault(c => c.Answers(name));
}
