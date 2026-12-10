using System.Collections.Concurrent;
using System.Globalization;

namespace GalMud.Server.Channels;

/// <summary>
/// One channel of one owner (ADR 006): its entries still within their time to live, newest last, and how many
/// connections are subscribed. Thread-safe.
/// </summary>
public sealed class ChannelInstance
{
    private readonly object _lock = new();
    private readonly List<ChannelEntry> _entries = new();
    private long _seq;
    private int _subscribers;

    public ChannelInstance(ChannelSpec spec, string owner)
    {
        Spec = spec;
        Owner = owner;
    }

    public ChannelSpec Spec { get; }
    public string Owner { get; }
    public int Subscribers { get { lock (_lock) return _subscribers; } }
    /// <summary>When the source method last produced an entry; for the pump's rate.</summary>
    internal DateTimeOffset LastProduced { get; set; } = DateTimeOffset.MinValue;
    internal DateTimeOffset LastArchived { get; set; } = DateTimeOffset.MinValue;

    /// <summary>The sequence number of the newest entry, or 0 before the first.</summary>
    public long LastSeq { get { lock (_lock) return _seq; } }

    internal void AddSubscriber() { lock (_lock) _subscribers++; }
    internal void RemoveSubscriber() { lock (_lock) _subscribers = Math.Max(0, _subscribers - 1); }

    internal ChannelEntry Append(DateTimeOffset utc, string source, object data)
    {
        lock (_lock)
        {
            var entry = new ChannelEntry(Spec.Name, Owner, ++_seq, utc, Spec.TtlS, Spec.Type, source, data);
            _entries.Add(entry);
            Prune(utc);
            return entry;
        }
    }

    /// <summary>The entries after <paramref name="afterSeq"/> that are still alive at <paramref name="now"/>, oldest first.</summary>
    public IReadOnlyList<ChannelEntry> Since(long afterSeq, DateTimeOffset now)
    {
        lock (_lock)
        {
            Prune(now);
            return _entries.Where(e => e.Seq > afterSeq).ToList();
        }
    }

    /// <summary>How many entries are held in memory now.</summary>
    public int Held(DateTimeOffset now)
    {
        lock (_lock)
        {
            Prune(now);
            return _entries.Count;
        }
    }

    // Entries leave memory when their time to live runs out (the archive keeps its own copy).
    private void Prune(DateTimeOffset now)
    {
        var dead = 0;
        while (dead < _entries.Count && _entries[dead].Expires <= now) dead++;
        if (dead > 0) _entries.RemoveRange(0, dead);
    }
}

/// <summary>
/// Every channel instance on the server (ADR 006), the entries waiting for the archive, and each ship's contact
/// references. A singleton shared by the sessions, the pump that runs the channels' source methods, and the archive.
/// </summary>
public sealed class ChannelHub
{
    private readonly ConcurrentDictionary<(string Name, string Owner), ChannelInstance> _instances = new();
    private readonly ConcurrentQueue<ChannelEntry> _toArchive = new();
    private readonly ConcurrentDictionary<long, ContactBook> _contacts = new();

    public static string ShipOwner(long shipId) => "ship:" + shipId.ToString(CultureInfo.InvariantCulture);
    public static string SystemOwner(long systemId) => "system:" + systemId.ToString(CultureInfo.InvariantCulture);

    public ChannelInstance Instance(ChannelSpec spec, string owner) => _instances.GetOrAdd((spec.Name, owner), _ => new ChannelInstance(spec, owner));

    public ChannelInstance? Find(ChannelSpec spec, string owner) => _instances.TryGetValue((spec.Name, owner), out var i) ? i : null;

    public IReadOnlyList<ChannelInstance> Instances => _instances.Values.ToList();

    public void Subscribe(ChannelInstance instance) => instance.AddSubscriber();
    public void Unsubscribe(ChannelInstance instance) => instance.RemoveSubscriber();

    /// <summary>Publishes an entry: kept in memory for its time to live, and queued for the archive when due.</summary>
    public ChannelEntry Publish(ChannelInstance instance, string source, object data, DateTimeOffset? utc = null)
    {
        var now = utc ?? DateTimeOffset.UtcNow;
        var entry = instance.Append(now, source, data);
        if (instance.Spec.ArchiveEvery <= TimeSpan.Zero || now - instance.LastArchived >= instance.Spec.ArchiveEvery)
        {
            instance.LastArchived = now;
            _toArchive.Enqueue(entry);
        }
        return entry;
    }

    /// <summary>Takes up to <paramref name="max"/> entries waiting for the archive.</summary>
    public IReadOnlyList<ChannelEntry> TakeForArchive(int max)
    {
        var list = new List<ChannelEntry>();
        while (list.Count < max && _toArchive.TryDequeue(out var e)) list.Add(e);
        return list;
    }

    /// <summary>
    /// The opaque reference a ship's crew uses for another ship it has sensed (<c>contact:N</c>). Kept per observing
    /// ship, so every console of that ship, and its channels, use the same one; it never reveals the ship's ID.
    /// </summary>
    public string ContactId(long observerShipId, long shipId) => _contacts.GetOrAdd(observerShipId, _ => new ContactBook()).IdOf(shipId);

    /// <summary>The ship behind a contact reference the observer holds, if any.</summary>
    public long? ContactShip(long observerShipId, string contactId) =>
        _contacts.TryGetValue(observerShipId, out var book) ? book.ShipOf(contactId) : null;

    private sealed class ContactBook
    {
        private readonly Dictionary<long, string> _ids = new();

        public string IdOf(long shipId)
        {
            lock (_ids)
            {
                if (!_ids.TryGetValue(shipId, out var id))
                    _ids[shipId] = id = "contact:" + (_ids.Count + 1).ToString(CultureInfo.InvariantCulture);
                return id;
            }
        }

        public long? ShipOf(string contactId)
        {
            lock (_ids)
                foreach (var (ship, id) in _ids)
                    if (string.Equals(id, contactId, StringComparison.OrdinalIgnoreCase)) return ship;
            return null;
        }
    }
}
