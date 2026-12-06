using System.Collections.Immutable;
using System.Linq;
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
        messageFormat: "'{0}' overrides or implements a member; inherit its documentation instead of rewriting it",
        category: "Chaff.Comments",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: "An override or interface implementation with a doc comment that has no <inheritdoc>.");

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
        if (!symbol.IsOverride && !ImplementsInterfaceMember(symbol))
            return;

        foreach (var declaration in DocComments.Declarations(symbol, context.CancellationToken))
        {
            if (DocComments.Find(declaration, context.CancellationToken) is { } block && !block.Text.Contains("<inheritdoc"))
                context.ReportDiagnostic(Diagnostic.Create(Rule, Location.Create(declaration.SyntaxTree, block.Span), symbol.Name));
        }
    }

    private static bool ImplementsInterfaceMember(ISymbol symbol)
    {
        var explicitly = symbol switch
        {
            IMethodSymbol method => method.ExplicitInterfaceImplementations.Length > 0,
            IPropertySymbol property => property.ExplicitInterfaceImplementations.Length > 0,
            IEventSymbol @event => @event.ExplicitInterfaceImplementations.Length > 0,
            _ => false,
        };
        if (explicitly)
            return true;

        var type = symbol.ContainingType;
        return type is not null && type.AllInterfaces
            .SelectMany(i => i.GetMembers(symbol.Name))
            .Any(member => SymbolEqualityComparer.Default.Equals(type.FindImplementationForInterfaceMember(member), symbol));
    }
}
