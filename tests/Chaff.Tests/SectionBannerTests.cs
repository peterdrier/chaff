using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;
using Xunit;

namespace Chaff.Tests;

public class SectionBannerTests
{
    [Fact]
    public Task TitledBanners_AreFlagged() => Test(
        """
        public class InboxTool
        {
            {|#0:// ── Actions ──────────────────────────────────────────────|}
            public void Archive() { }

            {|#1:// === Validation ===|}
            public void Validate() { }

            {|#2:// --- Public API ---|}
            public void Run()
            {
                {|#3:// ───── Inbound message (parsed from wire) ─────|}
                var count = 1;

                {|#4:// === Helpers|}
                count++;

                {|#5:// Write path: strip before serializing ────────|}
                count++;
            }

            {|#6:// ### Examples|}
            public void Sample() { }

            public int Count = 0; {|#7:// ━━━ Trailing ━━━|}
        }
        """,
        Expected(0, "Actions"),
        Expected(1, "Validation"),
        Expected(2, "Public API"),
        Expected(3, "Inbound message (parsed from wire)"),
        Expected(4, "Helpers"),
        Expected(5, "Write path: strip before serializing"),
        Expected(6, "Examples"),
        Expected(7, "Trailing")).RunAsync();

    [Fact]
    public Task DividersDocsHeadersDiagramsAndContinuations_AreKept() => Test(
        """
        // Copyright (c) Contoso. All rights reserved.
        // --- Licensed under the MIT license ---

        // ====================== Licensing ======================
        // Licensed under the Apache License, Version 2.0.

        public class Machine
        {
            // Pure dividers are SLOP0006's, and short ones are nobody's.
            // ------------------------------
            // ---
            // --- : ---

            /// <summary>
            /// --- Not a banner in a doc comment ---
            /// </summary>
            public void Run()
            {
                // A ---> B
                // A <--- B
                // ----> next state
                // The result is <---
                // -----BEGIN PUBLIC KEY-----
                // --flag and --verbose are CLI switches.
                // -- Two dashes is not a divider run.
                // TODO: ---
                // TODO --- remove after migration
                // Output: ===
                // See https://example.com/a--- for details
                // x === y is strict equality.
            }

            // ------ Idle ------
            //   |           |
            //   v           v
            // ------ Running ------
            public void Diagram() { }

            // === Start ===
            // Idle -> Running
            public void Arrow() { }

            // | Name | Value |
            // |------|-------|
            // ===== Table =====
            public void Table() { }

            public int Row; // === Table fields ===
                            // | Name | Value |
            public int Value;

            /* --- A block comment is not a // banner --- */
            public void Block() { }

            // The opening line of a wrapped banner reports once; its closing line does not.
            {|#0:// ── 3. Multi-turn conversation continuity: stateless calls have no|}
            //        server-side conversation to resume ──────────
            public void Wrapped() { }

            // A clause-scoped negation must not fabricate a success; check the
            // clause boundary, not "20 chars before only". ===
            public void Prose() { }

            //// ---- Four slashes ----
            public void Slashes() { }
        }
        """,
        Expected(0, "3. Multi-turn conversation continuity: stateless calls have no")).RunAsync();

    [Theory]
    [InlineData(" ── Helpers ──", "Helpers")]
    [InlineData(" === Helpers", "Helpers")]
    [InlineData(" Helpers ~~~", "Helpers")]
    [InlineData(" *** Important ***", "Important")]
    [InlineData(" ___ Notes ___", "Notes")]
    [InlineData(" ••• Notes", "Notes")]
    [InlineData(" ··· Notes ···", "Notes")]
    [InlineData(" ── Step 4: retry ── ", "Step 4: retry")]
    public void Titles(string body, string title)
    {
        Assert.True(SectionBannerAnalyzer.TryGetTitle(body, out var actual, out _));
        Assert.Equal(title, actual);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(" ---")]
    [InlineData(" ----------")]
    [InlineData(" --- ---")]
    [InlineData(" ── ── ──")]
    [InlineData(" ---Helpers---")]
    [InlineData(" ---> Helpers")]
    [InlineData(" Helpers <---")]
    [InlineData(" -=- Helpers")]
    [InlineData(" --- -- ---")]
    [InlineData(" FIXME ---")]
    [InlineData(" Label: ---")]
    [InlineData(" *** Make string invalid by stripping quotes")]
    [InlineData(" Important ***")]
    public void NotTitles(string body) => Assert.False(SectionBannerAnalyzer.TryGetTitle(body, out _, out _));

    private static DiagnosticResult Expected(int location, string title) =>
        new DiagnosticResult(SectionBannerAnalyzer.DiagnosticId, Microsoft.CodeAnalysis.DiagnosticSeverity.Info)
            .WithLocation(location)
            .WithArguments(title);

    private static CSharpCodeFixTest<SectionBannerAnalyzer, EmptyCodeFixProvider, DefaultVerifier> Test(string source, params DiagnosticResult[] expected)
    {
        var test = new CSharpCodeFixTest<SectionBannerAnalyzer, EmptyCodeFixProvider, DefaultVerifier> { TestCode = source };
        test.ExpectedDiagnostics.AddRange(expected);
        return test;
    }
}
