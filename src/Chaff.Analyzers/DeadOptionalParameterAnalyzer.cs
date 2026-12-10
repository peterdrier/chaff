using System;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Chaff;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DeadOptionalParameterAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "SLOP0009";

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        title: "Dead speculative optional parameter",
        messageFormat: "{0}",
        category: "Chaff.Design",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: HelpLinks.For(DiagnosticId),
        description: "An optional parameter on a private or internal method whose default is never omitted or that is never passed any value other than its default. When the assembly declares InternalsVisibleTo, only private methods (and members of private or file-local types) are analyzed, because friend-assembly call sites are invisible.",
        customTags: new[] { WellKnownDiagnosticTags.CompilationEnd });

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        // Analyze (but never report in) generated code: a generated call that omits an argument must still count.
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(OnCompilationStart);
    }

    private static void OnCompilationStart(CompilationStartAnalysisContext context)
    {
        // Only a private or internal method with a default can be reported. Without one, skip the callbacks for every
        // invocation in the build, which are most of this analyzer's cost.
        if (!HasCandidateMethod(context.Compilation.Assembly.GlobalNamespace, context.CancellationToken))
            return;

        var cancellationTokenType = context.Compilation.GetTypeByMetadataName("System.Threading.CancellationToken");
        var assembly = context.Compilation.Assembly;

        // With InternalsVisibleTo a friend assembly can call `internal` methods, and its call sites are invisible here.
        var privateOnly = HasInternalsVisibleTo(context.Compilation.Assembly);
        var eligibleMethods = new ConcurrentBag<IMethodSymbol>();
        var usageMap = new ConcurrentDictionary<IMethodSymbol, MethodUsage>(SymbolEqualityComparer.Default);

        // A dynamically bound call may use an optional argument without an invocation target.
        var dynamicNames = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);

        // Every invocation in the build lands here. Only this assembly's methods can be eligible, and most calls go to
        // other assemblies; then reject methods with no defaults, and check eligibility (an AllInterfaces scan) once
        // per method, not once per call.
        var eligibility = new ConcurrentDictionary<IMethodSymbol, bool>(SymbolEqualityComparer.Default);
        bool IsCandidateTarget(IMethodSymbol target) =>
            SymbolEqualityComparer.Default.Equals(target.ContainingAssembly, assembly)
            && target.Parameters.Any(p => p.HasExplicitDefaultValue)
            && eligibility.GetOrAdd(target, m => IsEligibleMethod(m, privateOnly));

        context.RegisterOperationAction(
            ctx => dynamicNames.TryAdd(((IDynamicMemberReferenceOperation)ctx.Operation).MemberName, 0),
            OperationKind.DynamicMemberReference);

        context.RegisterSymbolAction(ctx =>
        {
            var method = (IMethodSymbol)ctx.Symbol;
            if (!method.Parameters.Any(p => p.HasExplicitDefaultValue)
                || !IsEligibleMethod(method, privateOnly)
                || !method.Parameters.Any(p => IsEligibleOptionalParameter(p, cancellationTokenType)))
                return;

            eligibleMethods.Add(method);
        }, SymbolKind.Method);

        context.RegisterOperationAction(ctx =>
        {
            var invocation = (IInvocationOperation)ctx.Operation;
            var target = NormalizeMethod(invocation.TargetMethod);
            if (!IsCandidateTarget(target))
                return;

            var usage = usageMap.GetOrAdd(target, static m => new MethodUsage(m.Parameters.Length));
            usage.RecordCall(invocation);
        }, OperationKind.Invocation);

        context.RegisterOperationAction(ctx =>
        {
            var methodRef = (IMethodReferenceOperation)ctx.Operation;
            var target = NormalizeMethod(methodRef.Method);
            if (!IsCandidateTarget(target))
                return;

            var usage = usageMap.GetOrAdd(target, static m => new MethodUsage(m.Parameters.Length));
            usage.MarkMethodGroup();
        }, OperationKind.MethodReference);

        context.RegisterCompilationEndAction(ctx =>
        {
            foreach (var method in eligibleMethods)
            {
                if (!usageMap.TryGetValue(method, out var usage) || usage.CallCount == 0 || usage.UsedAsMethodGroup)
                    continue;

                if (dynamicNames.ContainsKey(method.Name))
                    continue;

                var parameters = method.Parameters;
                for (var i = 0; i < parameters.Length; i++)
                {
                    var param = parameters[i];
                    if (!IsEligibleOptionalParameter(param, cancellationTokenType))
                        continue;

                    if (param.Locations.Length == 0 || !param.Locations[0].IsInSource)
                        continue;

                    if (!usage.WasNonDefaultPassed(i))
                    {
                        ctx.ReportDiagnostic(Diagnostic.Create(
                            Rule,
                            param.Locations[0],
                            $"Optional parameter '{param.Name}' of '{method.Name}' is never passed a value other than its default; remove the dead parameter"));
                    }
                    else if (!usage.WasOmitted(i) && CanDropOptionalPrefix(parameters, i, usage, cancellationTokenType))
                    {
                        ctx.ReportDiagnostic(Diagnostic.Create(
                            Rule,
                            param.Locations[0],
                            $"Default value of optional parameter '{param.Name}' in '{method.Name}' is never omitted at any call site; review whether to remove the unused default"));
                    }
                }
            }
        });
    }

    /// <summary>
    /// Whether <paramref name="container"/> declares an ordinary private or internal method with a default parameter value:
    /// every method <see cref="IsEligibleMethod"/> accepts and that has an eligible optional parameter is one.
    /// </summary>
    private static bool HasCandidateMethod(INamespaceOrTypeSymbol container, CancellationToken cancellationToken)
    {
        foreach (var member in container.GetMembers())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (member is INamespaceOrTypeSymbol nested)
            {
                if (HasCandidateMethod(nested, cancellationToken))
                    return true;
            }
            else if (member is IMethodSymbol { MethodKind: MethodKind.Ordinary, IsImplicitlyDeclared: false } method
                && method.DeclaredAccessibility is Accessibility.Private or Accessibility.Internal
                && method.Parameters.Any(p => p.HasExplicitDefaultValue))
            {
                return true;
            }
        }

        return false;
    }

    private static bool CanDropOptionalPrefix(
        ImmutableArray<IParameterSymbol> parameters,
        int index,
        MethodUsage usage,
        INamedTypeSymbol? cancellationTokenType)
    {
        // C# requires optional parameters to follow all required parameters (CS1737).
        // Do not suggest dropping the default on parameter `index` if an earlier parameter remains optional.
        for (var j = 0; j < index; j++)
        {
            var earlier = parameters[j];
            if (!earlier.HasExplicitDefaultValue)
                continue;

            if (!IsEligibleOptionalParameter(earlier, cancellationTokenType))
                return false;

            if (usage.WasOmitted(j) || !usage.WasNonDefaultPassed(j))
                return false;
        }

        return true;
    }

    private static IMethodSymbol NormalizeMethod(IMethodSymbol method)
    {
        var original = method.OriginalDefinition;
        return original.PartialDefinitionPart ?? original;
    }

    private static bool HasInternalsVisibleTo(IAssemblySymbol assembly) =>
        assembly.GetAttributes().Any(a =>
            a.AttributeClass is { Name: "InternalsVisibleToAttribute" } attr
            && SymbolNames.IsNamespace(attr.ContainingNamespace, "System.Runtime.CompilerServices"));

    private static bool IsEligibleMethod(IMethodSymbol method, bool privateOnly)
    {
        if (method.MethodKind != MethodKind.Ordinary || method.IsImplicitlyDeclared)
            return false;

        if (method.IsOverride || method.IsVirtual || method.IsAbstract || method.IsExtern)
            return false;

        if (method.DeclaredAccessibility is not (Accessibility.Private or Accessibility.Internal))
            return false;

        if (method.ContainingType is null || method.Locations.Length == 0 || !method.Locations[0].IsInSource)
            return false;

        if (privateOnly && !IsPrivateToAssembly(method))
            return false;

        // Avoid double-reporting partial methods; analyze only the defining part.
        if (method.PartialDefinitionPart is not null)
            return false;

        foreach (var iface in method.ContainingType.AllInterfaces)
        {
            foreach (var member in iface.GetMembers(method.Name))
            {
                if (SymbolEqualityComparer.Default.Equals(
                        method.ContainingType.FindImplementationForInterfaceMember(member), method))
                    return false;
            }
        }

        return true;
    }

    /// <summary>True when no other assembly can name the method: it is private, or sits inside a private or file-local type.</summary>
    private static bool IsPrivateToAssembly(IMethodSymbol method)
    {
        if (method.DeclaredAccessibility == Accessibility.Private)
            return true;

        for (var type = method.ContainingType; type is not null; type = type.ContainingType)
        {
            if (type.DeclaredAccessibility == Accessibility.Private || type.IsFileLocal)
                return true;
        }

        return false;
    }

    private static bool IsEligibleOptionalParameter(IParameterSymbol parameter, INamedTypeSymbol? cancellationTokenType)
    {
        if (!parameter.HasExplicitDefaultValue || parameter.IsParams)
            return false;

        // CancellationToken and CancellationToken? defaults are the convention for an optional token, not speculation.
        var type = parameter.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0]
            : parameter.Type;
        if (cancellationTokenType is not null && SymbolEqualityComparer.Default.Equals(type, cancellationTokenType))
            return false;

        foreach (var attr in parameter.GetAttributes())
        {
            var attrClass = attr.AttributeClass;
            if (attrClass is not null
                && attrClass.Name.StartsWith("Caller", StringComparison.Ordinal)
                && SymbolNames.IsNamespace(attrClass.ContainingNamespace, "System.Runtime.CompilerServices"))
            {
                return false;
            }
        }

        return true;
    }

    private sealed class MethodUsage
    {
        private int _callCount;
        private int _usedAsMethodGroup;
        private readonly int[] _omitted;
        private readonly int[] _nonDefaultPassed;

        public MethodUsage(int paramCount)
        {
            _omitted = new int[paramCount];
            _nonDefaultPassed = new int[paramCount];
        }

        public int CallCount => Volatile.Read(ref _callCount);
        public bool UsedAsMethodGroup => Volatile.Read(ref _usedAsMethodGroup) != 0;
        public bool WasOmitted(int index) => Volatile.Read(ref _omitted[index]) != 0;
        public bool WasNonDefaultPassed(int index) => Volatile.Read(ref _nonDefaultPassed[index]) != 0;

        public void MarkMethodGroup() => Volatile.Write(ref _usedAsMethodGroup, 1);

        public void RecordCall(IInvocationOperation invocation)
        {
            Interlocked.Increment(ref _callCount);
            foreach (var arg in invocation.Arguments)
            {
                var param = arg.Parameter;
                if (param is null)
                    continue;

                var ordinal = param.Ordinal;
                if (ordinal < 0 || ordinal >= _omitted.Length)
                    continue;

                if (arg.ArgumentKind == ArgumentKind.DefaultValue)
                {
                    Volatile.Write(ref _omitted[ordinal], 1);
                }
                else if (arg.ArgumentKind == ArgumentKind.Explicit)
                {
                    if (!param.HasExplicitDefaultValue || !MatchesDefaultValue(arg.Value, param.ExplicitDefaultValue))
                        Volatile.Write(ref _nonDefaultPassed[ordinal], 1);
                }
            }
        }

        private static bool MatchesDefaultValue(IOperation value, object? explicitDefault)
        {
            while (value is IConversionOperation { IsImplicit: true } conversion)
                value = conversion.Operand;

            if (value is IDefaultValueOperation)
                return IsZeroOrNull(explicitDefault);

            if (!value.ConstantValue.HasValue)
                return false;

            return ConstantEquals(value.ConstantValue.Value, explicitDefault);
        }

        private static bool IsZeroOrNull(object? value) => value switch
        {
            null => true,
            bool b => !b,
            char c => c == '\0',
            sbyte v => v == 0,
            byte v => v == 0,
            short v => v == 0,
            ushort v => v == 0,
            int v => v == 0,
            uint v => v == 0,
            long v => v == 0,
            ulong v => v == 0,
            float v => v == 0f,
            double v => v == 0d,
            decimal v => v == 0m,
            _ => false,
        };

        private static bool ConstantEquals(object? a, object? b)
        {
            if (Equals(a, b))
                return true;

            if (a is null || b is null)
                return false;

            if (a is IConvertible && b is IConvertible && a is not string && b is not string)
            {
                try
                {
                    return Convert.ToDecimal(a, System.Globalization.CultureInfo.InvariantCulture)
                        == Convert.ToDecimal(b, System.Globalization.CultureInfo.InvariantCulture);
                }
                catch
                {
                    return false;
                }
            }

            return false;
        }
    }
}
