using Xunit;

namespace Chaff.Tests;

/// <summary>The ChaffPreset .globalconfig files name every rule, so a new rule cannot miss a preset.</summary>
public class PresetTests
{
    private static readonly string BuildDir = Path.Combine(RuleDocsTests.RepoRoot(), "src", "Chaff.CodeFixes", "buildTransitive");

    [Theory]
    [InlineData("warn", "warning", false)]
    [InlineData("strict", "warning", true)]
    [InlineData("error", "error", false)]
    public void Preset_SetsEveryRule(string preset, string severity, bool includesOptInRules)
    {
        var lines = File.ReadAllLines(Path.Combine(BuildDir, "config", preset + ".globalconfig"))
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith('#'))
            .ToArray();

        var expected = new[] { "is_global = true", "global_level = -100" }.Concat(
            RuleDocsTests.AllDescriptors()
                .Where(descriptor => includesOptInRules || descriptor.IsEnabledByDefault)
                .Select(descriptor => descriptor.Id)
                .Distinct()
                .OrderBy(id => id, StringComparer.Ordinal)
                .Select(id => $"dotnet_diagnostic.{id}.severity = {severity}"));
        Assert.Equal(expected, lines);
        Assert.Contains($"'{preset}'", File.ReadAllText(Path.Combine(BuildDir, "Chaff.props")));
    }

    [Fact]
    public void EveryPresetFile_IsTested()
    {
        var presets = Directory.GetFiles(Path.Combine(BuildDir, "config"))
            .Select(Path.GetFileName)
            .OrderBy(name => name, StringComparer.Ordinal);
        Assert.Equal(new[] { "error.globalconfig", "strict.globalconfig", "warn.globalconfig" }, presets);
    }
}
