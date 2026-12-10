using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;
using Xunit;

namespace Chaff.Tests;

public class LogAndRethrowTests
{
    private const string Stubs = """
        using System;
        using Microsoft.Extensions.Logging;

        namespace Microsoft.Extensions.Logging
        {
            public interface ILogger { }
            public interface ILogger<T> : ILogger { }

            public static class LoggerExtensions
            {
                public static void LogError(this ILogger logger, Exception exception, string message, params object[] args) { }
                public static void LogWarning(this ILogger logger, Exception exception, string message, params object[] args) { }
                public static void LogError(this ILogger logger, string message, params object[] args) { }
            }
        }

        public class OtherLogger
        {
            public void LogError(Exception exception, string message) { }
        }

        """;

    [Fact]
    public Task LogThenBareRethrow_IsFlagged() => Test(
        Stubs + """
        public class SyncLegalDocumentsJob
        {
            private const string Failed = "Error syncing legal documents";
            private readonly ILogger<SyncLegalDocumentsJob> _logger = null!;

            public void Run()
            {
                try { Sync(); }
                [|catch|] (Exception ex)
                {
                    _logger.LogError(ex, "Error syncing legal documents");
                    throw;
                }

                try { Sync(); }
                [|catch|] (InvalidOperationException e)
                {
                    _logger.LogWarning(e, Failed);
                    throw;
                }
            }

            private void Sync() { }
        }
        """).RunAsync();

    [Fact]
    public Task OwnMessageOrConstantArguments_AreFlagged() => Test(
        Stubs + """
        public class Job
        {
            private const int Code = 42;
            private readonly ILogger _logger = null!;

            public void Run()
            {
                try { } [|catch|] (Exception ex) { _logger.LogError(ex, ex.Message); throw; }
                try { } [|catch|] (Exception ex) { _logger.LogError(ex, "Failed in {Method}", nameof(Run)); throw; }
                try { } [|catch|] (Exception ex) { _logger.LogWarning(ex, "Failed {Code} {Step} {Value}", Code, "sync", null); throw; }
                try { } [|catch|] (Exception ex) { _logger.LogError(ex, ex.Message, nameof(Run)); throw; }
            }
        }
        """).RunAsync();

    [Fact]
    public Task CatchesThatDoMoreOrSayMore_AreKept() => Test(
        Stubs + """
        public class Job
        {
            private readonly ILogger _logger = null!;
            private readonly OtherLogger _other = new();

            public void Run(int id)
            {
                // Structured data the outer handler does not have.
                try { } catch (Exception ex) { _logger.LogError(ex, "Sync failed for {Id}", id); throw; }

                // One runtime value among constants.
                try { } catch (Exception ex) { _logger.LogError(ex, "Failed in {Method} for {Id}", nameof(Run), id); throw; }

                // Another exception's message, or a message built at run time.
                try { } catch (Exception ex) { _logger.LogError(ex, ex.InnerException!.Message); throw; }
                try { } catch (Exception ex) { _logger.LogError(ex, $"Sync failed for {id}"); throw; }

                // More work than logging.
                try { } catch (Exception ex) { _logger.LogError(ex, "Sync failed"); Cleanup(); throw; }

                // Wraps instead of rethrowing.
                try { } catch (Exception ex) { _logger.LogError(ex, "Sync failed"); throw new InvalidOperationException("Sync failed", ex); }

                // Logs without the exception.
                try { } catch (Exception) { _logger.LogError("Sync failed"); throw; }

                // Not Microsoft.Extensions.Logging.
                try { } catch (Exception ex) { _other.LogError(ex, "Sync failed"); throw; }

                // No rethrow: the exception is handled here.
                try { } catch (Exception ex) { _logger.LogError(ex, "Sync failed"); }
            }

            private void Cleanup() { }
        }
        """).RunAsync();

    [Fact]
    public void Rule_IsOffByDefault()
    {
        // People keep a log-and-rethrow on purpose for a breakpoint or a stack trace; SLOP0014 is opt-in.
        var descriptor = Assert.Single(new LogAndRethrowAnalyzer().SupportedDiagnostics);
        Assert.False(descriptor.IsEnabledByDefault);
    }

    private static CSharpCodeFixTest<LogAndRethrowAnalyzer, EmptyCodeFixProvider, DefaultVerifier> Test(string source) =>
        new() { TestCode = source };
}
