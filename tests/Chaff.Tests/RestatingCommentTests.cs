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
            [|#region Helpers|]
            public string LoadOrder(int orderId)
            {
                [|// Arrange|]
                var orderName = GetOrderName(orderId);
                [|// Act|]
                [|// Save the order name|]
                SaveOrderName(orderName);
                [|// Assert|]
                [|// ------------------------|]
                [|// Return the order name|]
                return orderName;
            }
            [|#endregion|]

            private string GetOrderName(int orderId) => "";
            private void SaveOrderName(string orderName) { }
        }
        """,
        """
        public class OrderService
        {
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

    private static CSharpCodeFixTest<RestatingCommentAnalyzer, RestatingCommentCodeFix, DefaultVerifier> Test(string source, string fixedSource) =>
        new() { TestCode = source, FixedCode = fixedSource };
}
