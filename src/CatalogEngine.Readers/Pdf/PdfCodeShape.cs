using System.Text;
using System.Text.RegularExpressions;
using CatalogEngine.Profiles;

namespace CatalogEngine.Readers.Pdf;

/// <summary>
/// What a product code looks like, taken from the body of the <c>code</c> group in a profile's row pattern
/// (<c>NW[- ]\d{2}</c> in <c>^(?&lt;code&gt;NW[- ]\d{2}) ...</c>). Used to notice a second code on a line, which means
/// the line holds more than one row, and lines that start like a row but did not match the pattern.
/// </summary>
/// <remarks>
/// The shape comes from the profile rather than from a built-in guess, so the author controls it: a code group that
/// also matches ordinary words is reported on every row, and the fix is a more specific group.
/// </remarks>
internal sealed class PdfCodeShape
{
    // A code stands on its own: preceded by the start, a space, an opening bracket or a quote; followed by the end or a
    // space, after optional punctuation ("see NW 02.", "(NW 02)").
    private const string Before = """(?<![^\s\p{Ps}\p{Pi}"'])""";
    private const string After = @"(?=\p{P}*(?:\s|$))";

    private readonly Regex _anywhere;
    private readonly Regex _atStart;

    private PdfCodeShape(Regex anywhere, Regex atStart)
    {
        _anywhere = anywhere;
        _atStart = atStart;
    }

    /// <summary>Null when the row pattern has no <c>code</c> group (the code then comes from a column anchor).</summary>
    /// <exception cref="ProfileException">The code group cannot be used on its own, e.g. it holds a back-reference.</exception>
    public static PdfCodeShape? From(PdfProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var pattern = profile.Row.Pattern;
        var bodies = FindGroupBodies(pattern, PdfRowRule.CodeGroup);
        if (bodies.Count == 0)
        {
            return null;
        }

        var code = string.Join('|', bodies.Select(b => $"(?:{b})"));
        var options = LeadingOptions(pattern);
        try
        {
            return new PdfCodeShape(
                ProfileRegex.Create($"{options}{Before}(?:{code}){After}"),
                ProfileRegex.Create($"{options}^(?:{code}){After}"));
        }
        catch (ArgumentException ex)
        {
            throw new ProfileException(
                profile.Name,
                [$"row.pattern: the 'code' group ({string.Join(" | ", bodies)}) must also work on its own, because it is used to find a second code on a line ({ex.Message}). Remove back-references from it."],
                ex);
        }
    }

    /// <summary>Every non-empty code-shaped run in <paramref name="text"/> with its position, left to right.</summary>
    public IEnumerable<(int Index, string Value)> Locate(string text) =>
        _anywhere.Matches(text).Where(m => !string.IsNullOrWhiteSpace(m.Value)).Select(m => (m.Index, m.Value));

    /// <summary>The non-empty code-shaped run that <paramref name="text"/> starts with, if any.</summary>
    public string? AtStart(string text) =>
        _atStart.Match(text) is { Success: true } match && !string.IsNullOrWhiteSpace(match.Value) ? match.Value : null;

    /// <summary>
    /// The bodies of every group named <paramref name="name"/> (.NET allows a name on several alternatives), found by
    /// scanning the pattern while skipping escapes and character classes.
    /// </summary>
    internal static IReadOnlyList<string> FindGroupBodies(string pattern, string name)
    {
        var bodies = new List<string>();
        var openers = new[] { $"(?<{name}>", $"(?'{name}'" };
        var starts = new Stack<(int Body, bool Wanted)>();
        for (var i = 0; i < pattern.Length; i++)
        {
            switch (pattern[i])
            {
                case '\\':
                    i++;
                    break;
                case '[':
                    i = SkipClass(pattern, i);
                    break;
                case '(':
                    var opener = openers.FirstOrDefault(o => string.CompareOrdinal(pattern, i, o, 0, o.Length) == 0);
                    starts.Push(opener is null ? (i + 1, false) : (i + opener.Length, true));
                    break;
                case ')' when starts.Count > 0:
                    var (body, wanted) = starts.Pop();
                    if (wanted)
                    {
                        bodies.Add(pattern[body..i]);
                    }

                    break;
            }
        }

        return bodies;
    }

    /// <summary>Returns the index of the ']' that closes the class opened at <paramref name="start"/>.</summary>
    private static int SkipClass(string pattern, int start)
    {
        var i = start + 1;
        if (i < pattern.Length && pattern[i] == '^')
        {
            i++;
        }

        // A ']' right after the opening bracket is a literal.
        if (i < pattern.Length && pattern[i] == ']')
        {
            i++;
        }

        for (; i < pattern.Length; i++)
        {
            switch (pattern[i])
            {
                case '\\':
                    i++;
                    break;
                case '[' when i > start + 1 && pattern[i - 1] == '-':
                    i = SkipClass(pattern, i);  // character class subtraction, [a-z-[aeiou]]
                    break;
                case ']':
                    return i;
            }
        }

        return pattern.Length;
    }

    /// <summary>Inline options at the very start of the pattern, such as "(?i)", which also apply to the code group.</summary>
    private static string LeadingOptions(string pattern)
    {
        var options = new StringBuilder();
        var i = 0;
        while (i + 2 < pattern.Length && pattern[i] == '(' && pattern[i + 1] == '?')
        {
            var end = i + 2;
            while (end < pattern.Length && pattern[end] is 'i' or 'm' or 'n' or 's' or 'x' or '-')
            {
                end++;
            }

            if (end == i + 2 || end >= pattern.Length || pattern[end] != ')')
            {
                break;
            }

            options.Append(pattern, i, end - i + 1);
            i = end + 1;
        }

        return options.ToString();
    }
}
