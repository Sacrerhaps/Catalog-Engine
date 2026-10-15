using System.Globalization;
using CatalogEngine.Profiles;

namespace CatalogEngine.Tests.Profiles;

public class TextTransformsTests
{
    [Fact]
    public void Transforms_apply_in_order()
    {
        Assert.Equal("ARIA TASK CHAIR", TextTransforms.Apply("  aria   task\tchair ", ["collapse-spaces", "trim", "uppercase"]));
        Assert.Equal("aria", TextTransforms.Apply("ARIA", ["LOWERCASE"]));
        Assert.Null(TextTransforms.Apply(null, ["trim"]));
        Assert.Throws<ArgumentException>(() => TextTransforms.Apply("x", ["shout"]));
    }

    [Fact]
    public void Case_transforms_respect_the_profile_culture()
    {
        Assert.Equal("İSKELE", TextTransforms.Apply("iskele", ["uppercase"], CultureInfo.GetCultureInfo("tr-TR")));
        Assert.Equal("ISKELE", TextTransforms.Apply("iskele", ["uppercase"]));
    }

    [Fact]
    public void Profile_transforms_combine_wildcard_and_field_rules()
    {
        var profile = ProfileLoader.Parse("""
            { "kind": "tabular", "name": "t", "currency": "TRY", "culture": "tr-TR",
              "transforms": { "*": ["trim"], "name": ["uppercase"] },
              "columns": { "code": "C", "prices": { "List": "P" } } }
            """);

        Assert.Equal("ŞEZLONG İSKELE", TextTransforms.Apply(profile, "name", "  şezlong iskele "));
        Assert.Equal("şezlong", TextTransforms.Apply(profile, "series", " şezlong "));
        Assert.True(TextTransforms.IsKnown("Collapse-Spaces"));
        Assert.False(TextTransforms.IsKnown(null));
    }
}
