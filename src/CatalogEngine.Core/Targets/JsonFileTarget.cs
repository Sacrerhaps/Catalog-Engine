using System.Text;
using CatalogEngine.Diff;

namespace CatalogEngine.Targets;

/// <summary>
/// Reference target: a directory holding <c>catalog.json</c> (a <see cref="CatalogSnapshot"/>) and
/// <c>journal.jsonl</c> (one <see cref="JournalEntry"/> per line). Used by the CLI and the tests, and a template
/// for real targets.
/// </summary>
/// <remarks>
/// Write order is chosen so a crash never loses the audit trail: the new catalog is written to a temporary file,
/// the journal line is appended and flushed, and only then is the temporary file renamed over <c>catalog.json</c>
/// (an atomic replace on the same volume). A crash before the rename leaves a journal entry whose effect is missing;
/// rolling it back is refused by the optimistic check, which is the safe outcome. A lock file (kept on disk, so two
/// writers can never lock different inodes) serializes writers.
/// </remarks>
public sealed class JsonFileTarget : ITarget
{
    public const string CatalogFileName = "catalog.json";
    public const string JournalFileName = "journal.jsonl";
    private const string LockFileName = ".catalog.lock";

    public JsonFileTarget(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        Directory = Path.GetFullPath(directory);
    }

    public string Directory { get; }

    public string CatalogPath => Path.Combine(Directory, CatalogFileName);

    public string JournalPath => Path.Combine(Directory, JournalFileName);

    public bool IsInitialized => File.Exists(CatalogPath);

    /// <summary>Creates the directory and an initial catalog (empty, or <paramref name="seed"/>).</summary>
    /// <exception cref="CatalogEngineException">
    /// The directory already holds a catalog, or the seed has duplicate keys or other read errors.
    /// </exception>
    public static JsonFileTarget Initialize(string directory, CatalogSnapshot? seed = null, TimeProvider? time = null)
    {
        var target = new JsonFileTarget(directory);
        if (target.IsInitialized)
        {
            throw new CatalogEngineException($"{target.CatalogPath} already exists; refusing to overwrite a catalog.");
        }

        var snapshot = seed ?? CatalogSnapshot.Empty with { CreatedUtc = (time ?? TimeProvider.System).GetUtcNow() };
        var duplicates = snapshot.FindDuplicateKeys();
        if (duplicates.Count > 0)
        {
            throw new CatalogEngineException(
                $"Cannot initialize a target from a snapshot with duplicate keys: {string.Join(", ", duplicates.Select(d => d.Key))}.");
        }

        var errors = snapshot.FindBlockingErrors();
        if (errors.Count > 0)
        {
            throw new CatalogEngineException(
                $"Cannot initialize a target from a snapshot whose read had {errors.Count} error(s); rows may be missing. Fix the source and read it again."
                + Environment.NewLine + string.Join(Environment.NewLine, errors.Take(20).Select(e => "  - " + e)));
        }

        System.IO.Directory.CreateDirectory(target.Directory);
        WriteAtomically(target.CatalogPath, CatalogJson.Serialize(snapshot with
        {
            Items = snapshot.Items.OrderBy(i => i.Key, StringComparer.Ordinal).ToList(),

            // The catalog is the store's state from now on, not a reading; the seed file keeps its own problems.
            Problems = [],
        }));
        return target;
    }

    public CatalogSnapshot GetSnapshot()
    {
        EnsureInitialized();
        return CatalogJson.ReadSnapshot(CatalogPath);
    }

    public IReadOnlyList<JournalEntry> GetJournal()
    {
        EnsureInitialized();
        if (!File.Exists(JournalPath))
        {
            return [];
        }

        var entries = new List<JournalEntry>();
        var lineNumber = 0;
        foreach (var line in File.ReadLines(JournalPath, Encoding.UTF8))
        {
            lineNumber++;
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var entry = CatalogJson.Deserialize<JournalEntry>(line, $"{JournalFileName} line {lineNumber}");
            CatalogJson.EnsureSupported(entry.SchemaVersion, JournalEntry.CurrentSchemaVersion, JournalPath);
            entries.Add(entry);
        }

        return entries;
    }

    public void Apply(IReadOnlyList<Change> changes, JournalEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        using var writerLock = AcquireLock();

        // Re-read inside the lock: the compare-and-swap below must see the latest committed catalog.
        var snapshot = GetSnapshot();
        var items = snapshot.ToDictionary().ToDictionary(StringComparer.Ordinal);
        TransitionWriter.Apply(items, entry);

        var updated = snapshot with
        {
            CreatedUtc = entry.Utc,
            Items = items.Values.OrderBy(i => i.Key, StringComparer.Ordinal).ToList(),
            SourceFiles = TransitionWriter.ApplySourceFiles(snapshot.SourceFiles, entry),
        };

        var temporary = CatalogPath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            WriteDurably(temporary, CatalogJson.Serialize(updated), FileMode.CreateNew);
            WriteDurably(JournalPath, CatalogJson.Serialize(entry, indented: false) + "\n", FileMode.Append);
            File.Move(temporary, CatalogPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private void EnsureInitialized()
    {
        if (!IsInitialized)
        {
            throw new CatalogEngineException($"No catalog found at {CatalogPath}. Initialize the target first.");
        }
    }

    private FileStream AcquireLock()
    {
        try
        {
            return new FileStream(Path.Combine(Directory, LockFileName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException ex)
        {
            throw new TargetConcurrencyException($"{Directory} is locked by another writer ({ex.Message}).");
        }
    }

    private static void WriteAtomically(string path, string content)
    {
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        WriteDurably(temporary, content, FileMode.CreateNew);
        File.Move(temporary, path, overwrite: true);
    }

    private static void WriteDurably(string path, string content, FileMode mode)
    {
        using var stream = new FileStream(path, mode, FileAccess.Write, FileShare.None);
        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content);
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }
}
