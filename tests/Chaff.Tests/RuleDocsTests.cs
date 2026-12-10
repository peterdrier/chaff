using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Chaff.Tests;

/// <summary>Every rule ships with a help link and a rule page, so a diagnostic always explains itself.</summary>
public class RuleDocsTests
{
    public static TheoryData<string, string?> Descriptors()
    {
        var data = new TheoryData<string, string?>();
        foreach (var descriptor in AllDescriptors())
            data.Add(descriptor.Id, descriptor.HelpLinkUri);

        return data;
    }

    internal static IEnumerable<DiagnosticDescriptor> AllDescriptors() =>
        typeof(RedundantDocAnalyzer).Assembly.GetTypes()
            .Where(type => !type.IsAbstract && typeof(DiagnosticAnalyzer).IsAssignableFrom(type))
            .SelectMany(type => ((DiagnosticAnalyzer)Activator.CreateInstance(type)!).SupportedDiagnostics);

    [Theory]
    [MemberData(nameof(Descriptors))]
    public void EveryRule_HasHelpLinkAndRulePage(string id, string? helpLink)
    {
        Assert.Equal($"https://github.com/peterdrier/chaff/blob/main/docs/rules/{id}.md", helpLink);

        var page = Path.Combine(RepoRoot(), "docs", "rules", id + ".md");
        Assert.True(File.Exists(page), $"Missing rule page {page}");

        var text = File.ReadAllText(page);
        Assert.StartsWith($"# {id}:", text);
        var firstParagraph = File.ReadAllLines(page).Skip(1).First(line => line.Trim().Length > 0);
        Assert.StartsWith("**Intent:** ", firstParagraph);
        Assert.Contains("Code fix", text);

        var readme = File.ReadAllText(Path.Combine(RepoRoot(), "README.md"));
        Assert.Contains($"[{id}]", readme);
    }

    [Fact]
    public void OnlyTheInheritedDocumentationRuleOffersAnAutofix()
    {
        var fixableIds = typeof(RewrittenInheritedDocCodeFix).Assembly.GetTypes()
            .Where(type => !type.IsAbstract && typeof(CodeFixProvider).IsAssignableFrom(type))
            .SelectMany(type => ((CodeFixProvider)Activator.CreateInstance(type)!).FixableDiagnosticIds);
        Assert.Equal(new[] { RewrittenInheritedDocAnalyzer.DiagnosticId }, fixableIds);
    }

    internal static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Chaff.slnx")))
                return dir.FullName;
        }

        throw new InvalidOperationException("Chaff.slnx not found above " + AppContext.BaseDirectory);
    }
}
