using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;
using Xunit;

namespace Chaff.Tests;

public class JoinedCauseMessageTests
{
    private const string Stubs = """
        using System;

        public interface ILogger { }

        public static class LoggerExtensions
        {
            public static void LogError(this ILogger logger, string message, params object[] args) { }
            public static void LogWarning(this ILogger logger, string message, params object[] args) { }
            public static void LogCritical(this ILogger logger, string message, params object[] args) { }
            public static void LogInformation(this ILogger logger, string message, params object[] args) { }
        }

        """;

    [Fact]
    public Task JoinedCauseMessagesInExceptionsAndErrorLogs_AreFlagged() => Test(
        Stubs + """
        public class AuthService
        {
            public void Check(ILogger logger, string token)
            {
                _ = new InvalidOperationException([|"Token is invalid or expired."|]);
                _ = new UnauthorizedAccessException([|$"Resource {token} was not found or unauthorized"|]);
                logger.LogError([|"Session is missing or closed"|]);
                logger.LogWarning([|"Account is disabled or forbidden"|]);
                logger.LogCritical([|"Config file is unknown or corrupt"|]);
            }
        }
        """).RunAsync();

    [Fact]
    public Task SpecificMessagesAndNonErrorContexts_AreKept() => Test(
        Stubs + """
        public class AuthService
        {
            public string Check(ILogger logger)
            {
                _ = new InvalidOperationException("Token has expired.");
                _ = new ArgumentException("Provide either email or phone.");
                logger.LogError("Failed to parse token signature.");
                logger.LogInformation("Token was invalid or expired; refreshing.");
                return "Token is invalid or expired.";
            }
        }
        """).RunAsync();

    private static CSharpCodeFixTest<JoinedCauseMessageAnalyzer, EmptyCodeFixProvider, DefaultVerifier> Test(string source) =>
        new() { TestCode = source };
}
