namespace CatalogEngine.Cli;

/// <summary>Thrown for malformed command lines; reported with usage help and exit code 1.</summary>
internal sealed class UsageException(string message) : Exception(message);

/// <summary>
/// A deliberately small parser: positional arguments, "--name value" / "-n value" options and boolean flags.
/// Enough for six commands, and no extra dependency to vet.
/// </summary>
internal sealed class ParsedArguments
{
    private readonly Dictionary<string, List<string>> _values = new(StringComparer.Ordinal);
    private readonly HashSet<string> _flags = new(StringComparer.Ordinal);

    private ParsedArguments()
    {
    }

    public List<string> Positionals { get; } = [];

    /// <param name="args">Arguments after the command name.</param>
    /// <param name="valueOptions">Option name → canonical name, e.g. { "-o": "--out", "--out": "--out" }.</param>
    /// <param name="flags">Boolean flags such as "--force".</param>
    public static ParsedArguments Parse(IReadOnlyList<string> args, IReadOnlyDictionary<string, string> valueOptions, IReadOnlySet<string> flags)
    {
        var parsed = new ParsedArguments();
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (valueOptions.TryGetValue(arg, out var canonical))
            {
                if (i + 1 >= args.Count)
                {
                    throw new UsageException($"{arg} needs a value.");
                }

                // An empty value is never meant: "--only ''" would otherwise read as no selection at all.
                if (string.IsNullOrWhiteSpace(args[i + 1]))
                {
                    throw new UsageException($"{arg} needs a value; it is empty.");
                }

                if (!parsed._values.TryGetValue(canonical, out var list))
                {
                    parsed._values[canonical] = list = [];
                }

                list.Add(args[++i]);
            }
            else if (flags.Contains(arg))
            {
                parsed._flags.Add(arg);
            }
            else if (arg.StartsWith('-') && arg.Length > 1)
            {
                throw new UsageException($"Unknown option '{arg}'.");
            }
            else if (string.IsNullOrWhiteSpace(arg))
            {
                throw new UsageException($"Argument {parsed.Positionals.Count + 1} is empty.");
            }
            else
            {
                parsed.Positionals.Add(arg);
            }
        }

        return parsed;
    }

    public string? Value(string canonical) =>
        _values.TryGetValue(canonical, out var list) ? list[^1] : null;

    public string RequiredValue(string canonical) =>
        Value(canonical) ?? throw new UsageException($"{canonical} is required.");

    public IReadOnlyList<string> Values(string canonical) =>
        _values.TryGetValue(canonical, out var list) ? list : [];

    public bool Flag(string name) => _flags.Contains(name);

    public void ExpectPositionals(int count, string usage)
    {
        if (Positionals.Count != count)
        {
            throw new UsageException($"Expected {count} argument(s). Usage: {usage}");
        }
    }
}
