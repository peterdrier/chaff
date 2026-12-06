// Minimal API shapes for analyzer examples. This assembly is a build fixture.
using System;

namespace Xunit
{
    public sealed class TheoryAttribute : Attribute { }

    public static class Assert
    {
        public static T Throws<T>(Action action) where T : Exception => throw new NotImplementedException();
    }
}

namespace Microsoft.Extensions.Logging
{
    public interface ILogger { }

    public static class LoggerExtensions
    {
        public static void LogError(this ILogger logger, Exception exception, string message) { }
    }
}
