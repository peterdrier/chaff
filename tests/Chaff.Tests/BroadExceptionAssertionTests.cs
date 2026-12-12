using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;
using Xunit;

namespace Chaff.Tests;

public class BroadExceptionAssertionTests
{
    private const string Stubs = """
        using System;
        using System.Threading.Tasks;
        using Xunit;
        using FluentAssertions;

        namespace Xunit
        {
            public static class Assert
            {
                public static T Throws<T>(Action action) where T : Exception => default!;
                public static T Throws<T>(Action action, Func<T, string> inspector) where T : Exception => default!;
                public static T Throws<T>(string paramName, Action action) where T : ArgumentException => default!;
                public static Task<T> ThrowsAsync<T>(Func<Task> action) where T : Exception => Task.FromResult<T>(default!);
                public static Task<T> ThrowsAsync<T>(Func<Task> action, Func<T, string> inspector) where T : Exception => Task.FromResult<T>(default!);
            }
        }

        namespace FluentAssertions
        {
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
        }

        public class DomainValidationException : Exception { }

        """;

    [Fact]
    public Task ApplicationAssertWithSameName_IsIgnored() => Test(
        """
        using System;

        static class Assert
        {
            public static void Throws<T>() { }
        }

        class Application
        {
            void Run() => Assert.Throws<Exception>();
        }
        """).RunAsync();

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
    public Task InspectorsCheckTheExceptionEvenWhenDiscarded() => Test(
        Stubs + """
        public class ServiceTests
        {
            public async Task Check(Action act, Func<Task> asyncAct)
            {
                Assert.Throws<InvalidOperationException>(act, ex => ex.Message == "test" ? null : "wrong message");
                await Assert.ThrowsAsync<ArgumentException>(inspector: ex => ex.ParamName == "id" ? null : "wrong parameter", action: asyncAct);
                [|Assert.Throws<InvalidOperationException>(act)|];
                await [|Assert.ThrowsAsync<ArgumentException>(asyncAct)|];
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

    [Fact]
    public Task InjectedException_GetsSameInstanceAdvice()
    {
        var test = Test(Stubs + """
            public interface IRepo { Task ProvisionAsync(); }
            public static class StubExt { public static void ThrowsAsync(this Task call, Exception ex) { } }

            public class ProvisionTests
            {
                public async Task Provision_RollsBack(IRepo repo)
                {
                    repo.ProvisionAsync().ThrowsAsync(new InvalidOperationException("db down"));
                    Func<Task> act = () => repo.ProvisionAsync();
                    await {|#0:act.Should().ThrowAsync<InvalidOperationException>()|};
                }

                public void Other()
                {
                    Action act = () => { };
                    {|#1:Assert.Throws<InvalidOperationException>(act)|};
                }
            }
            """);
        test.ExpectedDiagnostics.Add(new DiagnosticResult(BroadExceptionAssertionAnalyzer.DiagnosticId, Microsoft.CodeAnalysis.DiagnosticSeverity.Info)
            .WithLocation(0)
            .WithArguments("InvalidOperationException", "this test injects that exception, so assert it is the same instance (.Which.Should().BeSameAs(injected)) or check its message (.WithMessage(...))"));
        test.ExpectedDiagnostics.Add(new DiagnosticResult(BroadExceptionAssertionAnalyzer.DiagnosticId, Microsoft.CodeAnalysis.DiagnosticSeverity.Info)
            .WithLocation(1)
            .WithArguments("InvalidOperationException", "assert on the exception message, parameter name, or inner exception as well"));
        return test.RunAsync();
    }

    [Fact]
    public Task InjectedLocalsThrowsAndSequences_GetSameInstanceAdvice()
    {
        var test = Test(Stubs + """
            public interface IRepo { Task ProvisionAsync(); void Save(); }
            public class Sequence { public Sequence ThenThrow(Exception ex) => this; }
            public static class StubExt
            {
                public static void ThrowsAsync(this Task call, Exception ex) { }
                public static Sequence FirstThrow(this IRepo repo, Exception ex) => new();
            }

            public class ProvisionTests
            {
                public async Task FromLocal(IRepo repo)
                {
                    var injected = new InvalidOperationException("db down");
                    repo.ProvisionAsync().ThrowsAsync(injected);
                    Func<Task> act = () => repo.ProvisionAsync();
                    await {|#0:act.Should().ThrowAsync<InvalidOperationException>()|};
                }

                public void FromThrow()
                {
                    Action act = () => throw new ArgumentException("bad");
                    {|#1:act.Should().Throw<ArgumentException>()|};
                }

                public void FromSequence(IRepo repo)
                {
                    repo.FirstThrow(new TimeoutException()).ThenThrow(new NotSupportedException());
                    Action act = () => repo.Save();
                    {|#2:Assert.Throws<NotSupportedException>(act)|};
                }

                public void OtherTypeInjected(IRepo repo)
                {
                    repo.FirstThrow(new TimeoutException());
                    Action act = () => repo.Save();
                    {|#3:Assert.Throws<InvalidOperationException>(act)|};
                }
            }
            """);
        const string injected = "this test injects that exception, so assert it is the same instance (.Which.Should().BeSameAs(injected)) or check its message (.WithMessage(...))";
        test.ExpectedDiagnostics.Add(Expected(0, "InvalidOperationException", injected));
        test.ExpectedDiagnostics.Add(Expected(1, "ArgumentException", injected));
        test.ExpectedDiagnostics.Add(Expected(2, "NotSupportedException", injected));
        test.ExpectedDiagnostics.Add(Expected(3, "InvalidOperationException", "assert on the exception message, parameter name, or inner exception as well"));
        return test.RunAsync();
    }

    [Fact]
    public Task TypeOnlyInjection_IsKept() => Test(
        Stubs + """
        public interface IRepo { void Save(); }
        public class Setup { public void Throws<T>() where T : Exception, new() { } public void Throws(Exception ex) { } }
        public static class StubExt { public static Setup Setup(this IRepo repo) => new(); }

        public class SaveTests
        {
            public void Generic(IRepo repo)
            {
                repo.Setup().Throws<InvalidOperationException>();
                Action act = () => repo.Save();
                act.Should().Throw<InvalidOperationException>();
            }

            public void GenericOfAnotherType(IRepo repo)
            {
                repo.Setup().Throws<NotSupportedException>();
                Action act = () => repo.Save();
                [|act.Should().Throw<InvalidOperationException>()|];
            }
        }
        """).RunAsync();

    [Fact]
    public Task WildcardMessages_CheckNothing() => Test(
        Stubs + """
        public class ServiceTests
        {
            public async Task Assertions()
            {
                Action act = () => { };
                Func<Task> asyncAct = () => Task.CompletedTask;

                [|act.Should().Throw<InvalidOperationException>()|].WithMessage("*");
                act.Should().Throw<InvalidOperationException>().WithMessage("");
                await [|asyncAct.Should().ThrowAsync<InvalidOperationException>()|].WithMessage("**");
                act.Should().Throw<InvalidOperationException>().WithMessage("*").WithParameterName("id");
                act.Should().Throw<InvalidOperationException>().WithMessage("*closed*");
                var discarded = [|act.Should().Throw<InvalidOperationException>()|].WithMessage("*");
                _ = discarded;
                var kept = act.Should().Throw<InvalidOperationException>().WithMessage("*");
                _ = kept.Which.Message;
            }
        }
        """).RunAsync();

    [Fact]
    public Task CapturedExceptionsNeverRead_AreFlagged() => Test(
        Stubs + """
        public class ServiceTests
        {
            public async Task Assertions(int mode)
            {
                Action act = () => { };
                Func<Task> asyncAct = () => Task.CompletedTask;

                var ex = [|Assert.Throws<InvalidOperationException>(act)|];
                var asyncEx = await [|Assert.ThrowsAsync<ArgumentException>(asyncAct)|];
                var discarded = [|Assert.Throws<Exception>(act)|];
                _ = discarded;
                var fluent = await [|asyncAct.Should().ThrowAsync<InvalidOperationException>()|];
                var plain = [|act.Should().Throw<NotSupportedException>()|];

                switch (mode)
                {
                    case 1:
                        var inSwitch = [|Assert.Throws<InvalidOperationException>(act)|];
                        break;
                }
            }
        }
        """).RunAsync();

    [Fact]
    public Task CapturedExceptionsThatAreRead_AreKept() => Test(
        Stubs + """
        public class ServiceTests
        {
            public async Task<Exception> Assertions(int mode)
            {
                Action act = () => { };
                Func<Task> asyncAct = () => Task.CompletedTask;

                var message = Assert.Throws<InvalidOperationException>(act);
                Check(message.Message);
                var passed = await Assert.ThrowsAsync<ArgumentException>(asyncAct);
                Check(passed);
                var captured = Assert.Throws<Exception>(act);
                Action later = () => Check(captured);
                var named = Assert.Throws<InvalidOperationException>(act);
                Check(nameof(named));
                var fluent = await asyncAct.Should().ThrowAsync<InvalidOperationException>();
                Check(fluent.Which);
                var overwritten = Assert.Throws<InvalidOperationException>(act);
                overwritten = null!;

                switch (mode)
                {
                    case 1:
                        var inSwitch = Assert.Throws<InvalidOperationException>(act);
                        break;
                    case 2:
                        inSwitch = null!;
                        Check(inSwitch);
                        break;
                }

                var returned = Assert.Throws<InvalidOperationException>(act);
                return returned;
            }

            public void UnderscoreVariableIsNotADiscard()
            {
                Action act = () => { };
                Exception _;
                var ex = Assert.Throws<Exception>(act);
                _ = ex;
                Check(_.Message);

                _ = Assert.Throws<InvalidOperationException>(act);
                Check(_.Message);
            }

            private static void Check(object value) { }
        }
        """).RunAsync();

    private static DiagnosticResult Expected(int location, string type, string advice) =>
        new DiagnosticResult(BroadExceptionAssertionAnalyzer.DiagnosticId, Microsoft.CodeAnalysis.DiagnosticSeverity.Info)
            .WithLocation(location)
            .WithArguments(type, advice);

    private static CSharpCodeFixTest<BroadExceptionAssertionAnalyzer, EmptyCodeFixProvider, DefaultVerifier> Test(string source) =>
        new() { TestCode = source };
}
