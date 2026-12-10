using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;
using Xunit;

namespace Chaff.Tests;

public class TestBranchDispatchTests
{
    private const string Stubs = """
        using System;

        public class TheoryAttribute : Attribute { }
        public class CustomTheoryAttribute : TheoryAttribute { }
        public class TestCaseAttribute : Attribute { public TestCaseAttribute(params object[] args) { } }
        public class DataRowAttribute : Attribute { public DataRowAttribute(params object[] args) { } }
        public class FactAttribute : Attribute { }

        """;

    [Fact]
    public Task SwitchAndIfElseDispatchInParameterizedTests_AreFlagged() => Test(
        Stubs + """
        public class CalculatorTests
        {
            [Theory]
            public void SwitchStatement(string mode)
            {
                [|switch|] (mode)
                {
                    case "add": break;
                    case "sub": break;
                }
            }

            [CustomTheory]
            public int SwitchExpression(int code) => code [|switch|]
            {
                1 => 10,
                _ => 0,
            };

            [TestCase("a")]
            public void IfElseChain(string kind)
            {
                [|if|] (kind == "a")
                {
                }
                else if (kind == "b")
                {
                }
            }

            [DataRow(1)]
            public void IntIfElseChain(int n)
            {
                [|if|] (n == 1)
                {
                }
                else if (n is 2)
                {
                }
            }
        }
        """).RunAsync();

    [Fact]
    public Task NonParameterizedTestsAndNonDispatchBranches_AreKept() => Test(
        Stubs + """
        public class CalculatorTests
        {
            [Fact]
            public void PlainFact()
            {
                var mode = "a";
                switch (mode)
                {
                    case "a": break;
                }
            }

            [Theory]
            public void SingleIfNoElseIf(string input)
            {
                if (input == "special")
                {
                }
            }

            [Theory]
            public void SwitchOnLocalNotParameter(string input)
            {
                var len = input.Length;
                switch (len)
                {
                    case 0: break;
                }
            }

            public void OrdinaryMethod(string mode)
            {
                switch (mode)
                {
                    case "a": break;
                }
            }
        }
        """).RunAsync();

    [Fact]
    public Task OneReportPerMethod_WithAdviceForItsShape()
    {
        var test = Test(Stubs + """
            public static class Assert { public static void Equal<T>(T expected, T actual) { } }
            public class Assertions { public void Be(object expected) { } }
            public static class ShouldExtensions { public static Assertions Should(this object value) => new(); }
            public class Importer { public string Import(string content) => content; public string Export() => ""; }

            public class ImportTests
            {
                // Arrange-switch and expected-switch on the same parameter: one report, at the first.
                [Theory]
                public void ImportCodes_ReadsUploadedValues(string format)
                {
                    var content = format {|#0:switch|} { "csv" => "\"A,One\"", "plain" => "A", _ => throw new ArgumentException(format) };
                    var result = new Importer().Import(content);
                    result.Should().Be(format switch { "csv" => "A,One", _ => "A" });
                }

                [Theory]
                public void Import_MapsStatus(int code)
                {
                    var result = new Importer().Import("x");
                    Assert.Equal(code {|#1:switch|} { 1 => "one", _ => "other" }, result);
                }

                // A value lookup earlier, a real dispatch later: the dispatch wins.
                [Theory]
                public void Run_Action(string action)
                {
                    var label = action switch { "import" => "I", _ => "E" };
                    var importer = new Importer();
                    var result = action {|#2:switch|} { "import" => importer.Import(label), _ => importer.Export() };
                }
            }
            """);
        test.ExpectedDiagnostics.Add(Expected(0, "ImportCodes_ReadsUploadedValues", "format", "the switch only looks up a value: put the value in the data row instead"));
        test.ExpectedDiagnostics.Add(Expected(1, "Import_MapsStatus", "code", "the expected value is computed by a switch: add an expected-value column to the data row instead"));
        test.ExpectedDiagnostics.Add(Expected(2, "Run_Action", "action", "split distinct scenarios into separate tests, or pass the action itself as MemberData when one rule is proven across several calls"));
        return test.RunAsync();
    }

    [Fact]
    public Task FixtureBuildingSwitchExpressions_AreKept()
    {
        var test = Test(Stubs + """
            public class ArgumentsAttribute : Attribute { public ArgumentsAttribute(params object[] args) { } }
            public class MethodDataSourceAttribute : Attribute { public MethodDataSourceAttribute(string name) { } }
            public static class Assert { public static void Equal<T>(T expected, T actual) { } }
            public record Options(string Name) { public int Retries { get; init; } }
            public class Builder
            {
                public Builder WithName(string name) => this;
                public Options Build() => new("x");
            }
            public static class Fixtures { public static Options Default = new("d"); }

            public class FixtureTests
            {
                private readonly Options _baseline = new("b");

                [Theory]
                public void Configure_AppliesOptions(int kind)
                {
                    Options options = kind switch
                    {
                        1 => new Options("one") { Retries = 3 },
                        2 => new("two") { Retries = 1 },
                        3 => _baseline with { Retries = 5 },
                        4 => Fixtures.Default,
                        5 => (Options)new Builder().WithName("five").Build(),
                        6 => kind > 5 ? _baseline : Fixtures.Default,
                        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
                    };
                    var shape = kind switch { 1 => (object)new { Name = "a" }, _ => new { Name = "b" } };
                }

                // TUnit's parameterized attributes are recognized, and plain values still get the lookup advice.
                [Arguments(1)]
                public void TUnitLookup(int code)
                {
                    var label = code {|#0:switch|} { 1 => "one", _ => "other" };
                }

                [MethodDataSource("Rows")]
                public void TUnitDispatch(string action)
                {
                    var builder = new Builder();
                    var options = action {|#1:switch|} { "build" => builder.Build(), _ => Fixtures.Default };
                }

                // Construction inside an assertion is still the expected value.
                [Theory]
                public void Expected(int kind)
                {
                    Assert.Equal(kind {|#2:switch|} { 1 => new Options("one") { Retries = 1 }, _ => _baseline }, _baseline);
                }
            }

            namespace System.Runtime.CompilerServices { internal static class IsExternalInit { } }
            """);
        test.ExpectedDiagnostics.Add(Expected(0, "TUnitLookup", "code", "the switch only looks up a value: put the value in the data row instead"));
        test.ExpectedDiagnostics.Add(Expected(1, "TUnitDispatch", "action", "split distinct scenarios into separate tests, or pass the action itself as MemberData when one rule is proven across several calls"));
        test.ExpectedDiagnostics.Add(Expected(2, "Expected", "kind", "the expected value is computed by a switch: add an expected-value column to the data row instead"));
        return test.RunAsync();
    }

    private static DiagnosticResult Expected(int location, string method, string parameter, string advice) =>
        new DiagnosticResult(TestBranchDispatchAnalyzer.DiagnosticId, Microsoft.CodeAnalysis.DiagnosticSeverity.Info)
            .WithLocation(location)
            .WithArguments(method, parameter, advice);

    private static CSharpCodeFixTest<TestBranchDispatchAnalyzer, EmptyCodeFixProvider, DefaultVerifier> Test(string source) =>
        new() { TestCode = source };
}
