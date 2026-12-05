using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;
using Xunit;

namespace Chaff.Tests;

public class RedundantSummaryTests
{
    private const string Flagged = """
        public class UserService
        {
            [|/// <summary>
            /// Gets the user by id.
            /// </summary>|]
            public string GetUserById(int id) => "";

            [|/// <summary>Initializes a new instance of the <see cref="UserService"/> class.</summary>|]
            public UserService() { }
        }
        """;

    private const string Fixed = """
        public class UserService
        {
            public string GetUserById(int id) => "";

            public UserService() { }
        }
        """;

    [Fact]
    public Task SummaryRestatingName_IsRemoved() => Test(Flagged, Fixed).RunAsync();

    [Fact]
    public Task SummaryRestatingName_IsRemovedWithoutDocMode()
    {
        // A build without <GenerateDocumentationFile> parses `///` as plain comments.
        var test = Test(Flagged, Fixed);
        test.SolutionTransforms.Add((solution, projectId) =>
        {
            var options = (CSharpParseOptions)solution.GetProject(projectId)!.ParseOptions!;
            return solution.WithProjectParseOptions(projectId, options.WithDocumentationMode(DocumentationMode.None));
        });
        return test.RunAsync();
    }

    [Fact]
    public Task SummaryAddingInformation_IsKept()
    {
        const string source = """
            public class UserService
            {
                /// <summary>Gets the user by id, or an empty string when the id is unknown.</summary>
                public string GetUserById(int id) => "";

                /// <summary>Gets the user.</summary>
                /// <param name="id">Primary key in the legacy table.</param>
                public string GetUser(int id) => "";
            }
            """;
        return Test(source, source).RunAsync();
    }

    private static CSharpCodeFixTest<RedundantSummaryAnalyzer, RedundantSummaryCodeFix, DefaultVerifier> Test(string source, string fixedSource) =>
        new() { TestCode = source, FixedCode = fixedSource };
}
