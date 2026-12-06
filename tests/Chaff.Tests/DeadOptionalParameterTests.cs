using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;
using Xunit;

namespace Chaff.Tests;

public class DeadOptionalParameterTests
{
    [Fact]
    public Task UnusedDefaultValue_IsRemovedByCodeFix() => Test(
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
        """,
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

            private void Save(string name, bool force) { }

            internal string Format(string s, int width, bool pad = false) => s;
        }
        """).RunAsync();

    [Fact]
    public Task NeverPassedNonDefault_IsFlaggedWithoutCodeFix()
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
        return Test(source, source).RunAsync();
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
                    WithCaller("a");
                    NamedOmitEarlier(b: 2);
                    NamedOmitEarlier(1, 3);
                    Overridable(5);
                }

                private void UsedBothWays(string s, bool flag = false) { }
                public void PublicMethod(int x = 1) { }
                private void WithToken(string s, CancellationToken ct = default) { }
                private void WithCaller(string s, [CallerMemberName] string caller = "") { }
                private void NamedOmitEarlier(int a = 0, int b = 0) { }
                internal override void Overridable(int x = 1) { }
                private void Uncalled(int x = 1) { }
            }
            """;
        return Test(source, source).RunAsync();
    }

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
        """,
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

            private void Save(string name, bool force) { }

            // A friend assembly may omit 'code'; changing this would break it with CS7036.
            internal void Import(string name, string? code = null) { }

            private class Hidden
            {
                internal void Load(int a, int b) { }
            }

            internal class Nested
            {
                internal void Load(int a, int b = 0) { }
            }
        }
        """).RunAsync();

    [Fact]
    public Task CallSitesInInactiveCodeOrDynamic_BlockTheFix()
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

                // Flagged (the compiled call never omits it), but the fix would break the NEVER_DEFINED build.
                private void Save(string name, bool [|force|] = false) { }

                private void Load(int a, int b = 0) { }
            }
            """;
        return Test(source, source).RunAsync();
    }

    private static CSharpCodeFixTest<DeadOptionalParameterAnalyzer, DeadOptionalParameterCodeFix, DefaultVerifier> Test(string source, string fixedSource) =>
        new()
        {
            TestCode = source,
            FixedCode = fixedSource,
            CodeFixTestBehaviors = CodeFixTestBehaviors.SkipLocalDiagnosticCheck,
        };
}
