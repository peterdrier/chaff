using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;
using Xunit;

namespace Chaff.Tests;

public class BroadExceptionAssertionTests
{
    private const string Stubs = """
        using System;
        using System.Threading.Tasks;

        public static class Assert
        {
            public static T Throws<T>(Action action) where T : Exception => default!;
            public static T Throws<T>(string paramName, Action action) where T : ArgumentException => default!;
            public static Task<T> ThrowsAsync<T>(Func<Task> action) where T : Exception => Task.FromResult<T>(default!);
        }

        public class ExceptionAssertions<T>
        {
            public T Which => default!;
            public ExceptionAssertions<T> WithMessage(string pattern) => this;
            public ExceptionAssertions<T> Where(Func<T, bool> predicate) => this;
            public ExceptionAssertions<T> WithParameterName(string name) => this;
            public ExceptionAssertions<T> WithInnerException<TInner>() => this;
        }

        public class ActionAssertions
        {
            public ExceptionAssertions<T> Throw<T>() where T : Exception => new();
            public Task<ExceptionAssertions<T>> ThrowAsync<T>() where T : Exception => Task.FromResult(new ExceptionAssertions<T>());
        }

        public static class FluentExt
        {
            public static ActionAssertions Should(this Action action) => new();
            public static ActionAssertions Should(this Func<Task> action) => new();
            public static Task<ExceptionAssertions<T>> WithMessage<T>(this Task<ExceptionAssertions<T>> task, string pattern) => task;
        }

        public class DomainValidationException : Exception { }

        """;

    [Fact]
    public Task DiscardedBroadThrows_AreFlagged() => Test(
        Stubs + """
        public class ServiceTests
        {
            public async Task BadAssertions()
            {
                Action act = () => { };
                Func<Task> asyncAct = () => Task.CompletedTask;

                [|Assert.Throws<Exception>(act)|];
                [|Assert.Throws<InvalidOperationException>(act)|];
                await [|Assert.ThrowsAsync<ArgumentException>(asyncAct)|];
                _ = [|Assert.Throws<ArgumentOutOfRangeException>(act)|];
                [|act.Should().Throw<NotSupportedException>()|];
                await [|asyncAct.Should().ThrowAsync<InvalidOperationException>()|];
            }
        }
        """).RunAsync();

    [Fact]
    public Task SpecificExceptionsAssignedOrChained_AreKept() => Test(
        Stubs + """
        public class ServiceTests
        {
            public async Task GoodAssertions()
            {
                Action act = () => { };
                Func<Task> asyncAct = () => Task.CompletedTask;

                Assert.Throws<DomainValidationException>(act);
                Assert.Throws<ArgumentException>("id", act);
                var ex = Assert.Throws<InvalidOperationException>(act);
                var asyncEx = await Assert.ThrowsAsync<InvalidOperationException>(asyncAct);
                act.Should().Throw<InvalidOperationException>().WithMessage("*closed*");
                act.Should().Throw<ArgumentException>().WithParameterName("id");
                act.Should().Throw<Exception>().Where(e => e.Message.Length > 0);
                act.Should().Throw<InvalidOperationException>().WithInnerException<DomainValidationException>();
                var which = act.Should().Throw<InvalidOperationException>().Which;
                await asyncAct.Should().ThrowAsync<InvalidOperationException>().WithMessage("*boom*");
                var kept = act.Should().Throw<Exception>();
                _ = (ex, asyncEx, which, kept);
            }
        }
        """).RunAsync();

    private static CSharpCodeFixTest<BroadExceptionAssertionAnalyzer, EmptyCodeFixProvider, DefaultVerifier> Test(string source) =>
        new() { TestCode = source };
}
