using CatalogEngine.Samples;

// Regenerates samples/northwind-pricelist.pdf: dotnet run --project samples/generator [-- <output.pdf>]
var output = args.Length > 0 ? args[0] : Path.Combine(FindRepositoryRoot(), "samples", "northwind-pricelist.pdf");
File.WriteAllBytes(output, NorthwindPriceList.Build());
Console.WriteLine($"Wrote {output}");
return 0;

static string FindRepositoryRoot()
{
    for (var directory = new DirectoryInfo(Directory.GetCurrentDirectory()); directory is not null; directory = directory.Parent)
    {
        if (File.Exists(Path.Combine(directory.FullName, "global.json")))
        {
            return directory.FullName;
        }
    }

    throw new InvalidOperationException("Run the generator from inside the repository, or pass the output path.");
}
