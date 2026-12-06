using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;
using Xunit;

namespace Chaff.Tests;

public class TrivialAsyncPassthroughTests
{
    [Fact]
    public Task ExpressionAndBlockPassthroughs_AreSimplified() => Test(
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
        """,
        """
        using System.Threading.Tasks;

        public class Client
        {
            private Task<string> FetchAsync() => Task.FromResult("");
            private Task PingAsync() => Task.CompletedTask;

            public Task<string> GetAsync() => FetchAsync();

            public Task<string> GetBlockAsync()
            {
                return FetchAsync();
            }

            public Task RunAsync()
            {
                return PingAsync();
            }

            Task RunPrivateAsync() => PingAsync();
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
        return Test(source, source).RunAsync();
    }

    private static CSharpCodeFixTest<TrivialAsyncPassthroughAnalyzer, TrivialAsyncPassthroughCodeFix, DefaultVerifier> Test(string source, string fixedSource) =>
        new() { TestCode = source, FixedCode = fixedSource };
}
