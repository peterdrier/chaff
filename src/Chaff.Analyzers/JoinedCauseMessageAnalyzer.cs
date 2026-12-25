using System;
using System.Collections.Immutable;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Chaff;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class JoinedCauseMessageAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "SLOP0010";

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "Failure message joins multiple causes with 'or'",
        messageFormat: "Failure message joins causes with '{0}'; check each separately and report the one that failed. Do not just drop the cause.",
        category: "Chaff.Messages",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinks.For(DiagnosticId),
        description: "Exception and error log messages that say 'invalid or expired', 'missing/corrupt' or 'not found or unauthorized' hide which check actually failed.");

    private const string FailureTerm = @"(?:invalid|expired|missing|not\s+found|not\s+valid|no\s+longer\s+valid|unauthorized|forbidden|disabled|closed|corrupt(?:ed)?|unknown|failed|malformed|revoked|denied|does\s+not\s+exist)";

    // Two failure terms joined by "or" or "/": "invalid or expired", "missing/corrupt", "not valid or has expired".
    private static readonly Regex JoinedCause = new(
        $@"\b{FailureTerm}(?:\s+or\s+|\s*/\s*)(?:(?:is|was|has|been|already)\s+)?{FailureTerm}\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly ImmutableHashSet<string> ErrorLogMethods = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "LogError",
        "LogWarning",
        "LogCritical");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterOperationAction(AnalyzeObjectCreation, OperationKind.ObjectCreation);
        context.RegisterOperationAction(AnalyzeInvocation, OperationKind.Invocation);
    }

    private static void AnalyzeObjectCreation(OperationAnalysisContext context)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        if (creation.Type is null || !IsExceptionType(creation.Type))
            return;

        CheckArguments(context, creation.Arguments);
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context)
    {
        var invocation = (IInvocationOperation)context.Operation;
        var method = invocation.TargetMethod;
        if (!ErrorLogMethods.Contains(method.Name))
            return;

        if (!IsLoggerCall(invocation, method))
            return;

        CheckArguments(context, invocation.Arguments);
    }

    private static bool IsExceptionType(ITypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.Name == "Exception" && SymbolNames.IsNamespace(current.ContainingNamespace, "System"))
                return true;
        }

        return type.Name.EndsWith("Exception", StringComparison.Ordinal);
    }

    private static bool IsLoggerCall(IInvocationOperation invocation, IMethodSymbol method)
    {
        if (invocation.Instance?.Type is { } instanceType && IsLoggerType(instanceType))
            return true;

        if (method.IsExtensionMethod && invocation.Arguments.Length > 0 && invocation.Arguments[0].Value.Type is { } firstArgType)
            return IsLoggerType(firstArgType);

        if (method.ContainingType is { } containing && IsLoggerType(containing))
            return true;

        return false;
    }

    private static bool IsLoggerType(ITypeSymbol type)
    {
        if (string.Equals(type.Name, "ILogger", StringComparison.Ordinal))
            return true;

        foreach (var iface in type.AllInterfaces)
        {
            if (string.Equals(iface.Name, "ILogger", StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static void CheckArguments(OperationAnalysisContext context, ImmutableArray<IArgumentOperation> arguments)
    {
        foreach (var arg in arguments)
        {
            var value = arg.Value;
            while (value is IConversionOperation { IsImplicit: true } conv)
                value = conv.Operand;

            if (value.Type?.SpecialType != SpecialType.System_String)
                continue;

            var syntax = value.Syntax;
            var text = ExtractMessageText(syntax, value);
            if (text is null)
                continue;

            var match = JoinedCause.Match(text);
            if (match.Success)
                context.ReportDiagnostic(Diagnostic.Create(Rule, syntax.GetLocation(), match.Value));
        }
    }

    private static string? ExtractMessageText(SyntaxNode syntax, IOperation operation)
    {
        if (operation.ConstantValue.HasValue && operation.ConstantValue.Value is string constant)
            return constant;

        if (syntax is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression))
            return literal.Token.ValueText;

        if (syntax is InterpolatedStringExpressionSyntax interpolated)
        {
            var sb = new StringBuilder();
            foreach (var content in interpolated.Contents)
            {
                if (content is InterpolatedStringTextSyntax textPart)
                    sb.Append(textPart.TextToken.ValueText);
                else
                    sb.Append(" _ ");
            }

            return sb.ToString();
        }

        return null;
    }
}
