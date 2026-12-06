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

    private static CSharpCodeFixTest<TestBranchDispatchAnalyzer, EmptyCodeFixProvider, DefaultVerifier> Test(string source) =>
        new() { TestCode = source };
}
