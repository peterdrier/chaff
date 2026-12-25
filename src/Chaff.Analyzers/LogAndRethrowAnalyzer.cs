using System;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Chaff;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class LogAndRethrowAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "SLOP0014";

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "Catch block only logs the exception and rethrows it",
        messageFormat: "This catch only logs '{0}' and rethrows, so it is logged twice; delete this catch, or log identifiers only this level knows",
        category: "Chaff.Logging",
        defaultSeverity: DiagnosticSeverity.Info,
        // Off by default: a log-and-rethrow is sometimes kept on purpose, for a breakpoint or a stack trace at this level.
        isEnabledByDefault: false,
        helpLinkUri: HelpLinks.For(DiagnosticId),
        description: "A catch block whose whole body is ILogger.Log*(caughtException, message, args...) followed by a bare 'throw;', " +
            "where the message is a constant or the exception's own Message and every structured argument is a compile-time constant (nameof, literals). " +
            "The exception is logged twice and the message adds nothing. Disabled by default; there is no fix.");

    private static readonly ImmutableHashSet<string> LogMethods = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "LogTrace",
        "LogDebug",
        "LogInformation",
        "LogWarning",
        "LogError",
        "LogCritical");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(AnalyzeCatch, SyntaxKind.CatchClause);
    }

    private static void AnalyzeCatch(SyntaxNodeAnalysisContext context)
    {
        var catchClause = (CatchClauseSyntax)context.Node;

        // Syntax first: exactly `Log*(ex, message, constants...); throw;` with ex the caught variable.
        if (catchClause.Declaration?.Identifier is not { } caught || caught.ValueText.Length == 0)
            return;

        var statements = catchClause.Block.Statements;
        if (statements.Count != 2
            || statements[1] is not ThrowStatementSyntax { Expression: null }
            || statements[0] is not ExpressionStatementSyntax { Expression: InvocationExpressionSyntax invocation }
            || invocation.Expression is not MemberAccessExpressionSyntax member
            || !LogMethods.Contains(member.Name.Identifier.ValueText))
            return;

        var arguments = invocation.ArgumentList.Arguments;
        if (arguments.Count < 2
            || arguments[0].Expression is not IdentifierNameSyntax exceptionArgument
            || exceptionArgument.Identifier.ValueText != caught.ValueText)
            return;

        // The message is a constant, or the caught exception's own Message, which the logged exception already carries.
        var model = context.SemanticModel;
        var messageArgument = arguments[1].Expression;
        var isOwnMessage = messageArgument is MemberAccessExpressionSyntax
        {
            Expression: IdentifierNameSyntax { Identifier.ValueText: var owner },
            Name.Identifier.ValueText: "Message",
        } && owner == caught.ValueText;
        if (!isOwnMessage
            && model.GetConstantValue(messageArgument, context.CancellationToken) is not { HasValue: true, Value: string })
            return;

        // Structured values that are compile-time constants ("Failed in {Method}", nameof(Run)) add no runtime context.
        for (var i = 2; i < arguments.Count; i++)
        {
            if (!model.GetConstantValue(arguments[i].Expression, context.CancellationToken).HasValue)
                return;
        }

        // Then semantics: it really is Microsoft.Extensions.Logging's extension on ILogger.
        if (model.GetSymbolInfo(invocation, context.CancellationToken).Symbol is not IMethodSymbol method
            || method.ContainingType is not { Name: "LoggerExtensions" } extensions
            || !SymbolNames.IsNamespace(extensions.ContainingNamespace, "Microsoft.Extensions.Logging"))
            return;

        context.ReportDiagnostic(Diagnostic.Create(Rule, catchClause.CatchKeyword.GetLocation(), caught.ValueText));
    }
}
