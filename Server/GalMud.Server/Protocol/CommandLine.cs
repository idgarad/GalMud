using System.Text;

namespace GalMud.Server.Protocol;

/// <summary>
/// Splits a human-readable command into tokens. Whitespace separates tokens; single or double
/// quotes group words, so <c>TARGET 'The Dragon'</c> yields two tokens. An unterminated quote
/// runs to the end of the line.
/// </summary>
public static class CommandLine
{
    /// <summary>Tokenizes <paramref name="line"/>. Returns an empty list for a blank line.</summary>
    public static IReadOnlyList<string> Tokenize(string line)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        char? quote = null;
        var inToken = false;

        foreach (var c in line)
        {
            if (quote is { } q)
            {
                if (c == q) quote = null; else current.Append(c);
            }
            else if (c is '\'' or '"')
            {
                quote = c;
                inToken = true; // '' is a valid empty token
            }
            else if (char.IsWhiteSpace(c))
            {
                if (inToken) { tokens.Add(current.ToString()); current.Clear(); inToken = false; }
            }
            else
            {
                current.Append(c);
                inToken = true;
            }
        }
        if (inToken) tokens.Add(current.ToString());
        return tokens;
    }
}
