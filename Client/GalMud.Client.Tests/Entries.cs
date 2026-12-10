namespace GalMud.Client.Tests;

/// <summary>Builds channel entries as the server pushes them (ADR 006): the common envelope around a channel's data.</summary>
internal static class Entries
{
    public static string Wrap(string channel, string data, long seq = 1, string utc = "2026-12-10T12:00:00.0000000Z",
        string owner = "ship:1", int ttlS = 10) =>
        $$"""{"channel":"{{channel}}","owner":"{{owner}}","seq":{{seq}},"utc":"{{utc}}","ttlS":{{ttlS}},"type":"{{channel}}.test","source":"{{owner}}","data":{{data}}}""";
}
