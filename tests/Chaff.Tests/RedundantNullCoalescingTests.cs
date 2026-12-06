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

                    if (o is var anything && anything is Box)
                        r += anything?.ToString();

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

    private static CSharpCodeFixTest<RedundantNullCoalescingAnalyzer, EmptyCodeFixProvider, DefaultVerifier> Test(string source) =>
        new() { TestCode = source };
}
