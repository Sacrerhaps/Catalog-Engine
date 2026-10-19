using System.Collections.Immutable;
using CatalogEngine.Profiles;
using CatalogEngine.Readers;
using CatalogEngine.Reading;

namespace CatalogEngine.Studio.Infrastructure;

/// <summary>The fabricated Northwind Seating samples, bundled into Studio so the demo needs no files of one's own.</summary>
public static class BundledSamples
{
    /// <summary>Sample price list file name, and the bundled profile that reads it.</summary>
    public static readonly IReadOnlyList<(string File, string Profile)> PriceLists =
    [
        ("northwind-pricelist.pdf", "northwind-pdf.json"),
        ("northwind-2026.xlsx", "northwind-xlsx.json"),
        ("northwind-2026.csv", "northwind-csv.json"),
    ];

    public static byte[] Read(string path)
    {
        using var stream = typeof(BundledSamples).Assembly.GetManifestResourceStream("Samples/" + path)
            ?? throw new FileNotFoundException($"Bundled sample '{path}' is missing.", path);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    public static string ReadText(string path) => System.Text.Encoding.UTF8.GetString(Read(path));

    public static string ProfileFor(string file) =>
        PriceLists.FirstOrDefault(p => p.File == file).Profile ?? throw new ArgumentException($"'{file}' is not a bundled sample.", nameof(file));
}

/// <summary>
/// Creates the "Northwind demo" workspace on first start: a JSON file target holding "last year's" catalog, and the
/// three bundled profiles. Importing the bundled PDF then shows every kind of review item: price rises, a price jump,
/// a new and a removed product, a renamed one, a price that disappeared, and a price the store locked by hand.
/// </summary>
public sealed class DemoSeeder(StudioStore store, WorkspaceTargets targets, TimeProvider time)
{
    public const string DemoName = "Northwind demo";

    /// <summary>The item whose price A the demo store marks as set by hand.</summary>
    public const string LockedKey = "NW 10";

    public void EnsureDemo()
    {
        if (store.FindDemoWorkspace() is not null)
        {
            return;
        }

        var now = time.GetUtcNow();
        var id = store.AddWorkspace(new Workspace { Id = 0, Name = DemoName, Kind = WorkspaceKind.JsonFile, IsDemo = true, CreatedUtc = now });
        targets.SetAsideLeftovers(id);
        targets.OpenJsonFile(id, LastYear());
        foreach (var (_, profileFile) in BundledSamples.PriceLists)
        {
            var json = BundledSamples.ReadText("profiles/" + profileFile);
            var profile = ProfileLoader.Parse(json, profileFile);
            store.SaveProfile(id, profile.Name, profile.Kind, profile.Description, json, now);
        }
    }

    /// <summary>The demo store's catalog: the bundled PDF price list as it might have looked a year earlier.</summary>
    public static CatalogSnapshot LastYear()
    {
        var profileJson = BundledSamples.ReadText("profiles/northwind-pdf.json");
        var profile = ProfileLoader.Parse(profileJson, "northwind-pdf.json");
        var document = SourceDocument.FromBytes(BundledSamples.Read("northwind-pricelist.pdf"), "northwind-pricelist.pdf");
        var thisYear = ReaderFactory.Create(profile, document.FileName).Read(document, profile).Snapshot;
        var source = new SourceRef("northwind-demo-store");

        var items = new List<CatalogItem>();
        foreach (var item in thisYear.Items)
        {
            switch (item.Key)
            {
                case "NW 13":
                    continue; // new this year
                case "NW 23":
                    // On sale last year; "price on request" now, so both prices disappear.
                    items.Add(item with { Prices = Prices(("A", 15900m), ("B", 16900m)), Source = source });
                    continue;
            }

            var prices = item.Prices.ToDictionary(p => p.Key, p => Math.Round(p.Value / 1.06m, 0, MidpointRounding.AwayFromZero), StringComparer.Ordinal);
            if (item.Key == "NW 05")
            {
                prices["B"] = 28500m; // a 26% jump this year
            }

            var name = item.Key == "NW 02" ? "Aria task chair high back" : item.Name;
            items.Add(item with { Prices = prices, Name = name, Source = source });
        }

        // Discontinued this year.
        items.Add(CatalogItem.Create(
            "NW 30",
            "TRY",
            source,
            Prices(("A", 7900m)),
            "Dune stool",
            "DUNE",
            attributes: new Dictionary<string, string> { ["Brand"] = "Northwind Seating", ["Material"] = "Fabric" }));

        return new CatalogSnapshot
        {
            ProfileName = "northwind-demo-store",
            CreatedUtc = new DateTimeOffset(2025, 10, 1, 9, 0, 0, TimeSpan.Zero),
            Items = items.OrderBy(i => i.Key, StringComparer.Ordinal).ToList(),
            Locks = new Dictionary<string, IReadOnlyList<string>> { [LockedKey] = ["price:A"] },
        };
    }

    private static ImmutableSortedDictionary<string, decimal> Prices(params (string Point, decimal Amount)[] prices) =>
        prices.ToImmutableSortedDictionary(p => p.Point, p => p.Amount, StringComparer.Ordinal);
}
