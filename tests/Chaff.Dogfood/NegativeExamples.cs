using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Chaff.Dogfood;

// SLOP0008: a handwritten type contained in a single file.
public sealed class NegativeExamples : DocumentedBase
{
    // SLOP0001 and SLOP0002: this adds implementation information to its base contract.
    /// <summary>Writes progress to the audit stream using UTC timestamps.</summary>
    public override void Run() { }

    // SLOP0003: the method returns the task directly.
    public Task<int> FetchAsync() => Task.FromResult(1);

    // SLOP0004: every row exercises the same path.
    [Xunit.Theory]
    public string Format(int value) => value.ToString();

    // SLOP0005: a specific exception is asserted.
    public void AssertTimeout(Action action) => Xunit.Assert.Throws<TimeoutException>(action);

    // SLOP0006: the comment adds context the expression lacks.
    public string Host()
    {
        // The protocol requires the machine name for tenant routing.
        return Environment.MachineName;
    }

    // SLOP0007: And joins two nouns.
    public DateTime GetDateAndTime() => DateTime.UtcNow;

    // SLOP0009: one call uses the default and another supplies its own value.
    public int Read() => Offset() + Offset(2);
    private static int Offset(int step = 1) => step;

    // SLOP0010: the message identifies a single failure.
    public void Fail() => throw new InvalidOperationException("The token is expired.");

    // SLOP0011: the fallback changes the rendered text.
    public string NullFallback(string? value) => value ?? "actual fallback";

    // SLOP0012: the comment explains a test step.
    public bool GivenColdCache()
    {
        // Arrange the fixture with a cold cache.
        return false;
    }

    // SLOP0013: this helper is grouped by its containing type.
    private static class Helpers
    {
        public static void Record() { }
    }

    // SLOP0014: this catch records state in addition to logging.
    public void RecordFailure(ILogger logger)
    {
        try { Run(); }
        catch (Exception ex)
        {
            Helpers.Record();
            logger.LogError(ex, "The operation failed.");
            throw;
        }
    }

    // SLOP0015: the catch names the one failure it expects.
    public void ParseOrIgnore()
    {
        try { Run(); }
        catch (FormatException) { }
    }

    // SLOP0016: a state diagram, not a section banner.
    // Idle ---> Running
    public void Transition() { }

    // SLOP0017: the method yields to the scheduler.
    public async Task Start()
    {
        Run();
        await Task.Yield();
    }
}
