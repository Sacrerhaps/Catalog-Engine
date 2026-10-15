using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CatalogEngine.Connectors.Contract;
using CatalogEngine.Tests.Support;

namespace CatalogEngine.Tests.Connectors;

/// <summary>The value rules, and the agreement between the document, the OpenAPI file and the wire types.</summary>
public partial class TargetContractTests
{
    private static readonly string Markdown = File.ReadAllText(RepoPaths.Combine("docs", "target-api-v1.md"));
    private static readonly JsonNode OpenApi = JsonNode.Parse(File.ReadAllText(RepoPaths.Combine("docs", "target-api-v1.openapi.json")))!;

    [Theory]
    [InlineData("0", true)]
    [InlineData("310", true)]
    [InlineData("310.5", true)]
    [InlineData("22001.0000000001", true)]
    [InlineData("1,5", false)]
    [InlineData("-1", false)]
    [InlineData("+1", false)]
    [InlineData("1e3", false)]
    [InlineData("1.", false)]
    [InlineData(".5", false)]
    [InlineData(" 1", false)]
    [InlineData("1\n", false)]
    [InlineData("1 000", false)]
    [InlineData("1.00000000001", false)]
    [InlineData("1234567890123456789", false)]
    [InlineData("", false)]
    public void Money_follows_the_grammar(string text, bool valid) => Assert.Equal(valid, TargetValues.IsMoney(text));

    [Fact]
    public void Prices_compare_as_amounts_and_everything_else_as_text()
    {
        Assert.True(TargetValues.ValuesEqual("price:List", "310", "310.00"));
        Assert.False(TargetValues.ValuesEqual("price:List", "310", "310.01"));
        Assert.False(TargetValues.ValuesEqual("price:List", "310", null));
        Assert.True(TargetValues.ValuesEqual("name", null, null));
        Assert.False(TargetValues.ValuesEqual("attr:Size", "10", "10.0"));
        Assert.False(TargetValues.ValuesEqual("name", "Aria", "aria"));
    }

    [Theory]
    [InlineData("item", true)]
    [InlineData("active", true)]
    [InlineData("price:List", true)]
    [InlineData("attr:Color", true)]
    [InlineData("price:", false)]
    [InlineData("price:*", false)]
    [InlineData("attr: Color", false)]
    [InlineData("colour", false)]
    [InlineData("Name", false)]
    public void Field_paths_are_exact(string field, bool valid) => Assert.Equal(valid, TargetValues.IsValidField(field));

    [Theory]
    [InlineData("NW 01", true)]
    [InlineData("NW-01/A", true)]
    [InlineData(" NW 01", false)]
    [InlineData("NW 01 ", false)]
    [InlineData("NW\t01", false)]
    [InlineData("", false)]
    public void Keys_have_no_control_characters_or_outer_space(string key, bool valid) => Assert.Equal(valid, TargetValues.IsValidKey(key));

    [Fact]
    public void Every_json_example_in_the_document_is_valid()
    {
        var blocks = JsonBlocks().Matches(Markdown).Select(m => m.Groups[1].Value).ToList();
        Assert.True(blocks.Count >= 5, $"expected the document's JSON examples, found {blocks.Count}");

        foreach (var block in blocks)
        {
            if (block.Contains("\"changeSetId\"", StringComparison.Ordinal) && block.Contains("\"changes\"", StringComparison.Ordinal))
            {
                Assert.Empty(TargetValues.Validate(TargetApiJson.Deserialize<TargetChangeSet>(block)));
            }
            else if (block.Contains("\"receiptId\"", StringComparison.Ordinal))
            {
                TargetApiJson.Deserialize<TargetReceipt>(block);
            }
            else if (block.Contains("\"conflicts\"", StringComparison.Ordinal))
            {
                Assert.Equal(2, TargetApiJson.Deserialize<TargetProblem>(block).Conflicts!.Count);
            }
            else if (block.Contains("\"items\"", StringComparison.Ordinal))
            {
                Assert.Empty(TargetValues.Validate(TargetApiJson.Deserialize<TargetSnapshot>(block)));
            }
            else
            {
                var item = TargetApiJson.Deserialize<TargetItem>(block);
                Assert.Empty(TargetValues.Validate(new TargetSnapshot { Etag = "1", Items = [item] }));
            }
        }
    }

    [Theory]
    [InlineData(typeof(TargetItem), "Item")]
    [InlineData(typeof(TargetSnapshot), "Snapshot")]
    [InlineData(typeof(NewTargetItem), "NewItem")]
    [InlineData(typeof(TargetChange), "Change")]
    [InlineData(typeof(TargetChangeSet), "ChangeSet")]
    [InlineData(typeof(TargetReceipt), "Receipt")]
    [InlineData(typeof(TargetConflict), "Conflict")]
    [InlineData(typeof(TargetRequestError), "RequestError")]
    [InlineData(typeof(TargetProblem), "Problem")]
    [InlineData(typeof(TargetHealth), "Health")]
    public void The_openapi_schemas_match_the_wire_types(Type type, string schemaName)
    {
        var schema = OpenApi["components"]!["schemas"]![schemaName]!;
        var info = TargetApiJson.Options.GetTypeInfo(type);

        var properties = info.Properties.Select(p => p.Name).Order(StringComparer.Ordinal);
        var documented = schema["properties"]!.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal);
        Assert.Equal(documented, properties);

        var required = info.Properties.Where(p => p.IsRequired).Select(p => p.Name).Order(StringComparer.Ordinal);
        var documentedRequired = (schema["required"]?.AsArray().Select(n => n!.GetValue<string>()) ?? []).Order(StringComparer.Ordinal);
        Assert.Equal(documentedRequired, required);
    }

    [Fact]
    public void The_openapi_file_names_the_same_endpoints_codes_and_patterns()
    {
        Assert.Equal(["/snapshot", "/changes", "/health"], OpenApi["paths"]!.AsObject().Select(p => p.Key));
        var codes = OpenApi["components"]!["schemas"]!["Problem"]!["properties"]!["code"]!["enum"]!.AsArray().Select(n => n!.GetValue<string>());
        var constants = typeof(TargetApi.ProblemCodes).GetFields().Select(f => (string)f.GetRawConstantValue()!);
        Assert.Equal(constants.Order(StringComparer.Ordinal), codes.Order(StringComparer.Ordinal));

        var money = OpenApi["components"]!["schemas"]!["Money"]!["pattern"]!.GetValue<string>();
        Assert.Contains(money, Markdown, StringComparison.Ordinal);
        foreach (var code in constants)
        {
            Assert.Contains($"`{code}`", Markdown, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_wire_format_is_camel_case_with_money_as_strings()
    {
        var json = TargetApiJson.Serialize(new TargetChangeSet
        {
            ChangeSetId = "cs-1",
            Actor = "alice",
            Changes = [TargetChange.Create("c1", "NW 03", new NewTargetItem { Code = "NW-03", Currency = "USD", Prices = new Dictionary<string, string> { ["List"] = "120" } })],
        });

        Assert.Equal(
            """{"changeSetId":"cs-1","actor":"alice","changes":[{"id":"c1","key":"NW 03","field":"item","item":{"code":"NW-03","attributes":{},"prices":{"List":"120"},"currency":"USD"}}]}""",
            json);
        Assert.Throws<JsonException>(() => TargetApiJson.Deserialize<TargetItem>("""{"key":"A","code":"A","currency":"USD","active":true,"prices":{"List":120}}"""));
    }

    [Fact]
    public void Change_set_validation_reports_every_problem_with_its_change()
    {
        var errors = TargetValues.Validate(new TargetChangeSet
        {
            ChangeSetId = "cs 1",
            Actor = "alice",
            Changes =
            [
                TargetChange.Set("c1", "NW 01", "price:List", "310", "310.0"),
                TargetChange.Set("c1", "NW 01", "code", "NW-01", null),
                TargetChange.Set("c3", "NW 01", "active", "true", "no"),
            ],
        });

        Assert.Contains(errors, e => e.ChangeId is null && e.Message.Contains("changeSetId", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.ChangeId == "c1" && e.Message.Contains("old equals new", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.ChangeId == "c1" && e.Message.Contains("used by another change", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.ChangeId == "c1" && e.Message.Contains("not a valid value of code", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.ChangeId == "c3" && e.Message.Contains("not a valid value of active", StringComparison.Ordinal));
    }

    [GeneratedRegex("```json\\n(.*?)```", RegexOptions.Singleline)]
    private static partial Regex JsonBlocks();
}
