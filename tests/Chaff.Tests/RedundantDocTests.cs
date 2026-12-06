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

    [Fact]
    public Task SeeCrefToDistinctSymbol_IsKept()
    {
        const string source = """
            using System.Threading.Tasks;

            public class LegalDocument { }
            public class LegalDocumentVersion { }

            public interface ILegalDocumentRepository
            {
                /// <summary>With its <see cref="LegalDocument"/>.</summary>
                Task<LegalDocumentVersion?> GetVersionByIdAsync(int id);
            }

            public static class BackdoorOAuthClients { }

            public class BackdoorOAuthConnection
            {
                /// <summary>The client id, from <see cref="BackdoorOAuthClients"/>.</summary>
                public string ClientId { get; } = "";
            }
            """;
        return Test(source, source).RunAsync();
    }

    [Fact]
    public Task DomainNounEventInProse_IsKept()
    {
        const string source = """
            using System;

            namespace System.Runtime.CompilerServices { internal static class IsExternalInit { } }

            public readonly struct LocalDate { }

            /// <summary>Start and end are event-local hours on <paramref name="localDate"/>.</summary>
            public record ShiftRow(Guid userId, Guid teamId, LocalDate localDate, int startHourLocal, int endHourLocal);
            """;
        return Test(source, source).RunAsync();
    }

    [Fact]
    public Task DisjunctionAndNegation_AreKept()
    {
        const string source = """
            public static class FinanceRoles
            {
                /// <summary>Admin or Finance Admin.</summary>
                public static bool IsFinanceAdmin(string role) => role is "Admin" or "FinanceAdmin";

                /// <summary>Not active.</summary>
                public static bool IsActive(bool active) => !active;

                /// <summary>User without roles.</summary>
                public static bool HasUserRoles(string user) => false;
            }
            """;
        return Test(source, source).RunAsync();
    }

    [Fact]
    public Task BoilerplateGetsOrSets_IsStillRemoved() => Test(
        """
        public class Account
        {
            /// [|<summary>Gets or sets the account name.</summary>|]
            public string Name { get; set; } = "";

            /// [|<summary>Gets or sets a value indicating whether the account is active.</summary>|]
            public bool IsActive { get; set; }
        }
        """,
        """
        public class Account
        {
            public string Name { get; set; } = "";

            public bool IsActive { get; set; }
        }
        """).RunAsync();

    [Fact]
    public Task ConcretePascalCaseIdentifier_IsNotForgivenByContainingType()
    {
        const string source = """
            public interface IIssueQueueOwner
            {
                /// <summary>An IssuesResource key.</summary>
                string AreaLabelResourceKey { get; }
            }
            """;
        return Test(source, source).RunAsync();
    }

    [Fact]
    public Task RouteAndUrlLiterals_AreKept()
    {
        const string source = """
            /// <summary>The /Settings#gate tab.</summary>
            public class GateSettingsTabViewComponentTests
            {
                /// <summary>GET /api/version.</summary>
                public void GetApiVersion() { }
            }
            """;
        return Test(source, source).RunAsync();
    }

    [Fact]
    public Task CurlyApostrophePossessive_IsNormalized() => Test(
        """
        public class Section
        {
            /// [|<summary>The section’s name.</summary>|]
            public string Name { get; set; } = "";
        }
        """,
        """
        public class Section
        {
            public string Name { get; set; } = "";
        }
        """).RunAsync();

    [Fact]
    public Task PartialParamSet_IsFlaggedButNotRemovedToAvoidCS1573()
    {
        const string source = """
            public class UserService
            {
                /// <summary>Loads the user record with optional suspended accounts.</summary>
                /// [|<param name="id">The id.</param>|]
                /// <param name="includeSuspended">When true, returns suspended accounts too.</param>
                public string GetUser(int id, bool includeSuspended) => "";
            }
            """;
        return Test(source, source).RunAsync();
    }

    [Fact]
    public Task AllRedundantParams_AreRemovedTogether() => Test(
        """
        public class UserService
        {
            /// <summary>Loads the user record with optional suspended accounts.</summary>
            /// [|<param name="id">The id.</param>|]
            /// [|<param name="includeSuspended">The includeSuspended.</param>|]
            public string GetUser(int id, bool includeSuspended) => "";
        }
        """,
        """
        public class UserService
        {
            /// <summary>Loads the user record with optional suspended accounts.</summary>
            public string GetUser(int id, bool includeSuspended) => "";
        }
        """).RunAsync();

    private static CSharpCodeFixTest<RedundantDocAnalyzer, RedundantDocCodeFix, DefaultVerifier> Test(string source, string fixedSource) =>
        new() { TestCode = source, FixedCode = fixedSource };
}
