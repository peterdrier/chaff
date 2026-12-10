using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Chaff.Dogfood;

public sealed class PositiveExamples : DocumentedBase
{
    // SLOP0001: the summary repeats the name.
    /// <summary>Gets the name.</summary>
    public string Name { get; set; } = "";

    // SLOP0002: this exact copy is eligible for the inheritdoc fix.
    /// <summary>Writes progress to the audit stream.</summary>
    public override void Run() { }

    // SLOP0003: a single await over an exact Task<T> match.
    public async Task<int> PassThrough() => await Task.FromResult(1);

    // SLOP0004: dispatch on the theory parameter.
    [Xunit.Theory]
    public void TheoryDispatch(int value)
    {
        switch (value)
        {
            case 1: Console.WriteLine("one"); break;
            default: Console.WriteLine("other"); break;
        }
    }

    // SLOP0005: a broad exception type is the only assertion.
    public void BroadAssert(Action action) => Xunit.Assert.Throws<Exception>(action);

    public void Divider()
    {
        // The divider on the next line triggers SLOP0006.
        // ------------------------
        Name = "value";
    }

    // SLOP0007: two actions in the method name.
    public void ValidateAndSave() { }

    public void CallWithExplicitValue() => Optional("explicit");

    // SLOP0009: the only call explicitly passes a non-default value.
    private void Optional(string value = "unused") => Name = value;

    // SLOP0010: the message combines two failures.
    public void Fail() => throw new InvalidOperationException("The token is invalid or expired.");

    // SLOP0011: plain string interpolation renders null as empty.
    public string Render(string? value) => $"{value ?? ""}";

    // SLOP0012: the standalone scaffold label below.
    public void Scaffold()
    {
        // Arrange
        Name = "ready";
    }

    // SLOP0013: the region and its closing directive.
    #region Examples
    public string ReadName() => Name;
    #endregion

    // SLOP0014: the catch logs a constant message and rethrows.
    public void LoggedRethrow(ILogger logger)
    {
        try { Run(); }
        catch (Exception ex)
        {
            logger.LogError(ex, "The operation failed.");
            throw;
        }
    }

    // SLOP0015: the catch swallows every exception without a word.
    public void Swallow()
    {
        try { Run(); }
        catch { }
    }

    // SLOP0016: the titled banner below.
    // ── Helpers ──────────────
    public void Helper() { }

    // SLOP0017: the only await is an already-completed task.
    public async Task Start()
    {
        Run();
        await Task.CompletedTask;
    }
}

public abstract class DocumentedBase
{
    /// <summary>Writes progress to the audit stream.</summary>
    public virtual void Run() { }
}
