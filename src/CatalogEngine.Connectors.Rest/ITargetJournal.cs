using System.Globalization;
using System.Text;
using CatalogEngine.Targets;

namespace CatalogEngine.Connectors.Rest;

/// <summary>
/// Where a <see cref="RestTarget"/> keeps the engine's journal. The store keeps its own journal of change sets (the
/// receipt ids); the engine needs the full before and after state of every item it touched to roll an operation back,
/// which the API does not carry, so it is kept on the engine's side.
/// </summary>
public interface ITargetJournal
{
    /// <summary>Every entry, oldest first.</summary>
    IReadOnlyList<JournalEntry> Load();

    /// <summary>Records <paramref name="entry"/> after the store confirmed it.</summary>
    void Append(JournalEntry entry);
}

/// <summary>A journal held in memory, for tests and short-lived tools.</summary>
public sealed class InMemoryTargetJournal : ITargetJournal
{
    private readonly List<JournalEntry> _entries = [];
    private readonly Lock _gate = new();

    public IReadOnlyList<JournalEntry> Load()
    {
        lock (_gate)
        {
            return [.. _entries];
        }
    }

    public void Append(JournalEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (_gate)
        {
            _entries.Add(entry);
        }
    }
}

/// <summary>A journal in a JSON Lines file (one <see cref="JournalEntry"/> per line), like <see cref="JsonFileTarget"/>'s.</summary>
public sealed class JsonLinesTargetJournal : ITargetJournal
{
    public JsonLinesTargetJournal(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Path = System.IO.Path.GetFullPath(path);
    }

    public string Path { get; }

    public IReadOnlyList<JournalEntry> Load()
    {
        if (!File.Exists(Path))
        {
            return [];
        }

        var entries = new List<JournalEntry>();
        var lineNumber = 0;
        foreach (var line in File.ReadLines(Path, Encoding.UTF8))
        {
            lineNumber++;
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var origin = string.Create(CultureInfo.InvariantCulture, $"{System.IO.Path.GetFileName(Path)} line {lineNumber}");
            var entry = CatalogJson.Deserialize<JournalEntry>(line, origin);
            if (entry.SchemaVersion > JournalEntry.CurrentSchemaVersion)
            {
                throw new CatalogEngineException(
                    string.Create(CultureInfo.InvariantCulture, $"{origin} has schema version {entry.SchemaVersion}; this version reads up to {JournalEntry.CurrentSchemaVersion}."));
            }

            entries.Add(entry);
        }

        return entries;
    }

    public void Append(JournalEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (System.IO.Path.GetDirectoryName(Path) is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
        }

        using var stream = new FileStream(Path, FileMode.Append, FileAccess.Write, FileShare.None);
        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(CatalogJson.Serialize(entry, indented: false) + "\n");
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }
}
