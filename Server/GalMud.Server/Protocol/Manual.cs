namespace GalMud.Server.Protocol;

/// <summary>One page of the in-game manual (MAN).</summary>
public sealed record ManualPage(string Name, IReadOnlyList<string> Aliases, string Summary, string Usage,
    IReadOnlyList<string> SeeAlso, string Text);

/// <summary>
/// The in-game command manual (INC-009). Pages are plain-text files in <c>Manual/</c>, embedded in the server,
/// one per command. Each starts with header lines (<c>NAME:</c>, optional <c>ALSO:</c> for other names,
/// <c>SUMMARY:</c>, <c>USAGE:</c>, optional <c>SEE ALSO:</c>), then a line <c>---</c>, then the body.
/// A malformed page throws when the manual is first loaded, which Program.cs does at start.
/// </summary>
public static class Manual
{
    private const string ResourcePrefix = "GalMud.Server.Manual.";

    /// <summary>Every page, alphabetically by name.</summary>
    public static IReadOnlyList<ManualPage> Pages { get; } = Load();

    /// <summary>
    /// Finds a page by name or other name, ignoring case and extra spaces, or by a beginning only one page has.
    /// Otherwise returns no page, and the names of the pages that start the same way.
    /// </summary>
    public static (ManualPage? Page, IReadOnlyList<string> Candidates) Find(string topic)
    {
        var key = Normalize(topic);
        var exact = Pages.FirstOrDefault(p => Names(p).Contains(key));
        if (exact is not null) return (exact, Array.Empty<string>());
        var starts = Pages.Where(p => Names(p).Any(n => n.StartsWith(key, StringComparison.Ordinal))).ToList();
        return starts.Count == 1 ? (starts[0], Array.Empty<string>()) : (null, starts.Select(p => p.Name).ToList());
    }

    /// <summary>A page's name and its other names.</summary>
    public static IEnumerable<string> Names(ManualPage page) => page.Aliases.Prepend(page.Name);

    private static string Normalize(string s) =>
        string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

    private static IReadOnlyList<ManualPage> Load()
    {
        var assembly = typeof(Manual).Assembly;
        var pages = new List<ManualPage>();
        foreach (var resource in assembly.GetManifestResourceNames()
                     .Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal) && n.EndsWith(".txt", StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream);
            pages.Add(Parse(resource, reader.ReadToEnd()));
        }

        var seen = new Dictionary<string, string>();
        foreach (var page in pages)
        foreach (var name in Names(page))
        {
            if (!seen.TryAdd(name, page.Name))
                throw new InvalidDataException($"Manual: '{name}' names both {seen[name]} and {page.Name}.");
        }
        foreach (var page in pages)
        foreach (var other in page.SeeAlso)
        {
            if (!seen.ContainsKey(other))
                throw new InvalidDataException($"Manual: {page.Name} sees also '{other}', which has no page.");
        }
        return pages.OrderBy(p => p.Name, StringComparer.Ordinal).ToList();
    }

    /// <summary>Parses one page; throws <see cref="InvalidDataException"/> naming <paramref name="source"/> if it is malformed.</summary>
    public static ManualPage Parse(string source, string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var split = Array.IndexOf(lines, "---");
        if (split < 0) throw new InvalidDataException($"Manual page {source}: no '---' line before the body.");

        var header = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in lines.Take(split).Where(l => l.Trim().Length > 0))
        {
            var colon = line.IndexOf(':');
            if (colon <= 0) throw new InvalidDataException($"Manual page {source}: header line '{line}' has no 'KEY:'.");
            if (!header.TryAdd(line[..colon].Trim(), line[(colon + 1)..].Trim()))
                throw new InvalidDataException($"Manual page {source}: '{line[..colon]}' given twice.");
        }
        string Required(string key) => header.TryGetValue(key, out var v) && v.Length > 0
            ? v
            : throw new InvalidDataException($"Manual page {source}: no {key}.");
        IReadOnlyList<string> List(string key) => header.TryGetValue(key, out var v)
            ? v.Split(',').Select(Normalize).Where(x => x.Length > 0).ToList()
            : Array.Empty<string>();

        var unknown = header.Keys.Except(new[] { "NAME", "ALSO", "SUMMARY", "USAGE", "SEE ALSO" }).ToList();
        if (unknown.Count > 0) throw new InvalidDataException($"Manual page {source}: unknown header {string.Join(", ", unknown)}.");
        var body = string.Join('\n', lines.Skip(split + 1)).Trim('\n');
        if (body.Trim().Length == 0) throw new InvalidDataException($"Manual page {source}: empty body.");

        return new ManualPage(Normalize(Required("NAME")), List("ALSO"), Required("SUMMARY"), Required("USAGE"), List("SEE ALSO"), body);
    }
}
