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

    [Fact]
    public void HasNoCodeFix()
    {
        // Dropping async/await changes when exceptions surface, so SLOP0003 must never ship an autofix.
        var fixers = typeof(RedundantDocCodeFix).Assembly.GetTypes()
            .Where(t => typeof(Microsoft.CodeAnalysis.CodeFixes.CodeFixProvider).IsAssignableFrom(t) && !t.IsAbstract)
            .Select(t => (Microsoft.CodeAnalysis.CodeFixes.CodeFixProvider)Activator.CreateInstance(t)!);
        Assert.DoesNotContain(fixers, f => f.FixableDiagnosticIds.Contains(TrivialAsyncPassthroughAnalyzer.DiagnosticId));
    }

    // EmptyCodeFixProvider: SLOP0003 deliberately has no fix (see HasNoCodeFix).
    private static CSharpCodeFixTest<TrivialAsyncPassthroughAnalyzer, EmptyCodeFixProvider, DefaultVerifier> Test(string source) =>
        new() { TestCode = source };
}
