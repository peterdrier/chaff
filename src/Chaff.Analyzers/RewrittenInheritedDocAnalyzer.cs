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
        messageFormat: "'{0}' overrides or implements a member; inherit its documentation instead of rewriting it",
        category: "Chaff.Comments",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinks.For(DiagnosticId),
        description: "An override or interface implementation with a doc comment that has no <inheritdoc>, where the base member is documented. " +
            "The fix (replace with <inheritdoc />) is offered only when every element of the block restates the declaration or uses only words the base's matching element already has, so no information is lost. " +
            "Builds that do not load XML docs for referenced assemblies (csc) report against metadata bases without checking them; the IDE and dotnet format check.");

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
        if (!InheritedDocs.ShouldInherit(symbol, context.Compilation, context.CancellationToken, out var baseTexts))
            return;

        foreach (var declaration in DocComments.Declarations(symbol, context.CancellationToken))
        {
            if (DocComments.Find(declaration, context.CancellationToken) is not { } block || block.Text.Contains("<inheritdoc"))
                continue;

            // The fix replaces the block, so it is offered only when the base already says everything the block does.
            var properties = InheritedDocs.IsCoveredByBase(symbol, block.Text, baseTexts)
                ? ImmutableDictionary<string, string?>.Empty.Add(CoveredByBaseProperty, "true")
                : ImmutableDictionary<string, string?>.Empty;

            context.ReportDiagnostic(Diagnostic.Create(Rule, Location.Create(declaration.SyntaxTree, block.Span), properties, symbol.Name));
        }
    }
}
