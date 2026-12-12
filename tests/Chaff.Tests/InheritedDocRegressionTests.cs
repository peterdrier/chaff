using System.Collections.Immutable;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace Chaff.Tests;

public class InheritedDocRegressionTests
{
    // A literal XML reader loses <summary>. An inheriting reader can get a different contract.
    private const string Contract = """
        interface I {
            /// <summary>Local cache.</summary>
            int Get();
        }

        """;
    private const string Copy = """
        class C : I {
            /// <summary>Local cache.</summary>
            public int Get() => 1;
        }
        """;
    private const string Partial = """
        partial class Parent {
            /// <summary>Local cache.</summary>
            public virtual partial int Get();
            /// <summary>Remote database.</summary>
            public virtual partial int Get() => 0;
        }
        class C : Parent {
            /// <summary>Local cache.</summary>
            public override int Get() => 1;
        }
        """;
    // In the other build the same summary belongs to a string literal.
    private const string Conditional = """
        #if TEMPLATE
        class C { public string Text => @"
        #else
        class C : I {
        #endif
            /// <summary>Local cache.</summary>
        #if TEMPLATE
            ";
        #else
            public int Get() => 1;
        #endif
        }
        """;

    [Theory]
    [InlineData(Contract + Copy)]
    [InlineData(Partial)]
    [InlineData(Contract + Conditional)]
    public async Task MatchingLineMustNotAuthorizeAnEdit(string source)
    {
        using var workspace = new AdhocWorkspace();
        var project = workspace.AddProject("Regression", LanguageNames.CSharp)
            .WithCompilationOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .AddMetadataReference(MetadataReference.CreateFromFile(typeof(object).Assembly.Location));
        var doc = project.AddDocument("Source.cs", SourceText.From(source));
        var compilation = (await doc.Project.GetCompilationAsync())!;
        Assert.DoesNotContain(compilation.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        var analyzers = ImmutableArray.Create<DiagnosticAnalyzer>(new RewrittenInheritedDocAnalyzer());
        var diagnostic = Assert.Single(await compilation.WithAnalyzers(analyzers).GetAnalyzerDiagnosticsAsync());
        Assert.Equal("SLOP0002", diagnostic.Id);

        var actions = new List<CodeAction>();
        var context = new CodeFixContext(doc, diagnostic, (action, _) => actions.Add(action), CancellationToken.None);
        foreach (var type in Assembly.Load("Chaff.CodeFixes").GetTypes()
            .Where(t => !t.IsAbstract && typeof(CodeFixProvider).IsAssignableFrom(t)))
        {
            var provider = (CodeFixProvider)Activator.CreateInstance(type)!;
            if (provider.FixableDiagnosticIds.Contains(diagnostic.Id))
                await provider.RegisterCodeFixesAsync(context);
        }
        Assert.Empty(actions);
    }
}
