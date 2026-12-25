using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;
using Xunit;

namespace Chaff.Tests;

public class FakeAsyncTests
{
    [Fact]
    public Task CompletedTaskAwaits_AreFlagged() => Test(
        """
        using System;
        using System.Collections.Generic;
        using System.Threading;
        using System.Threading.Tasks;

        public class Channel
        {
            private Task _loop = Task.CompletedTask;

            public {|#0:async|} Task StartAsync(CancellationToken ct)
            {
                _loop = Task.Delay(1, ct);
                await Task.CompletedTask;
            }

            public {|#1:async|} Task<string[]> ListAsync(IEnumerable<string> names)
            {
                await Task.CompletedTask;
                return new List<string>(names).ToArray();
            }

            public {|#2:async|} Task<int> ExecuteAsync(int type)
            {
                var value = await Task.FromResult(type);
                return value + await Task.FromResult<int>(1);
            }

            public {|#3:async|} ValueTask PingAsync()
            {
                await ValueTask.CompletedTask;
                await default(ValueTask);
                await new ValueTask();
                await new ValueTask<int>(1);
                await ValueTask.FromResult(2);
            }

            public {|#4:async|} Task StopAsync() => await Task.CompletedTask.ConfigureAwait(false);

            public {|#7:async|} Task NonYieldingOptionsAsync() =>
                await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.None);

            public {|#8:async|} Task<int> ConfiguredGenericTaskAsync() => await Task.FromResult(1).ConfigureAwait(true);

            public {|#9:async|} ValueTask<int> ConfiguredGenericValueTaskAsync() => await ValueTask.FromResult(1).ConfigureAwait(false);

            public {|#5:async|} void OnClick(object sender, EventArgs e)
            {
                Console.WriteLine(sender);
                await (Task.CompletedTask);
            }

            public void Locals()
            {
                {|#6:async|} Task LocalAsync()
                {
                    Console.WriteLine("local");
                    await Task.CompletedTask;
                }
                _ = LocalAsync();
            }
        }
        """,
        Expected(0, "method 'StartAsync'"),
        Expected(1, "method 'ListAsync'"),
        Expected(2, "method 'ExecuteAsync'"),
        Expected(3, "method 'PingAsync'"),
        Expected(4, "method 'StopAsync'"),
        Expected(5, "method 'OnClick'"),
        Expected(6, "local function 'LocalAsync'"),
        Expected(7, "method 'NonYieldingOptionsAsync'"),
        Expected(8, "method 'ConfiguredGenericTaskAsync'"),
        Expected(9, "method 'ConfiguredGenericValueTaskAsync'")).RunAsync();

    [Fact]
    public Task ConfigureAwaitOutsideFramework_IsKept() => Test(
        """
        using System.Runtime.CompilerServices;
        using System.Threading.Tasks;

        public static class TaskExtensions
        {
            public static YieldAwaitable ConfigureAwait(this Task task, bool yield) => Task.Yield();
        }

        public class Consumer
        {
            public async Task RunAsync() => await Task.CompletedTask.ConfigureAwait(yield: true);
        }
        """).RunAsync();

    [Fact]
    public Task ShadowedConfigureAwaitOptions_DoesNotAffectBooleanProof() => Test(
        """
        using System.Threading.Tasks;

        namespace System.Threading.Tasks
        {
            public enum ConfigureAwaitOptions : ulong { ForceYielding = ulong.MaxValue }
        }

        public class Consumer
        {
            public {|#0:async|} Task RunAsync() => await Task.CompletedTask.ConfigureAwait(false);
        }
        """,
        Expected(0, "method 'RunAsync'")).RunAsync();

    // A delegate often has to be Task-returning and faked, above all in tests.
    [Fact]
    public Task LambdasAndAnonymousMethods_AreKept() => Test(
        """
        using System;
        using System.Threading.Tasks;

        public class Channel
        {
            public void Locals()
            {
                Func<Task> lambda = async () => { Console.WriteLine("lambda"); await Task.CompletedTask; };
                Func<int, Task<int>> simple = async x => await Task.FromResult(x);
                Func<Task> anonymous = async delegate { await Task.CompletedTask; };
            }
        }
        """).RunAsync();

    [Fact]
    public Task RealAwaitsIteratorsAndSlop0003Shapes_AreKept() => Test(
        """
        using System;
        using System.Collections.Generic;
        using System.IO;
        using System.Threading;
        using System.Threading.Tasks;

        public class Channel
        {
            // A real await alongside the completed one.
            public async Task MixedAsync()
            {
                await Task.CompletedTask;
                await Task.Delay(1);
            }

            public async Task YieldAsync() => await Task.Yield();

            // ConfigureAwaitOptions.ForceYielding (or non-constant options) genuinely yields.
            public async Task ForceYieldAsync() =>
                await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);

            public async Task CombinedForceYieldAsync() =>
                await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding | ConfigureAwaitOptions.ContinueOnCapturedContext);

            public async Task DynamicOptionsAsync(ConfigureAwaitOptions options) =>
                await Task.CompletedTask.ConfigureAwait(options);

            // Async iterators: `await Task.CompletedTask` silences CS1998 in a legitimate shape.
            public async IAsyncEnumerable<int> StreamAsync()
            {
                yield return 1;
                await Task.CompletedTask;
            }

            public async IAsyncEnumerable<int> EmptyAsync()
            {
                await Task.CompletedTask;
                yield break;
            }

            // await foreach and await using are real awaits.
            public async Task ConsumeAsync(IAsyncEnumerable<int> source)
            {
                await foreach (var item in source)
                    Console.WriteLine(item);
                await Task.CompletedTask;
            }

            public async Task DisposeAsync(Stream stream)
            {
                await using var owned = stream;
                await Task.CompletedTask;
            }

            public async Task DisposeBlockAsync(Stream stream)
            {
                await using (stream) { }
                await Task.CompletedTask;
            }

            // The await lives in a nested function; the outer method awaits something real.
            public async Task OuterAsync()
            {
                Func<Task> inner = async () => await Task.Delay(1);
                await inner();
            }

            // ValueTask<T> wrapping a real task is not completed.
            public async Task WrapAsync(Task<int> task) => await new ValueTask<int>(task);

            // SLOP0003 already reports a single await of exactly the return type.
            public async Task<int> PassThroughAsync() => await Task.FromResult(1);
            public async Task CompletedPassThroughAsync() { await Task.CompletedTask; }

            // No await at all is CS1998, not this rule.
            #pragma warning disable CS1998
            public async Task NoAwaitAsync() { }
            #pragma warning restore CS1998

            // The inactive branch awaits real work in another build.
            public async Task<int> ConditionalAsync()
            {
        #if NEVER_DEFINED
                await Task.Delay(1);
        #endif
                return await Task.FromResult(1);
            }

            // A Task-returning method without async.
            public Task DirectAsync() => Task.CompletedTask;

            // Something else named CompletedTask or FromResult.
            public async Task LookalikeAsync()
            {
                await Fake.CompletedTask;
                await Fake.FromResult(1);
            }
        }

        public static class Fake
        {
            public static Task CompletedTask => Task.Delay(1);
            public static Task FromResult(int value) => Task.Delay(value);
        }
        """).RunAsync();

    private static DiagnosticResult Expected(int location, string kind) =>
        new DiagnosticResult(FakeAsyncAnalyzer.DiagnosticId, Microsoft.CodeAnalysis.DiagnosticSeverity.Info)
            .WithLocation(location)
            .WithArguments(kind);

    private static CSharpCodeFixTest<FakeAsyncAnalyzer, EmptyCodeFixProvider, DefaultVerifier> Test(string source, params DiagnosticResult[] expected)
    {
        var test = new CSharpCodeFixTest<FakeAsyncAnalyzer, EmptyCodeFixProvider, DefaultVerifier>
        {
            TestCode = source,
            ReferenceAssemblies = ReferenceAssemblies.Net.Net80,
        };
        test.ExpectedDiagnostics.AddRange(expected);
        return test;
    }
}
