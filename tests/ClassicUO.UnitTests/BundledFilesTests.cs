using System;
using System.IO;
using System.Text.Json;
using ClassicUO.Game.Managers.SpellVisualRange;
using Xunit;

namespace ClassicUO.UnitTests;

public sealed class BundledFilesTests
{
    [Fact]
    public void OfflineRefreshUsesEmbeddedResourcesAndLeavesPlayerScriptsAlone()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            string scripts = Path.Combine(root.FullName, "LegionScripts");
            global::ClassicUO.LegionScripting.LegionScripting.InstallApiStub(scripts);
            string api = Path.Combine(scripts, "API.py");
            string expected = File.ReadAllText(api);
            Assert.Contains("def SysMsg(", expected);
            Assert.Contains(ClientBranding.REPOSITORY_URL, expected);
            File.WriteAllText(api, "old");
            File.WriteAllText(Path.Combine(scripts, "mine.py"), "pass");
            global::ClassicUO.LegionScripting.LegionScripting.InstallApiStub(scripts);
            Assert.Equal(expected, File.ReadAllText(api));
            Assert.Equal("pass", File.ReadAllText(Path.Combine(scripts, "mine.py")));
            using var defaults = JsonDocument.Parse(SpellVisualRangeManager.ReadBundledConfig());
            Assert.True(defaults.RootElement.GetArrayLength() > 0);
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public void DistributionIncludesOriginalLicense()
    {
        string license = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "LICENSE.md"));
        Assert.Contains("Copyright (c) 2025, andreakarasho", license);
        Assert.Contains("Redistributions in binary form", license);
        Assert.Contains("THIS SOFTWARE IS PROVIDED", license);
    }
}
