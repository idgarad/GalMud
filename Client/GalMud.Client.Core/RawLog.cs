using System.Text.RegularExpressions;

namespace GalMud.Client.Core;

/// <summary>What a log line records.</summary>
public enum LogKind
{
    /// <summary>A command sent to the server (password masked).</summary>
    Sent,
    /// <summary>A reply from the server, exactly as received.</summary>
    Received,
    /// <summary>A note from the client itself: connection state, layout errors, script output.</summary>
    Client,
    /// <summary>A pushed feed message (ADR 005). Announced but not kept: feeds arrive several times a second.</summary>
    Feed,
}

/// <summary>One line of the raw log.</summary>
public sealed record LogEntry(DateTimeOffset At, LogKind Kind, string Text);

/// <summary>
/// Every command sent and every reply received, in order. This is the acceptance-test record:
/// it is written by the core, never by layout scripts, so a broken layout cannot hide what the server said.
/// Feed messages are announced through <see cref="Added"/> and counted, but not kept, so a long session
/// does not fill memory with snapshots. Safe to add to from several threads.
/// </summary>
public sealed class RawLog
{
    private readonly List<LogEntry> _entries = new();
    private long _feedCount;

    /// <summary>Raised after an entry is added, on the thread that added it.</summary>
    public event Action<LogEntry>? Added;

    /// <summary>A copy of the kept entries, in order.</summary>
    public IReadOnlyList<LogEntry> Entries
    {
        get { lock (_entries) return _entries.ToArray(); }
    }

    /// <summary>How many feed messages have arrived.</summary>
    public long FeedCount => Interlocked.Read(ref _feedCount);

    public void Add(LogKind kind, string text)
    {
        var entry = new LogEntry(DateTimeOffset.Now, kind, text);
        if (kind == LogKind.Feed) Interlocked.Increment(ref _feedCount);
        else lock (_entries) _entries.Add(entry);
        Added?.Invoke(entry);
    }
}

/// <summary>Removes secrets from commands before they are logged or displayed.</summary>
public static partial class Redaction
{
    public const string Mask = "********";

    // REGISTER|LOGON <name> <password>: the password is the third token, possibly quoted.
    [GeneratedRegex("""^(\s*(?:REGISTER|LOGON)\s+(?:"[^"]*"|'[^']*'|\S+)\s+)("[^"]*"|'[^']*'|\S+)""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PasswordCommand();

    /// <summary>Returns the command with any password replaced by <see cref="Mask"/>.</summary>
    public static string ForLog(string command) => PasswordCommand().Replace(command, m => m.Groups[1].Value + Mask);
}
