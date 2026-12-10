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

    [Fact]
    public Task SummaryRestatingName_IsReported() => Test(Flagged).RunAsync();

    [Fact]
    public Task SummaryRestatingName_IsReportedWithoutDocMode()
    {
        // A build without <GenerateDocumentationFile> parses `///` as plain comments.
        var test = Test(Flagged);
        test.SolutionTransforms.Add((solution, projectId) =>
        {
            var options = (CSharpParseOptions)solution.GetProject(projectId)!.ParseOptions!;
            return solution.WithProjectParseOptions(projectId, options.WithDocumentationMode(DocumentationMode.None));
        });
        return test.RunAsync();
    }

    [Fact]
    public Task EveryElementRestatingDeclaration_IsReported() => Test(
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
        return Test(source).RunAsync();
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
        return Test(source).RunAsync();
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
        return Test(source).RunAsync();
    }

    [Fact]
    public Task BoilerplateGetsOrSets_IsReported() => Test(
        """
        public class Account
        {
            /// [|<summary>Gets or sets the account name.</summary>|]
            public string Name { get; set; } = "";

            /// [|<summary>Gets or sets a value indicating whether the account is active.</summary>|]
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
        return Test(source).RunAsync();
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
        return Test(source).RunAsync();
    }

    [Fact]
    public Task CurlyApostrophePossessive_IsNormalized() => Test(
        """
        public class Section
        {
            /// [|<summary>The section’s name.</summary>|]
            public string Name { get; set; } = "";
        }
        """).RunAsync();

    [Fact]
    public Task RedundantParamAmongInformativeParams_IsReported()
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
        return Test(source).RunAsync();
    }

    [Fact]
    public Task AllRedundantParams_AreReported() => Test(
        """
        public class UserService
        {
            /// <summary>Loads the user record with optional suspended accounts.</summary>
            /// [|<param name="id">The id.</param>|]
            /// [|<param name="includeSuspended">The includeSuspended.</param>|]
            public string GetUser(int id, bool includeSuspended) => "";
        }
        """).RunAsync();

    [Fact]
    public Task SelfClosingParam_DoesNotSwallowTheFollowingParam() => Test(
        """
        public class Copier
        {
            /// <summary>Copies buffers to durable storage.</summary>
            /// <param name="destination" />
            /// [|<param name="source">The source.</param>|]
            public void Copy(string source, string destination) { }
        }
        """).RunAsync();

    [Fact]
    public Task NestedAndCommentedOutElements_AreIgnored() => Test(
        """
        public class Copier
        {
            /// <example><summary>Copy.</summary></example>
            /// <!-- <summary>Copy.</summary> -->
            public void Copy() { }
        }
        """).RunAsync();

    [Fact]
    public Task RedundantSummaryWithInformativeElements_IsReported()
    {
        const string source = """
            using System;

            public class UserService
            {
                /// [|<summary>Gets the user.</summary>|]
                /// <returns>The display name, never null.</returns>
                public string GetUser() => "";

                /// [|<summary>Saves the user.</summary>|]
                /// <exception cref="InvalidOperationException">When the store is read-only.</exception>
                public void SaveUser() { }
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task RedundantParamAndSummaryWithException_AreReported() => Test(
        """
        using System;

        public class UserService
        {
            /// [|<summary>Saves the user.</summary>|]
            /// [|<param name="user">The user.</param>|]
            /// <exception cref="InvalidOperationException">When the store is read-only.</exception>
            public void SaveUser(string user) { }
        }
        """).RunAsync();

    [Fact]
    public Task RedundancyInBlockWithoutSummary_IsReported()
    {
        const string source = """
            public class UserService
            {
                /// [|<returns>The user.</returns>|]
                /// <remarks>Reads through the cache.</remarks>
                public string GetUser() => "";
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task GhostDocResidueAndBoilerplate_AreReported() => Test(
        """
        public class Filter
        {
            /// [|<summary>Gets or sets a value indicating whether [restrict ticket types inlcude].</summary>|]
            public bool RestrictTicketTypesInclude { get; set; }

            /// [|<summary>Determines whether [is reference to database entity] [the specified entity].</summary>|]
            /// [|<param name="entity">The entity.</param>|]
            /// [|<returns><c>true</c> if [is reference to database entity] [the specified entity]; otherwise, <c>false</c>.</returns>|]
            public bool IsReferenceToDboEntity(object entity) => false;

            /// [|<summary>Called when [action executing].</summary>|]
            public void OnActionExecuting() { }

            /// <summary>Loads the filter from the archive.</summary>
            /// [|<param name="isSuccesful">if set to <c>true</c> [is successful].</param>|]
            public void Load(bool isSuccesful) { }
        }
        """).RunAsync();

    [Fact]
    public Task SingleBracketedWord_IsStillProse()
    {
        const string source = """
            public class Filter
            {
                /// <summary>Gets the value [deprecated].</summary>
                public int Value { get; set; }
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task MembersOwnedBySlop0002_AreSkipped()
    {
        // IRepository.Load is documented, so SLOP0002 reports Repository.Load; SLOP0001 stays out of its way.
        // IUndocumented.Save has no docs to inherit, so SLOP0001 judges Repository.Save as usual.
        const string source = """
            public interface IRepository
            {
                /// <summary>Loads the entry, reading through the cache.</summary>
                string Load();
            }

            public interface IUndocumented
            {
                void Save();
            }

            public class Repository : IRepository, IUndocumented
            {
                /// <summary>Loads the entry.</summary>
                public string Load() => "";

                /// [|<summary>Saves the repository.</summary>|]
                public void Save() { }
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task InheritdocAndIncludeInsideElements_AreKept() => Test(
        """
        public class Scheduler
        {
            /// <param name="job"><inheritdoc cref="Run(string)" path="/param[@name='job']"/></param>
            /// <param name="trigger"><include file="docs.xml" path="doc/param[@name='trigger']/*"/></param>
            public void Schedule(string job, string trigger) { }

            /// [|<param name="job">The job.</param>|]
            public void Run(string job) { }
        }
        """).RunAsync();

    [Fact]
    public Task OperatorAndPathSymbols_AreKept() => Test(
        """
        public class Selectors
        {
            /// <summary>The adjacent sibling combinator +.</summary>
            public const string AdjacentSiblingCombinator = "+";

            /// <summary>The <c>&lt;</c> less than comparison.</summary>
            public const string LessThanComparison = "<";

            /// <returns>true for <c>/</c> and <c>\</c>.</returns>
            public bool IsSeparator(char c) => c is '/' or '\\';

            /// [|<summary>The descendant combinator.</summary>|]
            public const string DescendantCombinator = " ";
        }
        """).RunAsync();

    [Fact]
    public Task FluentSelfReturns_AreKept() => Test(
        """
        public interface IRequest { }

        public class RequestBuilder : IRequest
        {
            /// <returns>This request builder.</returns>
            public RequestBuilder WithName(string name) => this;

            /// <returns>This request.</returns>
            public IRequest WithAge(int age) => this;

            /// [|<returns>The request builder.</returns>|]
            public RequestBuilder Copy() => new();

            /// [|<returns>This string.</returns>|]
            public string Text() => "";

            /// [|<returns>True if this is enabled.</returns>|]
            public bool Enabled() => true;
        }

        public static class RequestExtensions
        {
            /// <returns>This request.</returns>
            public static IRequest WithHeader(this IRequest request, string header) => request;

            /// <returns>The same instance of T.</returns>
            public static T Configure<T>(this T target) => target;
        }
        """).RunAsync();

    [Fact]
    public Task PrimaryConstructorParameters_AreKnownOnClasses() => Test(
        """
        public class OrderLogger { }

        /// [|<param name="logger">The order logger.</param>|]
        public class OrderService(OrderLogger logger)
        {
            public OrderLogger Logger => logger;
        }
        """).RunAsync();

    [Theory]
    [InlineData(DocumentationMode.Parse)]
    [InlineData(DocumentationMode.None)]
    public Task ElementWithoutEndTag_IsSkipped(DocumentationMode mode)
    {
        // Found by IdeFuzzTests: mid-typing, an element with no end tag made the analyzer throw.
        var test = Test("""
            public class Runner
            {
                /// <summary>Runs the runner.
                public void Run() { }
            }
            """);
        test.SolutionTransforms.Add((solution, projectId) =>
        {
            var options = (CSharpParseOptions)solution.GetProject(projectId)!.ParseOptions!;
            return solution.WithProjectParseOptions(projectId, options.WithDocumentationMode(mode));
        });
        return test.RunAsync();
    }

    private static CSharpCodeFixTest<RedundantDocAnalyzer, EmptyCodeFixProvider, DefaultVerifier> Test(string source) =>
        new() { TestCode = source, FixedCode = source };
}
