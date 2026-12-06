using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;
using Xunit;

namespace Chaff.Tests;

public class RestatingCommentTests
{
    [Fact]
    public Task RestatingCommentAndScaffoldTrivia_AreRemoved() => Test(
        """
        public class OrderService
        {
            {|SLOP0013:#region Helpers|}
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
            {|SLOP0013:#endregion|}

            private string GetOrderName(int orderId) => "";
            private void SaveOrderName(string orderName) { }
        }
        """,
        """
        public class OrderService
        {
            // Helpers
            public string LoadOrder(int orderId)
            {
                var orderName = GetOrderName(orderId);
                SaveOrderName(orderName);
                return orderName;
            }

            private string GetOrderName(int orderId) => "";
            private void SaveOrderName(string orderName) { }
        }
        """).RunAsync();

    [Fact]
    public Task RegionRemoval_KeepsNamesAndLeavesNoBlankLineDebris() => Test(
        """
        public class Account
        {
            {|SLOP0013:#region Fields|}

            private int _a;

            {|SLOP0013:#endregion|}

            {|SLOP0013:#region|}

            private int _b;

            {|SLOP0013:#endregion|}
        }
        """,
        """
        public class Account
        {
            // Fields
            private int _a;

            private int _b;
        }
        """).RunAsync();

    [Fact]
    public Task AaaRemoval_LeavesNoBlankLineAfterBrace() => Test(
        """
        public class AccountTests
        {
            public void Works()
            {
                {|SLOP0012:// Arrange|}

                var a = 1;

                {|SLOP0012:// Act|}
                var b = a + 1;

                {|SLOP0012:// Assert|}

            }
        }
        """,
        """
        public class AccountTests
        {
            public void Works()
            {
                var a = 1;

                var b = a + 1;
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
        return Test(source, source).RunAsync();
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
        return Test(source, source).RunAsync();
    }

    [Fact]
    public void Regions_AreOffByDefault()
    {
        // Many teams use regions on purpose: SLOP0013 reports nothing until a repo turns it on.
        var region = new RestatingCommentAnalyzer().SupportedDiagnostics.Single(d => d.Id == RestatingCommentAnalyzer.RegionDiagnosticId);
        Assert.False(region.IsEnabledByDefault);
    }

    private static CSharpCodeFixTest<RestatingCommentAnalyzer, RestatingCommentCodeFix, DefaultVerifier> Test(string source, string fixedSource) =>
        new() { TestCode = source, FixedCode = fixedSource };
}
