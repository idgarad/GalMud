using System.Reflection;
using System.Text.RegularExpressions;
using GalMud.Server.Protocol;

namespace GalMud.Server.Tests;

/// <summary>
/// Marks a test as covering a command (INC-018): it runs <see cref="Command"/> successfully and, for each of
/// <see cref="Errors"/>, makes the server answer with that error code. <see cref="Command"/> is a MAN page name or
/// alias (<c>KEEP RANGE</c>, <c>ACCEPT</c>); codes are ones that page documents. T95 checks the marks against the manual.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class CoversAttribute : Attribute
{
    public CoversAttribute(string command, params string[] errors)
    {
        Command = command;
        Errors = errors;
    }

    public string Command { get; }
    public IReadOnlyList<string> Errors { get; }
}

/// <summary>INC-018 guard (T95): every command and every documented error has a test marked as covering it.</summary>
public sealed class Inc018GuardTests
{
    /// <summary>
    /// Documented errors that no command can produce today, so no test can cover them through the server. Each is
    /// reported to the project lead, who decides whether the page or the code changes.
    /// </summary>
    public static readonly IReadOnlyDictionary<(string Command, string Code), string> Unreachable =
        new Dictionary<(string, string), string>
        {
            // NavEngine.TargetUsable refuses only the ship itself (which no name resolves to) or a range inside the
            // safe radius (which the server always adds), so these orders are never refused as invalid destinations.
            // Kept on the pages for future causes (project lead, 2026-12-10: "Keep just in case").
            [("ORBIT", "invalid_destination")] = "no target or range can make an orbit invalid today",
            [("APPROACH", "invalid_destination")] = "no target or range can make an approach invalid today",
            [("KEEP RANGE", "invalid_destination")] = "no target or range can make a range invalid today",
        };

    // An error line on a page: two spaces, then one code or several separated by commas.
    private static readonly Regex ErrorLine = new(@"^  ([a-z_]+(?:,\s*[a-z_]+)*)", RegexOptions.CultureInvariant);

    /// <summary>The error codes a page lists under "Errors:".</summary>
    public static IReadOnlySet<string> DocumentedErrors(ManualPage page)
    {
        var codes = new HashSet<string>(StringComparer.Ordinal);
        var inErrors = false;
        foreach (var line in page.Text.Split('\n').Select(l => l.TrimEnd('\r')))
        {
            if (line == "Errors:") { inErrors = true; continue; }
            if (!inErrors) continue;
            if (line.Length > 0 && line[0] != ' ') break;
            if (ErrorLine.Match(line) is { Success: true } m)
                foreach (var code in m.Groups[1].Value.Split(',')) codes.Add(code.Trim());
        }
        return codes;
    }

    private static IReadOnlyList<(string Test, CoversAttribute Mark)> Marks() =>
        typeof(Inc018GuardTests).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            .SelectMany(m => m.GetCustomAttributes<CoversAttribute>().Select(a => ($"{m.DeclaringType!.Name}.{m.Name}", a)))
            .ToList();

    [Fact]
    public void T95_EveryCommandAndDocumentedError_HasACoveringTest()
    {
        var marks = Marks();
        Assert.NotEmpty(marks);
        var pageOf = Manual.Pages.SelectMany(p => Manual.Names(p).Select(n => (Name: n, Page: p)))
            .ToDictionary(x => x.Name, x => x.Page, StringComparer.OrdinalIgnoreCase);

        // Every mark names a real command and only errors its page documents.
        foreach (var (test, mark) in marks)
        {
            Assert.True(pageOf.TryGetValue(mark.Command, out var page), $"{test}: no MAN page for '{mark.Command}'");
            var documented = DocumentedErrors(page!);
            foreach (var code in mark.Errors)
                Assert.True(documented.Contains(code), $"{test}: '{code}' is not on MAN {page!.Name}; document it there or drop the mark");
        }

        var missing = new List<string>();
        foreach (var page in Manual.Pages)
        {
            var names = Manual.Names(page).ToList();
            var onPage = marks.Where(m => names.Contains(m.Mark.Command, StringComparer.OrdinalIgnoreCase)).ToList();
            foreach (var name in names.Where(n => !onPage.Any(m => string.Equals(m.Mark.Command, n, StringComparison.OrdinalIgnoreCase))))
                missing.Add($"command {name}: no test");
            foreach (var code in DocumentedErrors(page))
            {
                if (onPage.Any(m => m.Mark.Errors.Contains(code))) continue;
                if (Unreachable.ContainsKey((page.Name, code))) continue;
                missing.Add($"{page.Name}: error {code} has no test");
            }
        }
        Assert.True(missing.Count == 0, "Not covered:\n" + string.Join("\n", missing));

        // An exemption that a test now covers, or that the page no longer lists, is stale.
        foreach (var ((command, code), _) in Unreachable)
        {
            var page = pageOf[command];
            Assert.Contains(code, DocumentedErrors(page));
            Assert.DoesNotContain(marks, m => Manual.Names(page).Contains(m.Mark.Command, StringComparer.OrdinalIgnoreCase) && m.Mark.Errors.Contains(code));
        }
    }

    [Fact]
    public void T95_ErrorParsing_ReadsBothPageFormats()
    {
        var orbit = Manual.Find("ORBIT").Page!;
        Assert.Equal(new[] { "in_transit", "invalid_arguments", "invalid_destination", "invalid_target", "no_limit", "unknown_target" },
            DocumentedErrors(orbit).Order());
        // APPROACH lists its codes on one line, separated by commas.
        Assert.Equal(new[] { "in_transit", "invalid_destination", "invalid_target", "no_limit", "unknown_target" },
            DocumentedErrors(Manual.Find("APPROACH").Page!).Order());
        Assert.Empty(DocumentedErrors(Manual.Find("COURSE").Page!));
    }
}
