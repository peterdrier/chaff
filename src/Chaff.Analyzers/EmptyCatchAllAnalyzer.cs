using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Chaff;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class EmptyCatchAllAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "SLOP0015";

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "Catch-all that handles nothing",
        messageFormat: "This catch swallows every exception; catch the one you expect, or let it propagate. If best-effort is intended, comment which failure and why.",
        category: "Chaff.ErrorHandling",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinks.For(DiagnosticId),
        description: "A bare catch, 'catch (Exception)' or 'catch (SystemException)' with no 'when' filter other than 'when (true)', " +
            "no comment, and a body that is empty or only returns without a value or discards the exception. " +
            "Specific exception types, filtered catches and commented bodies are left alone. There is no fix: what to catch is the author's call.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var catchAllTypes = new[] { "System.Exception", "System.SystemException" }
                .Select(start.Compilation.GetTypeByMetadataName)
                .OfType<INamedTypeSymbol>()
                .ToImmutableArray();
            start.RegisterSyntaxNodeAction(node => AnalyzeCatch(node, catchAllTypes), SyntaxKind.CatchClause);
        });
    }

    private static void AnalyzeCatch(SyntaxNodeAnalysisContext context, ImmutableArray<INamedTypeSymbol> catchAllTypes)
    {
        var catchClause = (CatchClauseSyntax)context.Node;
        var block = catchClause.Block;
        if (!block.Statements.All(statement => HandlesNothing(context, statement, catchClause.Declaration))
            || block.OpenBraceToken.IsMissing
            || block.CloseBraceToken.IsMissing
            || !OnlyWhitespaceInside(block)
            || HasAdjacentCommentAbove(catchClause.CatchKeyword.LeadingTrivia)
            || HasComment(block.CloseBraceToken.TrailingTrivia)
            || (catchClause.Filter is { } filter
                && context.SemanticModel.GetConstantValue(filter.FilterExpression, context.CancellationToken).Value is not true))
            return;

        if (catchClause.Declaration is { } declaration)
        {
            var caught = context.SemanticModel.GetTypeInfo(declaration.Type, context.CancellationToken).Type;
            if (!catchAllTypes.Any(type => SymbolEqualityComparer.Default.Equals(caught, type)))
                return;
        }

        context.ReportDiagnostic(Diagnostic.Create(Rule, catchClause.CatchKeyword.GetLocation()));
    }

    // `;`, `return;` and `_ = ex;`. A variable or field really named `_` is a store, not a discard.
    private static bool HandlesNothing(SyntaxNodeAnalysisContext context, StatementSyntax statement, CatchDeclarationSyntax? declaration) =>
        statement switch
        {
            EmptyStatementSyntax => true,
            ReturnStatementSyntax { Expression: null } => true,
            ExpressionStatementSyntax
            {
                Expression: AssignmentExpressionSyntax
                {
                    RawKind: (int)SyntaxKind.SimpleAssignmentExpression,
                    Left: IdentifierNameSyntax { Identifier.ValueText: "_" } left,
                    Right: IdentifierNameSyntax right,
                },
            } => right.Identifier.ValueText == declaration?.Identifier.ValueText
                && context.SemanticModel.GetSymbolInfo(left, context.CancellationToken).Symbol is null or IDiscardSymbol,
            _ => false,
        };

    // A comment explains the swallow; a directive or disabled text means the body is not empty in every build.
    private static bool OnlyWhitespaceInside(BlockSyntax block)
    {
        var start = block.OpenBraceToken.Span.End;
        var end = block.CloseBraceToken.SpanStart;
        foreach (var item in block.DescendantTrivia())
        {
            if (item.SpanStart >= start && item.Span.End <= end
                && !item.IsKind(SyntaxKind.WhitespaceTrivia) && !item.IsKind(SyntaxKind.EndOfLineTrivia))
                return false;
        }

        return true;
    }

    private static bool HasAdjacentCommentAbove(SyntaxTriviaList trivia)
    {
        var lineBreaks = 0;
        for (var i = trivia.Count - 1; i >= 0; i--)
        {
            var item = trivia[i];
            if (item.IsKind(SyntaxKind.WhitespaceTrivia))
                continue;
            if (item.IsKind(SyntaxKind.EndOfLineTrivia) && ++lineBreaks == 1)
                continue;

            return item.IsKind(SyntaxKind.SingleLineCommentTrivia) || item.IsKind(SyntaxKind.MultiLineCommentTrivia);
        }

        return false;
    }

    private static bool HasComment(SyntaxTriviaList trivia)
    {
        foreach (var item in trivia)
        {
            if (item.IsKind(SyntaxKind.SingleLineCommentTrivia) || item.IsKind(SyntaxKind.MultiLineCommentTrivia))
                return true;
        }

        return false;
    }
}
