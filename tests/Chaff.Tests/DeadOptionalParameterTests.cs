using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;
using Xunit;

namespace Chaff.Tests;

public class DeadOptionalParameterTests
{
    [Fact]
    public Task UnusedDefaultValue_IsReported() => Test(
        """
        public class Service
        {
            public void Run()
            {
                Save("a", true);
                Save("b", false);
                Format("x", 1, true);
                Format("y", 2);
            }

            private void Save(string name, bool [|force|] = false) { }

            internal string Format(string s, int [|width|] = 10, bool pad = false) => s;
        }
        """).RunAsync();

    [Fact]
    public Task NeverPassedNonDefault_IsFlagged()
    {
        const string source = """
            public class Service
            {
                public void Run()
                {
                    Save("a");
                    Save("b", false);
                }

                private void Save(string name, bool [|force|] = false) { }
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task GenuineOptionalPublicCancellationTokenAndCallerAttrs_AreKept()
    {
        const string source = """
            using System.Runtime.CompilerServices;
            using System.Threading;

            public class Base
            {
                internal virtual void Overridable(int x = 1) { }
            }

            public class Service : Base
            {
                public void Run(CancellationToken ct)
                {
                    UsedBothWays("a");
                    UsedBothWays("b", true);
                    PublicMethod(1);
                    WithToken("a", ct);
                    WithNullableToken("a", ct);
                    WithCaller("a");
                    NamedOmitEarlier(b: 2);
                    NamedOmitEarlier(1, 3);
                    Overridable(5);
                }

                private void UsedBothWays(string s, bool flag = false) { }
                public void PublicMethod(int x = 1) { }
                private void WithToken(string s, CancellationToken ct = default) { }
                private void WithNullableToken(string s, CancellationToken? ct = null) { }
                private void WithCaller(string s, [CallerMemberName] string caller = "") { }
                private void NamedOmitEarlier(int a = 0, int b = 0) { }
                internal override void Overridable(int x = 1) { }
                private void Uncalled(int x = 1) { }
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task ComparesValuesAfterNullableAndBoxingConversions() => Test(
        """
        class Service
        {
            int Choose(int? x = null) => x ?? 10;
            object Box(object value = null) => value;
            void Same(int? [|x|] = null) { }
            void Exact(double x = 1.0) { }
            void Call()
            {
                Choose(); Choose(default(int));
                Box(); Box(default(int));
                Same(); Same(default(int?)); Same(null);
                Exact(); Exact(1.0000000000000002);
            }
        }
        """).RunAsync();

    [Fact]
    public Task InternalsVisibleTo_LimitsToPrivateMethods() => Test(
        """
        [assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Friend.Tests")]

        public class Service
        {
            public void Run()
            {
                Save("a", true);
                Import("x", "y");
                new Hidden().Load(1, 2);
                new Nested().Load(1, 2);
            }

            private void Save(string name, bool [|force|] = false) { }

            // A friend assembly may omit 'code'; changing this would break it with CS7036.
            internal void Import(string name, string? code = null) { }

            private class Hidden
            {
                internal void Load(int a, int [|b|] = 0) { }
            }

            internal class Nested
            {
                internal void Load(int a, int b = 0) { }
            }
        }

        file class Local
        {
            public void Run() => Load(1, 2);

            internal void Load(int a, int [|b|] = 0) { }
        }
        """).RunAsync();

    [Fact]
    public Task DynamicCallSitesSuppressTheDiagnostic()
    {
        const string source = """
            public class Service
            {
                public void Run(dynamic d)
                {
                    Save("a", true);
            #if NEVER_DEFINED
                    Save("b");
            #endif
                    Load(1, 2);
                    d.Load(1);
                }

                // Report on the active configuration only.
                private void Save(string name, bool [|force|] = false) { }

                private void Load(int a, int b = 0) { }
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task TwoUnusedDefaults_AreReportedForManualReview() => Test(
        """
        public class Example
        {
            static void Run() => F(1, 2);
            static void F(int [|x|] = 0, int [|y|] = 0) { }
        }
        """).RunAsync();

    private static CSharpCodeFixTest<DeadOptionalParameterAnalyzer, EmptyCodeFixProvider, DefaultVerifier> Test(string source) =>
        new()
        {
            TestCode = source,
        };
}
