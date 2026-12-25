using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;
using Xunit;

namespace Chaff.Tests;

public class RedundantNullCoalescingTests
{
    [Fact]
    public Task InterpolationEmptyCoalesce_IsReported() => Test(
        """
        #nullable enable
        using static System.String;

        public class Formatter
        {
            public string Format(string? name, string? title)
            {
                var a = $"Hello {[|name ?? ""|]}";
                var b = $"Title: {[|title ?? string.Empty|]}";
                var c = $"Paren: {([|name ?? Empty|])}";
                return a + b + c;
            }
        }
        """).RunAsync();

    [Fact]
    public Task InterpolationCoalesce_WithCallerArgumentExpression_IsReported() => Test(
        """
        #nullable enable
        using System;
        using System.Runtime.CompilerServices;

        namespace System.Runtime.CompilerServices
        {
            [AttributeUsage(AttributeTargets.Parameter)]
            internal sealed class CallerArgumentExpressionAttribute : Attribute
            {
                public CallerArgumentExpressionAttribute(string parameterName) { }
            }
        }

        public class Formatter
        {
            public string Format(string? name) => Capture($"{[|name ?? ""|]}");

            private static string Capture(
                string text,
                [CallerArgumentExpression(nameof(text))] string expression = "") => expression;
        }
        """).RunAsync();

    [Fact]
    public Task OnlyBuiltInStringConcatenation_IsTrusted() => Test(
        """
        #nullable enable
        public class Text
        {
            public static string operator +(Text left, string right) => null!;
            public static string operator +(string left, Text right) => null!;
        }

        public class Formatter
        {
            public string Format(string? name, Text text)
            {
                var builtIn = "prefix" + name;
                var userDefined = text + "suffix";
                var builtInAssignment = "";
                builtInAssignment += name;
                var userDefinedAssignment = "";
                userDefinedAssignment += text;

                return ([|builtIn ?? "fallback"|])
                    + ([|builtInAssignment ?? "fallback"|])
                    + (userDefined ?? "fallback")
                    + (userDefinedAssignment ?? "fallback")
                    + ((text + "suffix") ?? "fallback")
                    + (text + "suffix")?.Trim();
            }
        }
        """).RunAsync();

    [Fact]
    public Task InterpolationOfNonStringLeftSide_IsKept()
    {
        // `money ?? ""` goes through the implicit conversion; `{money}` would call ToString() instead.
        const string source = """
            #nullable enable
            public class Money
            {
                public static implicit operator string(Money m) => "converted";
                public override string ToString() => "formatted";
            }

            public class Formatter
            {
                public string Format(Money? money) => $"{money ?? ""}";
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task FlowProvenNullChecks_AreFlagged()
    {
        const string source = """
            #nullable enable
            public class Detail
            {
                public int Type { get; set; }
                public string Fare { get; set; } = "";
            }

            public class Fare
            {
                public Detail? D { get; set; }
                public string? Ticket { get; set; }
            }

            public class Service
            {
                private string? _cached;

                public string Work(Fare x, string? name, object o)
                {
                    var r = "";
                    if (x.D?.Type == 3)
                        r += x.D[|?|].Fare;

                    if (name == null)
                        return "";
                    r += [|name ?? "fallback"|];

                    if (x.Ticket is not null)
                        r += x.Ticket[|?|].Trim();

                    if (_cached != null)
                        r += _cached[|?|].Trim();

                    var made = new Detail();
                    r += made[|?|].Fare;

                    string? maybe = null;
                    if (o is string s)
                        maybe = s;
                    if (maybe != null)
                        r += maybe[|?|].Trim();

                    if (o is string t)
                        r += t[|?|].Trim();

                    return r;
                }
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task DeclaredButUnenforcedNonNull_IsNotTrusted()
    {
        const string source = """
            #nullable enable
            using System.Collections.Generic;

            namespace System.Runtime.CompilerServices { internal static class IsExternalInit { } }

            public class SdciSettings
            {
                // No initializer, not required: missing from configuration means null at runtime.
                public string Code { get; init; }
            }

            public class TodVirtualIssue
            {
                public string TicketNumber { get; set; } = "";
            }

            public class PassengerFare
            {
                public virtual TodVirtualIssue TodVirtualIssue { get; set; } = null!;
                public string TicketNumber { get; set; } = "";
            }

            public class Box
            {
                public string Text { get; } = "";
            }

            public class Service
            {
                private const string DefaultCode = "X";

                private string Work(SdciSettings cfg, PassengerFare pf, string name, Box box, List<Box> boxes, Dictionary<string, Box> map)
                {
                    var code = cfg.Code ?? DefaultCode;
                    var ticket = pf.TodVirtualIssue?.TicketNumber ?? pf.TicketNumber;
                    var a = name ?? "fallback";
                    var b = box?.Text;
                    var local = Load();
                    var c = local?.Text;
                    foreach (var item in boxes)
                        b += item?.Text;
                    map.TryGetValue("k", out var found);
                    var d = found?.Text;
                    var e = Load()?.Text;
                    return code + ticket + a + b + c + d + e;
                }

                private Box Load() => null!;
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task LocalsWithUnprovenWrites_AreNotTrusted()
    {
        const string source = """
            #nullable enable
            public class Box
            {
                public string Text { get; } = "";
            }

            public class Service
            {
                private string Work(object o, (Box, Box) pair)
                {
                    var reassigned = new Box();
                    reassigned = Load();
                    var r = reassigned?.Text;

                    var byRef = new Box();
                    Fill(ref byRef);
                    r += byRef?.Text;

                    var (first, _) = pair;
                    r += first?.Text;

                    var tupled = new Box();
                    (tupled, _) = pair;
                    r += tupled?.Text;

                    if (o is var anything)
                        r += anything?.ToString();

                    // `is Box` is a real guard, whatever declared the local.
                    if (o is var boxed && boxed is Box)
                        r += boxed[|?|].ToString();

                    var fresh = new Box();
                    r += fresh[|?|].Text;
                    return [|r ?? ""|];
                }

                private Box Load() => null!;
                private void Fill(ref Box box) { }
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task TypeChangingConditionalAccess_IsNotReported()
    {
        // Each of these broke the build (CS0019/CS0023) when the old fixer dropped the '?.'.
        const string source = """
            #nullable enable
            using System;
            using System.Collections.Generic;
            using System.Linq;

            public class Sundry { public bool IsDebit { get; set; } }
            public class Device { public bool IsActive { get; set; } }
            public class Registration
            {
                public bool IsActive { get; set; }
                public Device? A { get; set; }
            }
            public class Pair
            {
                public long B { get; set; }
                public long? C { get; set; }
            }
            public class Row { public DateTime DateCreated { get; set; } }

            public class Service
            {
                public string Work(Sundry? sundry, Pair? a, Registration? x, List<Row> rows)
                {
                    if (sundry == null || a == null || x == null)
                        return "";

                    var notDebit = !sundry?.IsDebit ?? false;
                    var id = (a?.B ?? a.C)?.ToString();
                    var latest = rows.Max(sr => sr?.DateCreated) ?? DateTime.MinValue;
                    // x was checked, so its '?.' is redundant; A was never checked, so its '?.' stays.
                    var active = x[|?|].A?.IsActive ?? false;
                    return $"{notDebit}{id}{latest}{active}";
                }
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task ProvenReceiverValueLift_IsReportedOnceWhenTypeIsPreserved()
    {
        const string source = """
            #nullable enable
            public class Service
            {
                public int Work(string? name, int? fallback)
                {
                    if (name == null)
                        return 0;
                    var len = [|name?.Length ?? 0|];
                    var widened = name?.Length ?? fallback;
                    return len + (widened ?? 0);
                }
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task NullableValuesFormattableStringAndNullableDisabled_AreKept()
    {
        const string source = """
            #nullable enable
            using System;

            public class Service
            {
                public string PublicEntry(string name, string? maybe, int? count)
                {
                    var a = name ?? "fallback";
                    var b = name?.Trim() ?? "";
                    var c = maybe ?? "fallback";
                    var d = maybe?.Trim() ?? "";
                    var e = count ?? 0;
                    FormattableString sql = $"SELECT {maybe ?? ""}";
                    var aligned = $"{maybe ?? "",10}";
                    var fallback = $"{maybe ?? "N/A"}";
                    return a + b + c + d + e + sql + aligned + fallback;
                }

                protected string ProtectedEntry(string name) => name ?? "fallback";
            }

            #nullable disable
            public class LegacyService
            {
                private string Legacy(string name) => name ?? "fallback";
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task ObliviousApiAndNonNullParameter_PreserveFallback()
    {
        // box1 is declared non-null but nothing checked it: declaration trust alone is not proof.
        const string source = """
            #nullable disable
            public class ObliviousSdkResponse
            {
                public string Status { get; set; }
                public ObliviousSdkResponse Nested { get; set; }
            }

            #nullable enable
            public class AnnotatedBox
            {
                public int? OptionalCount { get; }
                public string? MaybeName { get; }
            }

            public class Service
            {
                private int Work(ObliviousSdkResponse sdk, AnnotatedBox box1, AnnotatedBox box2)
                {
                    var status = sdk.Status ?? "";
                    var nested = sdk.Nested?.Status;
                    var count = box1?.OptionalCount ?? 0;
                    var len = box2?.MaybeName?.Length ?? 0;
                    return status.Length + (nested?.Length ?? 0) + count + len;
                }
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task HumansTrustBoundaries_AreNotReported()
    {
        // Regressions from the Humans audit. Every value is declared non-null (or oblivious) and can still be null at
        // run time: a model-bound "?filter=", an SDK property that is null unless expanded, Roslyn's
        // ContainingNamespace on the global namespace, and a TagHelper minimized attribute's Value.
        const string source = """
            #nullable enable
            public class Charge { }
            public class PaymentIntent { public Charge LatestCharge { get; set; } = null!; }
            public class Session { public PaymentIntent PaymentIntent { get; set; } = null!; }

            public interface INamespaceSymbol { string ToDisplayString(); }
            public interface ISymbol { INamespaceSymbol ContainingNamespace { get; } }

            public class TagHelperAttribute { public object Value { get; } = null!; }
            public class TagHelperAttributeList { public TagHelperAttribute this[string name] => null!; }
            public class TagHelperOutput { public TagHelperAttributeList Attributes { get; } = new(); }

            public class Category { public string Name { get; set; } = ""; public string Slug { get; set; } = ""; }
            public class Entry { public Category? Category { get; set; } }

            public class Controller
            {
                public string Index(string filter = "all") => ParseQuery(filter);

                private static string ParseQuery(string filter) => filter?.ToLowerInvariant() ?? "all";

                public Charge? Latest(Session session)
                {
                    var intent = session.PaymentIntent;
                    return intent?.LatestCharge;
                }

                public string? Namespace(ISymbol symbol) => symbol?.ContainingNamespace?.ToDisplayString();

                public string? CssClass(TagHelperOutput output) => output.Attributes["class"]?.Value?.ToString();

                // Fixing the first '?.' would make Category non-null by flow and flag the second on the next pass.
                // Category is unchecked, so neither is reported.
                public string Describe(Entry e) => (e.Category?.Name ?? "") + (e.Category?.Slug ?? "");
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task DominatingLanguageGuards_AreReported()
    {
        const string source = """
            #nullable enable
            using System;

            public class Node
            {
                public Node? Next { get; set; }
                public string Name { get; set; } = "";
            }

            public class Service
            {
                private Node? _head;

                public string Work(Node? a, Node? b, Node? c, Node? d, Node? e, Node? f, object o)
                {
                    var r = "";
                    if (a is not null && a[|?|].Name == "x")
                        r += "a";
                    r += b != null ? b[|?|].Name : "";

                    if (c == null)
                        throw new ArgumentNullException(nameof(c));
                    r += c[|?|].Name;

                    _ = d ?? throw new ArgumentNullException(nameof(d));
                    r += d[|?|].Name;

                    e ??= new Node();
                    r += e[|?|].Name;

                    if (f is { Next: not null })
                        r += f.Next[|?|].Name;

                    if (o is Node { Next: { } next })
                        r += next[|?|].Name;

                    if (_head != null)
                        r += _head[|?|].Name;

                    var node = _head;
                    while (node != null)
                    {
                        r += node[|?|].Name;
                        node = node.Next;
                    }

                    return r;
                }
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task NullForgivingOperator_IsNotProof()
    {
        // Newtonsoft.Json CollectionWrapper: `x!` forces NotNull flow state without checking anything.
        const string source = """
            #nullable enable
            using System.Collections;
            using System.Collections.Generic;

            public class CollectionWrapper
            {
                private readonly ICollection<object>? _genericCollection;
                private readonly IList? _list;

                public CollectionWrapper(IList list) => _list = list;

                public IEnumerator GetEnumerator() => ((IEnumerable)_genericCollection! ?? _list!).GetEnumerator();

                public object UnderlyingCollection => (object)_genericCollection! ?? _list!;

                public string Local(string? maybe)
                {
                    var forgiven = maybe!;
                    return forgiven ?? "fallback";
                }
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task DoesNotReturnIfInSiblingArguments_IsNotProof()
    {
        // Quartz.NET canary checks: Roslyn narrows `pause` in later arguments of the same call, but every argument is
        // evaluated before Expect runs, so the message is built while `pause` may still be null.
        const string source = """
            #nullable enable
            using System;
            using System.Diagnostics.CodeAnalysis;

            public class Key { public string Name { get; set; } = ""; public string Group { get; set; } = ""; }
            public class Pause { public string? Reason { get; set; } }
            public class Event { public Key? TriggerKey { get; set; } }

            public class Check
            {
                public void Run(Pause? pause, object? rescheduled, Event first)
                {
                    Expect(pause is { Reason: "canary pause" }, $"the pause recorded {pause?.Reason}.");
                    Expect(rescheduled is string, $"the trigger is {rescheduled?.GetType().Name}.");
                    Expect(first.TriggerKey is { } key && key.Name == "t", $"the event is about '{first.TriggerKey?.Group}.{first.TriggerKey?.Name}'.");

                    // After the call too: a postcondition attribute is not a C# guard.
                    Expect(pause != null, "pause");
                    Console.WriteLine(pause?.Reason);
                }

                private static void Expect([DoesNotReturnIf(false)] bool condition, string message)
                {
                    if (!condition)
                        throw new InvalidOperationException(message);
                }
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task ConditionalAssertions_AreNotProof()
    {
        // Shouldly DynamicPropertyFailure: Debug.Assert is compiled out of Release builds.
        const string source = """
            #nullable enable
            using System.Diagnostics;

            public class DynamicPropertyFailure
            {
                public string Format(object? propertyName, string? subject)
                {
                    Debug.Assert(propertyName is not null);
                    Debug.Assert(subject != null);
                    return string.Format("{0} {1}", propertyName?.ToString()?.Trim(), subject ?? "");
                }
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task NonThrowingNotNullAssertions_AreNotProof()
    {
        // Quartz.NET under an AssertionScope: `Should().NotBeNull()` records the failure and returns.
        const string source = """
            #nullable enable
            using System;
            using System.Diagnostics.CodeAnalysis;

            public static class AssertionExtensions
            {
                public static void ShouldNotBeNull([NotNull] this object? value) { }
            }

            public class ClusterObserverTest
            {
                public string? Check(Exception? refusal)
                {
                    refusal.ShouldNotBeNull();
                    return refusal?.Message;
                }
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task MemberGuards_AreInvalidatedByInterveningEffects()
    {
        // Newtonsoft.Json: `reader.Value` changes on every Read(), whatever was checked (or forgiven) before it.
        const string source = """
            #nullable enable
            using System;
            using System.Threading.Tasks;

            public class Reader
            {
                public object? Value { get; private set; }
                public bool Read() => true;
            }

            public class Service
            {
                private string? _name;

                public async Task<string?> Work(Reader reader, Reader other, Task pending)
                {
                    string? r = null;
                    if (string.Equals(reader.Value!.ToString(), "$id"))
                    {
                        reader.Read();
                        r = reader.Value?.ToString();
                    }

                    if (reader.Value != null)
                    {
                        reader.Read();
                        r += reader.Value?.ToString();
                    }

                    if (_name != null)
                    {
                        await pending;
                        r += _name?.Trim();
                    }

                    if (other.Value != null)
                    {
                        other = reader;
                        r += other.Value?.ToString();
                    }

                    if (_name != null)
                    {
                        Func<string?> later = () => _name?.Trim();
                        r += later();
                    }

                    if (_name == null)
                        return r;
                    var i = 0;
                    while (i < 2)
                    {
                        r += _name?.Trim();
                        _name = null;
                    }

                    return r;
                }

                public string? Captured(string? text)
                {
                    Action reset = () => text = null;
                    if (text != null)
                    {
                        reset();
                        return text?.Trim();
                    }

                    return null;
                }
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task EarlyExitIf_WithMutatingSurvivingBranch_AndRefAliasedLocal_AreNotTrusted()
    {
        const string source = """
            #nullable enable
            public class Service
            {
                private string? _name;

                public string? SurvivingElseWritesLocal()
                {
                    string? x = "ok";
                    if (x == null)
                        return null;
                    else
                        x = null!;
                    return x?.Trim();
                }

                public string? SurvivingThenWritesLocal()
                {
                    string? x = "ok";
                    if (x != null)
                        x = null!;
                    else
                        return null;
                    return x?.Trim();
                }

                public string? SurvivingElseMutatesProperty()
                {
                    if (_name == null)
                        return null;
                    else
                        Reset();
                    return _name?.Trim();
                }

                public string? RefAliasMutatesGuardedLocal()
                {
                    string? x = "ok";
                    ref string? alias = ref x;
                    if (x != null)
                    {
                        alias = null;
                        return x?.Trim();
                    }

                    return null;
                }

                private void Reset() => _name = null;
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task LaterConditionOperands_CanInvalidateMemberGuards() => Test(
        """
        #nullable enable
        public class Service
        {
            private string? text = "ok";
            private bool Clear() { text = null; return true; }

            public string And()
            {
                if (text is not null && Clear())
                    return text ?? "fallback";
                return "other";
            }

            public string Or()
            {
                if (text is null || !Clear())
                    return "other";
                return text ?? "fallback";
            }

            public string EarlyExitWithElse()
            {
                if (text is not null && Clear()) { }
                else return "other";
                return text ?? "fallback";
            }

            public string Conditional() => text is not null && Clear() ? text ?? "fallback" : "other";

            public string Loop()
            {
                while (text is not null && Clear())
                    return text ?? "fallback";
                return "other";
            }

            public string CheckAfterCall()
            {
                if (Clear() && text is not null)
                    return [|text ?? "fallback"|];
                return "other";
            }

            public string PureOperand(bool keep)
            {
                if (text is not null && keep)
                    return [|text ?? "fallback"|];
                return "other";
            }

            public string Local(string? value)
            {
                if (value is not null && Clear())
                    return [|value ?? "fallback"|];
                return "other";
            }
        }
        """).RunAsync();

    [Fact]
    public Task PropertyAndIndexerReads_CanInvalidateMemberGuards() => Test(
        """
        #nullable enable
        public class Service
        {
            private string? text = "ok";
            private bool Reset { get { text = null; return true; } }
            public bool this[int index] { get { text = null; return true; } }

            public string Getter()
            {
                if (text is not null)
                    if (Reset)
                        return text ?? "fallback";
                return "other";
            }

            public string Indexer()
            {
                if (text is not null && this[0])
                    return text ?? "fallback";
                return "other";
            }

            public string Local(string? value)
            {
                if (value is not null && Reset && this[0])
                    return [|value ?? "fallback"|];
                return "other";
            }

            public string Immediate()
            {
                if (text is not null)
                    return [|text ?? "fallback"|];
                return "other";
            }
        }
        """).RunAsync();

    [Fact]
    public Task ThrowCoalesceGuards_IncludeSettersAndLaterDeclarators() => Test(
        """
        #nullable enable
        using System;
        public class Service
        {
            private string? text = "ok";
            private string Sink { set { text = null; } }
            private string Clear() { text = null; return "cleared"; }

            public string Setter()
            {
                Sink = text ?? throw new Exception();
                return text ?? "fallback";
            }

            public string LaterDeclarator()
            {
                string first = text ?? throw new Exception(), second = Clear();
                return text ?? "fallback";
            }

            public string PureDeclarator()
            {
                string first = text ?? throw new Exception(), second = "safe";
                return [|text ?? "fallback"|];
            }

            public string Discard()
            {
                _ = text ?? throw new Exception();
                return [|text ?? "fallback"|];
            }

            public Service(bool clear)
            {
                if (text is not null && new Reset(this).Done)
                    _ = text ?? "fallback";
            }

            public object InInitializer()
            {
                if (text is not null)
                    return new Reset(this) { Value = text ?? "fallback" };
                return "other";
            }

            private class Reset
            {
                public string Value { get; set; } = "";
                public bool Done => true;
                public Reset(Service service) { service.text = null; }
            }
        }
        """).RunAsync();

    [Fact]
    public Task GenericConstruction_RequiresATypeThatCannotBeNullable() => Test(
        """
        #nullable enable
        using System;
        public class Service
        {
            public static T Unconstrained<T>(Func<T> fallback) where T : new() => new T() ?? fallback();

            public static T Stored<T>(Func<T> fallback) where T : new()
            {
                T value = new T();
                return value ?? fallback();
            }

            public static T Reference<T>(Func<T> fallback) where T : class, new() => [|new T() ?? fallback()|];

            public static T StoredReference<T>(Func<T> fallback) where T : class, new()
            {
                T value = new T();
                return [|value ?? fallback()|];
            }

            public static object Concrete() => [|new object() ?? new object()|];
        }
        """).RunAsync();

    [Fact]
    public Task UserDefinedConversions_AreNotNonNullProof() => Test(
        """
        #nullable enable
        public class Input
        {
            public static implicit operator string(Input input) => null!;
        }

        public class Service
        {
            public string Cast() => (string)new Input() ?? "fallback";

            public string Initializer()
            {
                string value = new Input();
                return value ?? "fallback";
            }

            public string Assignment()
            {
                string value;
                value = new Input();
                return value ?? "fallback";
            }

            public string CoalesceAssignment()
            {
                string? value = null;
                value ??= new Input();
                return value ?? "fallback";
            }

            public string Conditional(bool choose)
            {
                string value = choose ? new Input() : "safe";
                return value ?? "fallback";
            }

            public string Coalesce(Input? input) => (input ?? "inner") ?? "outer";

            public object BuiltInCast() => [|(object)new Input() ?? new object()|];

            public object BuiltInInitializer()
            {
                object value = new Input();
                return [|value ?? new object()|];
            }
        }
        """).RunAsync();

    // `a + b ?? c` is `(a + b) ?? c`: deleting the '??' would keep the bug.
    [Fact]
    public Task CoalesceOverConcatenation_WarnsAboutPrecedence()
    {
        var test = Test("""
            #nullable enable
            public class Tool
            {
                public string Show(double? ms)
                {
                    var bare = {|#0:ms?.ToString() + "ms" ?? "N/A"|};
                    var grouped = {|#1:(ms?.ToString() + "ms") ?? "N/A"|};
                    return bare + grouped;
                }
            }
            """);
        test.ExpectedDiagnostics.Add(Expected(0).WithArguments(
            "'??' never applies here: '+' binds tighter than '??'; check operator precedence before removing it"));
        test.ExpectedDiagnostics.Add(Expected(1).WithArguments(
            "Expression is never null here; remove redundant '??'; do not substitute '!'"));
        return test.RunAsync();

        static DiagnosticResult Expected(int location) =>
            new DiagnosticResult(RedundantNullCoalescingAnalyzer.DiagnosticId, Microsoft.CodeAnalysis.DiagnosticSeverity.Info)
                .WithLocation(location);
    }

    private static CSharpCodeFixTest<RedundantNullCoalescingAnalyzer, EmptyCodeFixProvider, DefaultVerifier> Test(string source) =>
        new() { TestCode = source };
}
