using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;
using Xunit;

namespace Chaff.Tests;

public class RestatingCommentTests
{
    [Fact]
    public Task RestatingCommentAndScaffoldTrivia_AreReported() => Test(
        """
        public class OrderService
        {
            public string LoadOrder(int orderId)
            {
                {|SLOP0012:// Arrange|}
                var orderName = GetOrderName(orderId);
                {|SLOP0012:// Act|}
                {|SLOP0006:// Save the order name|}
                SaveOrderName(orderName);
                {|SLOP0012:// Assert|}
                {|SLOP0006:// ------------------------|}
                {|SLOP0006:// Return the order name|}
                return orderName;
            }

            private string GetOrderName(int orderId) => "";
            private void SaveOrderName(string orderName) { }
        }
        """).RunAsync();

    [Fact]
    public Task Regions_AreReportedWhenEnabled()
    {
        // SLOP0013 has no fix: removing a team's regions, or turning them into comments, is not better for that team.
        const string source = """
            public class Account
            {
                {|SLOP0013:#region Fields|}

                private int _a;

                {|SLOP0013:#endregion|}
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task CallerLineNumberDoesNotSuppressTheDiagnostic() => Test(
        """
        using System.Runtime.CompilerServices;

        public class Example
        {
            static int Line([CallerLineNumber] int n = 0) => n;

            static int Run()
            {
                {|SLOP0012:// Arrange|}
                return Line();
            }
        }
        """).RunAsync();

    [Fact]
    public Task SectionHeadingsAndOneWordLabels_AreKept()
    {
        const string source = """
            using System.Collections.Generic;

            public class Extended
            {
                public int? RestrictedDateListId { get; set; }
                public List<string> CustomerSecurityDetails { get; } = new();
            }

            public class ReferenceDataService
            {
                public void Load(Extended extendedHorizonDbo, string passengers)
                {
                    // Get restricted dates
                    if (extendedHorizonDbo.RestrictedDateListId.HasValue)
                    {
                        var dates = Fetch(extendedHorizonDbo.RestrictedDateListId.Value);
                        Store(dates);
                    }

                    // Security details
                    foreach (var securityDetail in extendedHorizonDbo.CustomerSecurityDetails)
                    {
                        Store(securityDetail);
                        Store(securityDetail);
                    }

                    // passengers
                    Store(passengers);
                }

                private string Fetch(int id) => "";
                private void Store(string value) { }
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task MeaningfulCommentsDirectivesAndMultilineBlocks_AreKept()
    {
        const string source = """
            public class OrderService
            {
                public string LoadOrder(int orderId)
                {
                    // TODO: cache this once redis lands
                    // arch: orders stay scoped to the tenant
                    // See https://example.com/docs/orders for the wire format
                    var orderName = GetOrderName(orderId);

                    // First line of an explanation block.
                    // Get the order name.
                    SaveOrderName(orderName);

                    // Avoid calling twice because downstream deduplication is off.
                    SaveOrderName(orderName);

                    // Retry at most 3 times on transient timeouts.
                    SaveOrderName(orderName);

                    // Must not return null.
                    return orderName;
                }

                private string GetOrderName(int orderId) => "";
                private void SaveOrderName(string orderName) { }
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task OneTokenLabelsAndNotation_AreKept()
    {
        const string source = """
            using System;

            public class PetaPoco { }

            public class Mapper
            {
                public void Map(int[] items, int index, int count, int total, string state, string next)
                {
                    // PetaPoco
                    var petaPoco = new PetaPoco();

                    // XmlAttribute
                    var xmlAttribute = ReadXmlAttribute();

                    // count == total
                    Check(count == total);

                    // items[index]
                    var item = items[index];

                    // state -> next
                    Move(state, next);

                    // floor(index / 2)
                    var half = Math.Floor(index / 2.0);

                    // index + count
                    Check(index + count > total);

                    {|SLOP0006:// Move state to next|}
                    Move(state, next);
                }

                private string ReadXmlAttribute() => "";
                private void Check(bool value) { }
                private void Move(string state, string next) { }
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task DividersFramingLicensesOrDiagrams_AreKept()
    {
        const string source = """
            // ----------------------------------------
            // Copyright (c) Example. All rights reserved.
            // ----------------------------------------

            /* ==========================================
             * Licensed under the MIT License.
             */
            // ==========================================

            {|SLOP0006:// ----------------------------------------|}

            // Copyright (c) Example, in a separate block.
            public class StateDiagram
            {
                // -------------------------
                // | State   | Trigger      |
                // -------------------------
                // | Idle    | Start        |
                // +------------------------+
                public void Fire() { }

                {|SLOP0006:// =========================|}
                // Triggers
                {|SLOP0006:// =========================|}
                public void Start() { }
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task CommentsAndRegionsAreFoundInDirectivesButNotInStringsDocsOrDisabledText() => Test(
        """
        public class Lookup
        {
            private const string Url = "http://example.com//path"; {|SLOP0006:// ----------|}
            /* // ---------- inside a block comment */
            /// <summary>See http://example.com//docs and // ---------- and #region</summary>
            public int Get(int id)
            {
        #if DEBUG {|SLOP0006:// ----------|}
                var x = "#region not a directive" + '#' + @"// ----------";
        #endif {|SLOP0006:// ----------|}
        #if false
                // ----------
        {|SLOP0013:#region Disabled|}
        {|SLOP0013:#endregion|}
        #endif
                return id;
            }
            {|SLOP0013:#region Real // ----------|}
            {|SLOP0013:#endregion|}
        }
        """).RunAsync();

    [Fact]
    public Task AaaLabelsJoinedWithAndOrFollowedByText_AreReported() => Test(
        """
        public class MemoryTests
        {
            public void Count(Storage storage)
            {
                {|SLOP0012:// Arrange: create the project owner|}
                var owner = "p";
                {|SLOP0012:// Act - Get memory count for the project|}
                var count = storage.Count(owner);
                {|SLOP0012:// Assert – count is zero|}
                {|SLOP0012:// Act and Assert|}
                {|SLOP0012:// Arrange & Act & Assert|}
                {|SLOP0012:// arrange and act: nothing to set up|}
                {|SLOP0012:// Assert—the owner is unchanged|}
                {|SLOP0012:// Act -run it twice|}
                storage.Count(owner);
            }
        }

        public class Storage { public int Count(string owner) => 0; }
        """).RunAsync();

    [Fact]
    public Task AaaWordsInProse_AreKept() => Test(
        """
        public class MemoryTests
        {
            public void Count(Storage storage)
            {
                // Assert that the count matches the stored rows
                var owner = "p";
                // Act-like proxy, kept for the old callers
                storage.Count(owner);
                // Acting: the storage is read twice
                storage.Count(owner);
                // Assertions: none here, the storage throws
                storage.Count(owner);
                // Arrange, act, assert in one call
                storage.Count(owner);
                // Act as the owner - the storage checks it
                storage.Count(owner);
                storage.Count(owner); // Act - trailing comments are kept
            }
        }

        public class Storage { public int Count(string owner) => 0; }
        """).RunAsync();

    [Fact]
    public void Regions_AreOffByDefault()
    {
        // Many teams use regions on purpose: SLOP0013 reports nothing until a repo turns it on.
        var region = new RestatingCommentAnalyzer().SupportedDiagnostics.Single(d => d.Id == RestatingCommentAnalyzer.RegionDiagnosticId);
        Assert.False(region.IsEnabledByDefault);
    }

    private static CSharpCodeFixTest<RestatingCommentAnalyzer, EmptyCodeFixProvider, DefaultVerifier> Test(string source) =>
        new() { TestCode = source };
}
