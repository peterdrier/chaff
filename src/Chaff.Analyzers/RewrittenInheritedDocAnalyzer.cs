using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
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
        description: "An override or interface implementation whose doc comment only paraphrases the documented base member declared in this compilation: every word is filler, a word of the declaration, or a word of the base docs. " +
            "A doc that adds an implementation-specific fact is not reported. " +
            "The fix (replace with <inheritdoc />) is offered only when every element matches the base's same element, and never for a block with <remarks>, <exception> or <example>.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSymbolAction(Analyze, SymbolKind.Method, SymbolKind.Property, SymbolKind.Event);
    }

    private static void Analyze(SymbolAnalysisContext context)
    {
        var symbol = context.Symbol;
        if (!InheritedDocs.ShouldInherit(symbol, context.CancellationToken, out _))
            return;

        foreach (var declaration in DocComments.Declarations(symbol, context.CancellationToken))
        {
            if (DocComments.Find(declaration, context.CancellationToken) is not { } block
                || !InheritedDocs.Reports(symbol, block.Text, context.CancellationToken, out var baseTexts))
                continue;

            // The fix replaces the block, so it is offered only when each element is matched by the base's same element.
            var properties = InheritedDocs.IsCoveredByBase(symbol, block.Text, baseTexts)
                ? ImmutableDictionary<string, string?>.Empty.Add(CoveredByBaseProperty, "true")
                : ImmutableDictionary<string, string?>.Empty;

            context.ReportDiagnostic(Diagnostic.Create(Rule, Location.Create(declaration.SyntaxTree, block.Span), properties, symbol.Name));
        }
    }
}
