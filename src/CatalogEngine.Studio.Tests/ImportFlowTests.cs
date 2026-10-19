using System.Net;
using System.Text.RegularExpressions;
using CatalogEngine.Studio.Infrastructure;

namespace CatalogEngine.Studio.Tests;

/// <summary>The whole import flow on the seeded Northwind demo workspace, through Studio's pages and forms.</summary>
public sealed partial class ImportFlowTests : IDisposable
{
    private readonly StudioFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private long DemoId => _factory.Store.FindDemoWorkspace()!.Id;

    /// <summary>
    /// Reads the bundled PDF into a new import and returns the import's page. A clean read is compared at once, so
    /// the upload lands on the review.
    /// </summary>
    private static async Task<string> ImportSamplePdf(StudioClient client, long workspace)
    {
        var response = await client.Post($"/w/{workspace}", "Sample", [new("sample", "northwind-pricelist.pdf")]);
        var location = StudioClient.RedirectOf(response);
        Assert.Matches(@"^/w/\d+/imports/\d+/review$", location);
        return location[..^"/review".Length];
    }

    private static async Task<string> Compare(StudioClient client, string importUrl)
    {
        var location = StudioClient.RedirectOf(await client.Post(importUrl, "Compare", []));
        Assert.Equal(importUrl + "/review", location);
        return location;
    }

    private static List<(string Id, bool Held, bool Checked, bool Disabled, string Text)> Rows(string reviewHtml) =>
        RowPattern().Matches(reviewHtml)
            .Select(m => (
                m.Groups["id"].Value,
                m.Groups["held"].Value == "1",
                m.Groups["box"].Value.Contains("checked", StringComparison.Ordinal),
                m.Groups["box"].Value.Contains("disabled", StringComparison.Ordinal),
                WebUtility.HtmlDecode(m.Groups["text"].Value)))
            .ToList();

    [Fact]
    public async Task An_apply_from_a_page_whose_comparison_was_refreshed_applies_nothing()
    {
        using var client = _factory.Client();
        var workspace = DemoId;
        var reviewUrl = await Compare(client, await ImportSamplePdf(client, workspace));
        var page = await client.GetPage(reviewUrl);
        var stale = StampPattern().Match(page).Groups[1].Value;
        var ids = Rows(page).Where(r => r.Checked).Select(r => new KeyValuePair<string, string>("ids", r.Id)).ToList();

        // Compared again (another tab); then the first page's form is posted.
        StudioClient.RedirectOf(await client.Post(reviewUrl, "Compare", []));
        var refused = await client.Post(reviewUrl, "Apply", [.. ids, new("compared", stale)]);

        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.Contains("the comparison was refreshed", WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync()), StringComparison.Ordinal);
        Assert.Empty(_factory.Targets.OpenJsonFile(workspace).GetJournal());
    }

    [Fact]
    public async Task Studio_answers_only_loopback_host_names()
    {
        using var client = _factory.Client();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Host = "rebind.example";

        using var foreign = await client.Http.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, foreign.StatusCode);
        Assert.Contains("Northwind demo", await client.GetPage("/"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Deleting_a_workspace_removes_its_catalog_files_and_a_new_one_starts_clean()
    {
        using var client = _factory.Client();
        var workspace = DemoId;
        var folder = Path.Combine(_factory.DataDirectory, "targets");
        Assert.NotEmpty(Directory.GetDirectories(folder));

        StudioClient.RedirectOf(await client.Post($"/w/{workspace}/settings", "Delete", [new("confirm", "Northwind demo")]));

        Assert.Empty(Directory.GetDirectories(folder));
        var invalid = await client.Post("/", "Create", [new("Input.Name", "Odd"), new("Input.Kind", "7")]);
        Assert.Equal(HttpStatusCode.OK, invalid.StatusCode);
        Assert.Empty(_factory.Store.ListWorkspaces());
    }

    [GeneratedRegex("name=\"compared\" value=\"([^\"]*)\"")]
    private static partial Regex StampPattern();

    [Fact]
    public async Task The_demo_workspace_is_seeded_with_last_years_catalog_and_three_profiles()
    {
        using var client = _factory.Client();

        var home = await client.GetPage("/");
        var demo = _factory.Store.FindDemoWorkspace();

        Assert.NotNull(demo);
        Assert.Contains("Northwind demo", home, StringComparison.Ordinal);
        Assert.Equal(3, _factory.Store.ListProfiles(demo.Id).Count);
        var catalog = _factory.Targets.OpenJsonFile(demo.Id).GetSnapshot();
        Assert.Equal(13, catalog.Items.Count);
        Assert.Equal(["price:A"], catalog.Locks[DemoSeeder.LockedKey]);
    }

    [Fact]
    public async Task Read_review_apply_and_roll_back_the_sample_price_list()
    {
        using var client = _factory.Client();
        var workspace = DemoId;
        var target = _factory.Targets.OpenJsonFile(workspace);
        var before = target.GetSnapshot();

        // 1. Read: a summary with the reader's problems; a warning does not block.
        var importUrl = await ImportSamplePdf(client, workspace);
        var read = await client.GetPage(importUrl);
        Assert.Contains("no-prices", read, StringComparison.Ordinal);
        Assert.Contains("NW 23", read, StringComparison.Ordinal);

        // 2. Review: every kind of item is there, and held changes are never preselected.
        var reviewUrl = await Compare(client, importUrl);
        var review = await client.GetPage(reviewUrl);
        var rows = Rows(review);
        Assert.Equal(29, rows.Count);
        Assert.Equal(5, rows.Count(r => r.Held));
        Assert.All(rows.Where(r => r.Held), r => Assert.False(r.Checked, r.Text));
        Assert.All(rows.Where(r => !r.Held), r => Assert.True(r.Checked, r.Text));
        foreach (var expected in new[] { "data-tab=\"new\"", "data-tab=\"removed\"", "TargetLocked", "PriceJump", "PriceMissing", "Removed" })
        {
            Assert.Contains(expected, review, StringComparison.Ordinal);
        }

        // 3. Apply what was preselected.
        var selected = rows.Where(r => r.Checked).Select(r => new KeyValuePair<string, string>("ids", r.Id)).ToList();
        var applied = await client.Post(reviewUrl, "Apply", selected);
        Assert.Equal($"/w/{workspace}/history", StudioClient.RedirectOf(applied));

        var after = target.GetSnapshot().Items.ToDictionary(i => i.Key);
        Assert.Equal(22001m, after["NW 01"].Prices["A"]);
        Assert.Equal(28500m, after["NW 05"].Prices["B"]); // the held price jump stayed as it was
        Assert.Equal(39151m, after["NW 10"].Prices["A"]); // the locked price too
        Assert.True(after.ContainsKey("NW 30"));           // and the held removal
        Assert.True(after.ContainsKey("NW 13"));           // the new item is unflagged
        var entry = Assert.Single(target.GetJournal());
        Assert.Equal(selected.Count, entry.Changes.Count);
        Assert.StartsWith("studio:", entry.Actor, StringComparison.Ordinal);

        // The review now shows those changes as applied; held ones can still be selected later.
        var reviewed = Rows(await client.GetPage(reviewUrl));
        Assert.All(reviewed.Where(r => selected.Any(s => s.Value == r.Id)), r => Assert.True(r.Disabled && !r.Checked, r.Text));

        // 4. History lists the entry; rolling it back restores the catalog.
        var history = await client.GetPage($"/w/{workspace}/history");
        Assert.Contains(entry.Id, history, StringComparison.Ordinal);
        var rolledBack = await client.Post($"/w/{workspace}/history", "Rollback", [new("journalId", entry.Id)]);
        Assert.Equal($"/w/{workspace}/history", StudioClient.RedirectOf(rolledBack));

        var restored = target.GetSnapshot();
        Assert.Equal(before.Items.Count, restored.Items.Count);
        Assert.All(before.Items.Zip(restored.Items), pair => Assert.True(pair.First.ContentEquals(pair.Second), pair.First.Key));
        Assert.Contains("rolled back by", await client.GetPage($"/w/{workspace}/history"), StringComparison.Ordinal);
        Assert.Contains(entry.Id, await client.GetPage($"/w/{workspace}/history/{entry.Id}"), StringComparison.Ordinal);

        // 5. The rolled-back changes are no longer shown as applied: they start selected again and can be reapplied.
        var reopened = Rows(await client.GetPage(reviewUrl));
        Assert.All(reopened.Where(r => selected.Any(s => s.Value == r.Id)), r => Assert.True(!r.Disabled && r.Checked, r.Text));
        StudioClient.RedirectOf(await client.Post(reviewUrl, "Apply", selected));
        Assert.Equal(22001m, target.GetSnapshot().Items.Single(i => i.Key == "NW 01").Prices["A"]);
    }

    [Fact]
    public async Task A_held_change_is_applied_when_a_person_selects_it_and_a_blocked_one_never()
    {
        using var client = _factory.Client();
        var workspace = DemoId;
        var importUrl = await ImportSamplePdf(client, workspace);
        var reviewUrl = await Compare(client, importUrl);
        var jump = Rows(await client.GetPage(reviewUrl)).Single(r => r.Held && r.Text.Contains("nw 05", StringComparison.Ordinal));

        StudioClient.RedirectOf(await client.Post(reviewUrl, "Apply", [new("ids", jump.Id)]));

        Assert.Equal(35990m, _factory.Targets.OpenJsonFile(workspace).GetSnapshot().Items.Single(i => i.Key == "NW 05").Prices["B"]);

        // The workbook repeats NW 50: its change is blocked, shown disabled, and refused if posted anyway.
        // A clean read is compared at once (duplicate codes block their own changes, not the review).
        var xlsxReview = StudioClient.RedirectOf(await client.Post($"/w/{workspace}", "Sample", [new("sample", "northwind-2026.xlsx")]));
        Assert.EndsWith("/review", xlsxReview, StringComparison.Ordinal);
        var blocked = Rows(await client.GetPage(xlsxReview)).Single(r => r.Text.StartsWith("nw 50", StringComparison.Ordinal));
        Assert.True(blocked.Disabled);
        var refused = await client.Post(xlsxReview, "Apply", [new("ids", blocked.Id)]);
        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.Contains("Blocked change(s) cannot be applied", WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_read_with_errors_cannot_be_compared()
    {
        using var client = _factory.Client();
        var workspace = DemoId;
        var broken = BundledSamples.ReadText("profiles/northwind-pdf.json")
            .Replace("\"name\": \"northwind-seating-pdf\"", "\"name\": \"broken-pdf\"", StringComparison.Ordinal)
            .Replace("\"pattern\": \"^(?<code>NW", "\"pattern\": \"^(?<code>ZZ", StringComparison.Ordinal);
        StudioClient.RedirectOf(await client.Post($"/w/{workspace}/profiles", "Upload", [new("Json", broken)]));
        var profile = _factory.Store.ListProfiles(workspace).Single(p => p.Name == "broken-pdf");

        var importUrl = StudioClient.RedirectOf(await client.PostFile(
            $"/w/{workspace}", "Upload", "file", "northwind-pricelist.pdf", BundledSamples.Read("northwind-pricelist.pdf"), [new("profileId", profile.Id.ToString())]));
        var read = await client.GetPage(importUrl);
        var compare = await client.Post(importUrl, "Compare", [], tokenFrom: $"/w/{workspace}");

        Assert.Contains("layout-mismatch", read, StringComparison.Ordinal);
        Assert.Contains("<button type=\"button\" disabled", read, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, compare.StatusCode);
        Assert.Contains("The read has errors", await compare.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var import = _factory.Store.FindImport(workspace, _factory.Store.ListImports(workspace).Single().Id)!;
        Assert.Null(import.ChangeSetJson);
    }

    [Fact]
    public async Task The_source_preview_renders_the_page_and_boxes_the_row()
    {
        using var client = _factory.Client();
        var workspace = DemoId;
        var importUrl = await ImportSamplePdf(client, workspace);
        var reviewUrl = await Compare(client, importUrl);
        var jump = Rows(await client.GetPage(reviewUrl)).Single(r => r.Held && r.Text.Contains("nw 05", StringComparison.Ordinal));

        var preview = await client.GetPage($"{importUrl}/source?change={jump.Id}");
        var image = ImagePattern().Match(preview);

        Assert.Contains("<rect class=\"highlight\"", preview, StringComparison.Ordinal);
        Assert.Contains("NW 05 Aria task chair, high back", WebUtility.HtmlDecode(preview), StringComparison.Ordinal);
        Assert.True(image.Success, "no page image");
        using var png = await client.Http.GetAsync(image.Groups[1].Value);
        Assert.Equal(HttpStatusCode.OK, png.StatusCode);
        Assert.Equal("image/png", png.Content.Headers.ContentType?.MediaType);
        var bytes = await png.Content.ReadAsByteArrayAsync();
        Assert.Equal(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' }, bytes[..4]);

        // A problem's page and row open the same view, and a store value has no row to show.
        Assert.Contains("<rect class=\"highlight\"", await client.GetPage($"{importUrl}/source?pg=2&row=12"), StringComparison.Ordinal);
        var removal = Rows(await client.GetPage(reviewUrl)).Single(r => r.Text.StartsWith("nw 30", StringComparison.Ordinal));
        Assert.DoesNotContain("<rect class=\"highlight\"", await client.GetPage($"{importUrl}/source?change={removal.Id}"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Profiles_are_validated_on_upload_and_a_pdf_is_inspected_with_line_labels()
    {
        using var client = _factory.Client();
        var workspace = DemoId;
        var profiles = $"/w/{workspace}/profiles";

        var invalid = await client.Post(profiles, "Upload", [new("Json", """{ "kind": "pdf", "version": 1, "name": "x" }""")]);
        Assert.Equal(HttpStatusCode.OK, invalid.StatusCode);
        Assert.Contains("The profile is not valid", await invalid.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var pdfProfile = _factory.Store.ListProfiles(workspace).Single(p => p.Kind == "pdf");
        var inspectUrl = $"{profiles}/{pdfProfile.Id}/inspect";
        var uploaded = StudioClient.RedirectOf(await client.PostFile(inspectUrl, "Upload", "upload", "northwind-pricelist.pdf", BundledSamples.Read("northwind-pricelist.pdf")));
        var pageTwo = WebUtility.HtmlDecode(await client.GetPage(uploaded.Replace("pg=1", "pg=2", StringComparison.Ordinal)));

        Assert.Contains("Page 2 of 2", pageTwo, StringComparison.Ordinal);
        Assert.Contains("NW 12 Bora sofa, 3 seats", pageTwo, StringComparison.Ordinal);
        Assert.Contains("<span class=\"label line-item\">item</span>", pageTwo, StringComparison.Ordinal);
        Assert.Contains("<span class=\"label line-no-price\">no-price</span>", pageTwo, StringComparison.Ordinal);
        Assert.Contains("<b>series</b> BORA", pageTwo, StringComparison.Ordinal); // carried over from page 1
    }

    [GeneratedRegex("<tr data-row data-tab=\"(?<tab>[a-z]+)\" data-held=\"(?<held>[01])\" data-flags=\"[^\"]*\" data-text=\"(?<text>[^\"]*)\"[^>]*>\\s*<td>\\s*<input type=\"checkbox\" name=\"ids\" value=\"(?<id>[0-9a-f]+)\"(?<box>[^>]*)>")]
    private static partial Regex RowPattern();

    [GeneratedRegex("<img src=\"(/w/\\d+/files/\\d+/page/\\d+\\.png)\"")]
    private static partial Regex ImagePattern();
}
