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
            public void [|saves_and_returns_id|]() { }

            [Fact]
            public void [|when_the_customer_account_has_expired_the_service_returns_an_empty_list|]() { }

            [Theory]
            public void [|Should_Return_The_Empty_Collection_Of_Orders_When_The_Customer_Has_None|]() { }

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
    public Task SentenceTestNames_AreJudgedByWords_NotStyleOrPartCount() => Test(
        Stubs + """
        public class Tests
        {
            [Fact]
            public void can_get_string_with_quoted_charset_header() { }

            [Fact]
            public void load_returns_empty() { }

            [Theory]
            public void Load_When_Empty_Returns_Null() { }

            [Fact]
            public void Should_Auto_Complete_To_Best_Match() { }

            [Fact]
            public void ParseSelector_WithCombinatorsAndWhitespace_UsesSingleCombinator() { }

            [Fact]
            public void Execute_WaitAndRetry_RetriesTwice() { }

            [Fact]
            public void returns_orders_and_invoices() { }

            [Fact]
            public void LocationCorrectAddressWithPortAndHash() { }

            public void WaitAndRetryForever() { }
        }
        """).RunAsync();

    [Fact]
    public Task TestNamesWithoutUnderscores_AreJudgedForAnd() => Test(
        Stubs + """
        public class Tests
        {
            [Fact]
            public void [|LoadAndSaveRoundTrips|]() { }

            [Fact]
            public void [|SaveOrderWritesRowAndSendsMail|]() { }

            // A noun that doubles as a verb, in a name that does not open with one.
            [Fact]
            public void LocationCorrectAddressWithPortAndHash() { }

            [Fact]
            public void SaveOrderKeepsNameAndAddress() { }
        }
        """).RunAsync();

    [Fact]
    public Task TestMessagesNameTheShape()
    {
        var test = Test(Stubs + """
            public class Tests
            {
                [Fact]
                public void {|#0:saves_and_returns_id|}() { }

                [Fact]
                public void {|#1:Load_ThenSaveAndPublish_Succeeds|}() { }

                [Fact]
                public void {|#2:one_two_three_four_five_six_seven_eight_nine_ten_eleven|}() { }

                [Fact]
                public void {|#3:Load_OneTwoThreeFourFiveSix_SevenEightNineTenEleven|}() { }
            }
            """);
        test.TestState.ExpectedDiagnostics.AddRange(new[]
        {
            Expected(0, "saves_and_returns_id", "joins two actions with 'and_returns'"),
            Expected(1, "Load_ThenSaveAndPublish_Succeeds", "joins two actions with 'AndPublish'"),
            Expected(2, "one_two_three_four_five_six_seven_eight_nine_ten_eleven", "has 11 words (max 10)"),
            Expected(3, "Load_OneTwoThreeFourFiveSix_SevenEightNineTenEleven", "has 11 words after the method-under-test segment (max 10)"),
        });
        return test.RunAsync();

        static DiagnosticResult Expected(int location, string name, string problem) =>
            new DiagnosticResult(NameLengthAnalyzer.DiagnosticId, Microsoft.CodeAnalysis.DiagnosticSeverity.Info)
                .WithLocation(location)
                .WithArguments("Test", name, problem);
    }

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
                public void [|CheckAndSave|]() { }
            }
            """);
        test.TestState.AdditionalFiles.Add((
            baselinePath,
            """
            # accepted debt
            Shop.Orders.OrderService.ValidateAndSave
            Shop.Orders.OrderService.LoadAllActiveCustomerOrdersForCurrentQuarterAsync
            Global.CheckAndSave
            OrderService.PersistAndNotify
            """));
        return test.RunAsync();
    }

    private static CSharpCodeFixTest<NameLengthAnalyzer, EmptyCodeFixProvider, DefaultVerifier> Test(string source) =>
        new() { TestCode = source };
}
