using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Chaff;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class RewrittenInheritedDocAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "SLOP0002";
    internal const string CoveredByBaseProperty = "CoveredByBase";

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "Override or interface implementation rewrites its documentation",
        messageFormat: "'{0}' repeats the documentation of the member it overrides or implements; use <inheritdoc /> instead",
        category: "Chaff.Comments",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinks.For(DiagnosticId),
        description: "An override or interface implementation whose doc comment paraphrases one documented source member using its words in order. " +
            "The fix replaces an identical single-line plain-text summary from the sole source base with <inheritdoc />.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var words = new DocWordCache();
            start.RegisterSymbolAction(c => Analyze(c, words), SymbolKind.Method, SymbolKind.Property, SymbolKind.Event);
        });
    }

    private static void Analyze(SymbolAnalysisContext context, DocWordCache words)
    {
        var symbol = context.Symbol;
        foreach (var declaration in DocComments.Declarations(symbol, context.CancellationToken))
        {
            // Every event in a field declaration shares the text, but only the first symbol was checked.
            if (declaration is EventFieldDeclarationSyntax { Declaration.Variables.Count: > 1 }
                || DocComments.Find(declaration, context.CancellationToken) is not { } block
                || !InheritedDocs.Reports(symbol, block.Text, words, context.CancellationToken, out var baseTexts))
                continue;

            var properties = InheritedDocs.IsCoveredByBase(block.Text, baseTexts)
                ? ImmutableDictionary<string, string?>.Empty.Add(CoveredByBaseProperty, "true")
                : ImmutableDictionary<string, string?>.Empty;

            context.ReportDiagnostic(Diagnostic.Create(Rule, Location.Create(declaration.SyntaxTree, block.Span), properties, symbol.Name));
        }
    }
}
