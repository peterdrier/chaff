using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Testing;
using Xunit;

namespace Chaff.Tests;

public class TrivialAsyncPassthroughTests
{
    [Fact]
    public Task ExpressionAndBlockPassthroughs_AreFlagged() => Test(
        """
        using System.Threading.Tasks;

        public class Client
        {
            private Task<string> FetchAsync() => Task.FromResult("");
            private Task PingAsync() => Task.CompletedTask;

            public [|async|] Task<string> GetAsync() => await FetchAsync();

            public [|async|] Task<string> GetBlockAsync()
            {
                return await FetchAsync();
            }

            public [|async|] Task RunAsync()
            {
                await PingAsync();
            }

            [|async|] Task RunPrivateAsync() => await PingAsync();
        }
        """).RunAsync();

    [Fact]
    public Task TestSetupAndBenchmarkMethods_AreKept() => Test(
        """
        using System;
        using System.Threading.Tasks;

        public class FactAttribute : Attribute { }
        public class CustomFactAttribute : FactAttribute { }
        public class SetUpAttribute : Attribute { }
        public class TestCleanupAttribute : Attribute { }
        public class BenchmarkAttribute : Attribute { }
        public class GlobalSetupAttribute : Attribute { }
        public class ArgumentsAttribute : Attribute { }
        public class ObsoleteMarkerAttribute : Attribute { }

        public class ClientTests
        {
            private Task PingAsync() => Task.CompletedTask;
            private Task<int> CountAsync() => Task.FromResult(1);

            [Fact]
            public async Task Ping() => await PingAsync();

            [CustomFact]
            public async Task PingCustom() => await PingAsync();

            [SetUp]
            public async Task SetUp() => await PingAsync();

            [TestCleanup]
            public async Task Cleanup() => await PingAsync();

            [Benchmark]
            public async Task<int> Count() => await CountAsync();

            [GlobalSetup]
            public async Task Global() => await PingAsync();

            [Arguments]
            public async Task TUnitCase() => await PingAsync();

            [ObsoleteMarker]
            public [|async|] Task Helper() => await PingAsync();
        }
        """).RunAsync();

    [Fact]
    public Task NonTrivialOrMismatchedAsyncMethods_AreKept()
    {
        const string source = """
            #nullable enable
            using System;
            using System.Threading.Tasks;

            public class Client
            {
                private Task<string> FetchAsync() => Task.FromResult("");
                private Task<int> CountAsync() => Task.FromResult(1);
                private ValueTask<string> FetchValueAsync() => new("");
                private IDisposable Open() => null!;

                public async Task<string> WithUsingAsync()
                {
                    using var scope = Open();
                    return await FetchAsync();
                }

                public async Task<string> WithTryAsync()
                {
                    try
                    {
                        return await FetchAsync();
                    }
                    catch (Exception)
                    {
                        return "";
                    }
                }

                public async ValueTask<string> ValueTaskReturnAsync() => await FetchValueAsync();

                public async Task<string> ValueTaskAwaitedAsync() => await FetchValueAsync();

                public async Task WideningTaskAsync() => await CountAsync();

                public async Task<string?> NullableMismatchAsync() => await FetchAsync();

                public async Task<string> WithConfigureAwaitAsync() => await FetchAsync().ConfigureAwait(false);

                public async Task<string> NestedAwaitAsync() => await FormatAsync(await FetchAsync());

                public async Task DoubleAwaitAsync() => await await Task.FromResult(Task.CompletedTask);

                private Task<string> FormatAsync(string s) => Task.FromResult(s);
            }
            """;
        return Test(source).RunAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BothRules_KeepAlternateBodiesAndReportEachUnconditionalMethodOnce(bool alternate)
    {
        const string source = """
            using System;
            using System.Threading.Tasks;

            public class FactAttribute : Attribute { }
            public class CustomFactAttribute : FactAttribute { }

            public class Client
            {
                public async Task<int> BlockAsync()
                {
            #if ALTERNATE
                    await Task.Yield();
            #endif
                    return await Task.FromResult(1);
                }

                public async Task<int> WholeArrowFirstAsync()
            #if ALTERNATE
                    => await Task.FromResult(1);
            #else
                    => await Task.Run(() => 1);
            #endif

                public async Task<int> WholeArrowLastAsync()
            #if ALTERNATE
                    => await Task.Run(() => 1);
            #else
                    => await Task.FromResult(1);
            #endif

                public async ValueTask WholeBlockAsync()
            #if ALTERNATE
                { await ValueTask.CompletedTask; }
            #else
                { await Task.Yield(); }
            #endif

                public async Task ExpressionsAsync()
                {
                    async ValueTask LocalAsync()
            #if ALTERNATE
                        => await Task.Yield();
            #else
                        => await ValueTask.CompletedTask;
            #endif
                    Func<ValueTask> work = async ()
            #if ALTERNATE
                        => await ValueTask.CompletedTask;
            #else
                        => await Task.Yield();
            #endif
                    await LocalAsync();
                    await work();
                }

                public async Task OverlapAsync() => await Task.CompletedTask;

                [CustomFact]
                public async Task<int> FrameworkAsync() => await Task.FromResult(1);

                public async ValueTask CompletedOnlyAsync() => await ValueTask.CompletedTask;
            }
            """;

        var symbols = alternate ? new[] { "ALTERNATE" } : Array.Empty<string>();
        var tree = CSharpSyntaxTree.ParseText(source, CSharpParseOptions.Default.WithPreprocessorSymbols(symbols));
        var compilation = CSharpCompilation.Create("AsyncRules", new[] { tree },
            new[] { MetadataReference.CreateFromFile(typeof(object).Assembly.Location) },
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.DoesNotContain(compilation.GetDiagnostics(), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        var analyzers = ImmutableArray.Create<DiagnosticAnalyzer>(new TrivialAsyncPassthroughAnalyzer(), new FakeAsyncAnalyzer());
        var diagnostics = await compilation.WithAnalyzers(analyzers).GetAnalyzerDiagnosticsAsync();

        var root = tree.GetRoot();
        Assert.Equal(
            new[]
            {
                ("OverlapAsync", TrivialAsyncPassthroughAnalyzer.DiagnosticId),
                ("FrameworkAsync", FakeAsyncAnalyzer.DiagnosticId),
                ("CompletedOnlyAsync", FakeAsyncAnalyzer.DiagnosticId),
            },
            diagnostics.OrderBy(diagnostic => diagnostic.Location.SourceSpan.Start)
                .Select(diagnostic => (root.FindToken(diagnostic.Location.SourceSpan.Start).Parent is MethodDeclarationSyntax method
                    ? method.Identifier.ValueText
                    : diagnostic.ToString(), diagnostic.Id)));
    }

    // EmptyCodeFixProvider: SLOP0003 deliberately has no fix.
    private static CSharpCodeFixTest<TrivialAsyncPassthroughAnalyzer, EmptyCodeFixProvider, DefaultVerifier> Test(string source) =>
        new() { TestCode = source };
}
