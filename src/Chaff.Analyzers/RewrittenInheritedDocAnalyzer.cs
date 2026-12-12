using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Chaff;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class RewrittenInheritedDocAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "SLOP0002";

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "Override or interface implementation rewrites its documentation",
        messageFormat: "'{0}' repeats the documentation of the member it overrides or implements",
        category: "Chaff.Comments",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinks.For(DiagnosticId),
        description: "An override or interface implementation whose doc comment paraphrases one documented source member using its words in order. " +
            "Review the emitted XML and all build configurations before replacing the summary by hand.");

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
        foreach (var declaration in DocComments.Declarations(symbol, context.CancellationToken))
        {
            if (DocComments.Find(declaration, context.CancellationToken) is not { } block
                || !InheritedDocs.Reports(symbol, block.Text, context.CancellationToken))
                continue;

            context.ReportDiagnostic(Diagnostic.Create(Rule, Location.Create(declaration.SyntaxTree, block.Span), symbol.Name));
        }
    }
}
