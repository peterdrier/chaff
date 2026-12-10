using Microsoft.CodeAnalysis.CSharp.Testing;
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

                private Task<string> FormatAsync(string s) => Task.FromResult(s);
            }
            """;
        return Test(source).RunAsync();
    }

    // EmptyCodeFixProvider: SLOP0003 deliberately has no fix.
    private static CSharpCodeFixTest<TrivialAsyncPassthroughAnalyzer, EmptyCodeFixProvider, DefaultVerifier> Test(string source) =>
        new() { TestCode = source };
}
