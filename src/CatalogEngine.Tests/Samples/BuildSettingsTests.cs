using System.Xml.Linq;
using CatalogEngine.Tests.Support;

namespace CatalogEngine.Tests.Samples;

/// <summary>Repository build settings that protect what gets published.</summary>
public class BuildSettingsTests
{
    [Fact]
    public void Release_builds_map_local_paths_out_of_the_published_dlls()
    {
        // Without it, every packed DLL names the .pdb under the packer's home directory (/Users/<name>/...).
        // Verified by packing with `dotnet pack -c Release` and scanning the DLLs for the workstation path.
        var props = XDocument.Load(RepoPaths.Combine("Directory.Build.props"));
        var setting = Assert.Single(props.Descendants("ContinuousIntegrationBuild"));

        Assert.Equal("true", setting.Value);
        Assert.Equal("'$(Configuration)' == 'Release'", setting.Attribute("Condition")?.Value);
        Assert.Equal("true", Assert.Single(props.Descendants("Deterministic")).Value);
    }
}
