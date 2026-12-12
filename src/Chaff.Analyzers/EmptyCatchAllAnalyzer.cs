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
        title: "Empty catch-all block",
        messageFormat: "This catch silently swallows every exception; catch the specific exception you expect, or let it propagate",
        category: "Chaff.ErrorHandling",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinks.For(DiagnosticId),
        description: "A bare 'catch { }' or 'catch (Exception) { }' with no 'when' filter, no statements and no comment. " +
            "Specific exception types, filtered catches and commented bodies are left alone. There is no fix: what to catch is the author's call.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var exceptionType = start.Compilation.GetTypeByMetadataName("System.Exception");
            start.RegisterSyntaxNodeAction(node => AnalyzeCatch(node, exceptionType), SyntaxKind.CatchClause);
        });
    }

    private static void AnalyzeCatch(SyntaxNodeAnalysisContext context, INamedTypeSymbol? exceptionType)
    {
        var catchClause = (CatchClauseSyntax)context.Node;
        var block = catchClause.Block;
        if (catchClause.Filter is not null
            || !block.Statements.All(statement => statement is EmptyStatementSyntax)
            || block.OpenBraceToken.IsMissing
            || block.CloseBraceToken.IsMissing
            || !OnlyWhitespaceInside(block)
            || HasAdjacentCommentAbove(catchClause.CatchKeyword.LeadingTrivia)
            || HasComment(block.CloseBraceToken.TrailingTrivia))
            return;

        if (catchClause.Declaration is { } declaration)
        {
            if (exceptionType is null
                || !SymbolEqualityComparer.Default.Equals(
                    context.SemanticModel.GetTypeInfo(declaration.Type, context.CancellationToken).Type, exceptionType))
                return;
        }

        context.ReportDiagnostic(Diagnostic.Create(Rule, catchClause.CatchKeyword.GetLocation()));
    }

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
