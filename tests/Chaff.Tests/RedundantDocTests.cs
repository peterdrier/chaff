using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;
using Xunit;

namespace Chaff.Tests;

public class RedundantDocTests
{
    private const string Flagged = """
        public class UserService
        {
            /// [|<summary>
            /// Gets the user by id.
            /// </summary>|]
            public string GetUserById(int id) => "";

            /// [|<summary>Initializes a new instance of the <see cref="UserService"/> class.</summary>|]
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
    public Task EveryElementRestatingDeclaration_IsRemoved() => Test(
        """
        using System.Threading.Tasks;

        public class FulfilmentDbo { }

        public class FulfilmentHandler
        {
            /// [|<summary>Handle the record.</summary>|]
            /// [|<param name="record">The record.</param>|]
            /// [|<returns>True if the record was handled otherwise false.</returns>|]
            /// /// [|<returns>A <see cref="Task"/> representing the asynchronous operation.</returns>|]
            protected Task<bool> HandleRecordAsync(FulfilmentDbo record) => Task.FromResult(true);
        }
        """,
        """
        using System.Threading.Tasks;

        public class FulfilmentDbo { }

        public class FulfilmentHandler
        {
            protected Task<bool> HandleRecordAsync(FulfilmentDbo record) => Task.FromResult(true);
        }
        """).RunAsync();

    [Fact]
    public Task ElementAddingInformation_IsKept() => Test(
        """
        public class UserService
        {
            /// <summary>Gets the user, or an empty string when the account is suspended.</summary>
            /// [|<param name="id">The id.</param>|]
            /// <returns>The display name, never null.</returns>
            public string GetUser(int id) => "";
        }
        """,
        """
        public class UserService
        {
            /// <summary>Gets the user, or an empty string when the account is suspended.</summary>
            /// <returns>The display name, never null.</returns>
            public string GetUser(int id) => "";
        }
        """).RunAsync();

    private static CSharpCodeFixTest<RedundantDocAnalyzer, RedundantDocCodeFix, DefaultVerifier> Test(string source, string fixedSource) =>
        new() { TestCode = source, FixedCode = fixedSource };
}
