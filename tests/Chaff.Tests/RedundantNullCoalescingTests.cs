using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;
using Xunit;

namespace Chaff.Tests;

public class RedundantNullCoalescingTests
{
    [Fact]
    public Task InterpolationEmptyCoalesce_IsSimplified() => Test(
        """
        #nullable enable
        public class Formatter
        {
            public string Format(string? name, string? title)
            {
                var a = $"Hello {[|name ?? ""|]}";
                var b = $"Title: {[|title ?? string.Empty|]}";
                return a + b;
            }
        }
        """,
        """
        #nullable enable
        public class Formatter
        {
            public string Format(string? name, string? title)
            {
                var a = $"Hello {name}";
                var b = $"Title: {title}";
                return a + b;
            }
        }
        """).RunAsync();

    [Fact]
    public Task NonNullCoalesceAndConditionalAccess_AreSimplified() => Test(
        """
        #nullable enable
        public class Box
        {
            public string Text { get; } = "";
            public Box Inner { get; } = null!;
            public int[] Items { get; } = new int[0];
        }

        public class Service
        {
            private string Work(string name1, string name2, Box box1, Box box2, Box box3)
            {
                var a = [|name1 ?? "fallback"|];
                var b = box1[|?|].Text;
                var c = box2[|?|].Inner[|?|].Text;
                var d = box3.Items[|?|][0];
                var len = [|name2?.Length ?? 0|];
                return a + b + c + d + len;
            }
        }
        """,
        """
        #nullable enable
        public class Box
        {
            public string Text { get; } = "";
            public Box Inner { get; } = null!;
            public int[] Items { get; } = new int[0];
        }

        public class Service
        {
            private string Work(string name1, string name2, Box box1, Box box2, Box box3)
            {
                var a = name1;
                var b = box1.Text;
                var c = box2.Inner.Text;
                var d = box3.Items[0];
                var len = name2.Length;
                return a + b + c + d + len;
            }
        }
        """).RunAsync();

    [Fact]
    public Task PublicParamsNullableValuesFormattableStringAndNullableDisabled_AreKept()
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
        return Test(source, source).RunAsync();
    }

    [Fact]
    public Task ObliviousApiAndChainedNullableValueCoalesce_PreserveFallback() => Test(
        """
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
                var count = box1[|?|].OptionalCount ?? 0;
                var len = box2[|?|].MaybeName?.Length ?? 0;
                return status.Length + (nested?.Length ?? 0) + count + len;
            }
        }
        """,
        """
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
                var count = box1.OptionalCount ?? 0;
                var len = box2.MaybeName?.Length ?? 0;
                return status.Length + (nested?.Length ?? 0) + count + len;
            }
        }
        """).RunAsync();

    private static CSharpCodeFixTest<RedundantNullCoalescingAnalyzer, RedundantNullCoalescingCodeFix, DefaultVerifier> Test(string source, string fixedSource) =>
        new() { TestCode = source, FixedCode = fixedSource };
}
