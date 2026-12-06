using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;
using Xunit;

namespace Chaff.Tests;

public class NameLengthTests
{
    private const string Stubs = """
        using System;

        public class FactAttribute : Attribute { }
        public class TheoryAttribute : FactAttribute { }
        public class CustomFactAttribute : FactAttribute { }
        public class TestAttribute : Attribute { }
        public class TestMethodAttribute : Attribute { }
        public abstract class ControllerBase { }
        public interface IService
        {
            void [|ValidateAndPersistCustomerOrderRecordWithAuditAsync|]();
        }

        """;

    [Fact]
    public Task LongAndJoinedMethodAndTestNames_AreFlagged() => Test(
        Stubs + """
        public class OrderService
        {
            public void [|ValidateAndSave|]() { }
            public void [|LoadAllActiveCustomerOrdersForCurrentQuarterAsync|]() { }

            [Fact]
            public void [|load_returns_empty|]() { }

            [Theory]
            public void [|Load_When_Empty_Returns_Null|]() { }

            [CustomFact]
            public void [|Load_Valid_ReturnsAndLogs|]() { }

            [Test]
            public void [|Load_WhenCustomerAccountHasExpiredSubscriptionInCurrentBillingCycle_ReturnsEmptyList|]() { }
        }
        """).RunAsync();

    [Fact]
    public Task ShortNamesOverridesImplementationsAndControllerActions_AreKept() => Test(
        """
        using System;

        public class FactAttribute : Attribute { }
        public class TestMethodAttribute : Attribute { }
        public abstract class ControllerBase { }

        public abstract class BaseHandler
        {
            public abstract void Run();
        }

        public interface ILongContract
        {
            void Save();
        }

        public class DerivedController : ControllerBase
        {
            public void GetAllActiveCustomerOrdersAndInvoicesForCurrentQuarter() { }
        }

        public class GoodService : BaseHandler, ILongContract
        {
            public override void Run() { }
            public void Save() { }
            public void GetActiveOrdersForCurrentQuarterAsync() { }

            [Fact]
            public void ParsesValidEmail() { }

            [Fact]
            public void SaveAndFlush_WhenEmpty_ReturnsZero() { }

            [TestMethod]
            public void Delete_MissingUser_ThrowsNotFound() { }
        }
        """).RunAsync();

    [Fact]
    public Task AndBetweenNouns_AndSutSegment_AreNotCounted() => Test(
        Stubs + """
        public class CouponFieldCreator
        {
            public void GetDateAndTimeOfPrint() { }
            public void GetRetailChannelAndSalesPointId() { }
            public void CreateRangerAndRoverCoupons() { }
            public void [|LogAndVeto|]() { }
            public void [|UpdatePropertyAndMarkModified|]() { }
            public void [|SaveChangesAndGetSummaryAsync|]() { }

            [Fact]
            public void GetByChannelAsync_ShouldReturnEmptyCollection_WhenNoDataExists() { }

            [Fact]
            public void IsPaymentMethodValidForRetailChannelAsync_ShouldReturnFalse_WhenNoDataExists() { }

            [Fact]
            public void [|Load_ShouldReturnTheEmptyCollectionOfOrders_WhenTheCustomerHasNoOrders|]() { }
        }
        """).RunAsync();

    [Fact]
    public Task EditorConfigOverridesWordLimits()
    {
        var test = new CSharpCodeFixTest<NameLengthAnalyzer, EmptyCodeFixProvider, DefaultVerifier>
        {
            TestCode = """
                using System;
                public class FactAttribute : Attribute { }

                public class Service
                {
                    public void OneTwoThreeFour() { }
                    public void [|OneTwoThreeFourFive|]() { }

                    [Fact]
                    public void One_TwoThree_Four() { }

                    [Fact]
                    public void One_TwoThree_FourFive() { }

                    [Fact]
                    public void [|One_TwoThree_FourFiveSix|]() { }
                }
                """,
        };
        test.TestState.AnalyzerConfigFiles.Add((
            "/.editorconfig",
            """
            is_global = true
            chaff_max_method_words = 4
            chaff_max_test_words = 4
            """));
        return test.RunAsync();
    }

    [Theory]
    [InlineData("/ChaffNameBaseline.txt")]
    [InlineData("/tests/NameBaseline.txt")]
    public Task LegacyAdditionalFiles_DoNotSuppressNamingDiagnostics(string baselinePath)
    {
        var test = Test("""
            namespace Shop.Orders
            {
                public class OrderService
                {
                    public void [|ValidateAndSave|]() { }
                    public void [|LoadAllActiveCustomerOrdersForCurrentQuarterAsync|]() { }
                    public void [|PersistAndNotify|]() { }
                }
            }

            public class Global
            {
                public void [|CheckAndRetry|]() { }
            }
            """);
        test.TestState.AdditionalFiles.Add((
            baselinePath,
            """
            # accepted debt
            Shop.Orders.OrderService.ValidateAndSave
            Shop.Orders.OrderService.LoadAllActiveCustomerOrdersForCurrentQuarterAsync
            Global.CheckAndRetry
            OrderService.PersistAndNotify
            """));
        return test.RunAsync();
    }

    private static CSharpCodeFixTest<NameLengthAnalyzer, EmptyCodeFixProvider, DefaultVerifier> Test(string source) =>
        new() { TestCode = source };
}
