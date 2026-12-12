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
                _ = new FormatException([|"Token is malformed or expired"|]);
                _ = new UnauthorizedAccessException([|"Key was revoked or invalid"|]);
                logger.LogError([|"Access denied or forbidden"|]);
                logger.LogWarning([|"Tenant not found or does not exist"|]);
                _ = new InvalidOperationException([|"Queue does not exist or is disabled"|]);
                _ = new UnauthorizedAccessException([|"Token is invalid/expired"|]);
                logger.LogError([|"Archive is missing / corrupt"|]);
                _ = new InvalidOperationException([|"Token is either invalid or expired."|]);
                _ = new InvalidOperationException([|"Token is not valid or has expired."|]);
                logger.LogWarning([|"Session expired or no longer valid"|]);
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
                _ = new FormatException("Header is malformed.");
                _ = new UnauthorizedAccessException("Access denied for role admin or owner.");
                _ = new InvalidOperationException("Key was revoked; create a new one or contact support.");
                logger.LogError("File does not exist or is empty");
                logger.LogError("Permission denied or not requested yet");
                _ = new ArgumentException("Value must be valid or invalid, not unset.");
                _ = new ArgumentException("Token is not valid.");
                _ = new ArgumentException("Token is not validated or missing.");
                _ = new ArgumentException("Status is missing; see /invalid-tokens for help.");
                logger.LogError("Path api/expired/items failed");
                return "Token is invalid or expired.";
            }
        }
        """).RunAsync();

    private static CSharpCodeFixTest<JoinedCauseMessageAnalyzer, EmptyCodeFixProvider, DefaultVerifier> Test(string source) =>
        new() { TestCode = source };
}
