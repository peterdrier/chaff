using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;
using Xunit;

namespace Chaff.Tests;

public class RewrittenInheritedDocTests
{
    private const string Base = """
        public interface IRepository
        {
            /// <summary>Loads the entry, reading through the cache.</summary>
            /// <returns>The cached entry.</returns>
            string Load();
        }

        public abstract class Handler
        {
            /// <summary>Runs once per record.</summary>
            public abstract void Handle();
        }

        """;

    [Fact]
    public Task ExactSingleLineSummary_OnlyReports() => Test(
        Base + """
        public class RecordHandler : Handler
        {
            [|/// <summary>Runs once per record.</summary>|]
            public override void Handle() { }
        }
        """).RunAsync();

    [Fact]
    public Task SharedEventSummary_MustSurviveWhenOnlyTheFirstEventImplementsTheContract()
    {
        const string source = """
            using System;
            public interface ISource
            {
                /// <summary>Raised after a successful synchronization.</summary>
                event Action Updated;
            }
            public class Source : ISource
            {
                /// <summary>Raised after a successful synchronization.</summary>
                public event Action Updated, Synced;
                public void Raise() { Updated?.Invoke(); Synced?.Invoke(); }
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task RewrittenDocs_AreReportedWithoutAFix()
    {
        const string source = Base + """
            public class Repository : Handler, IRepository
            {
                [|/// <summary>Loads the entry.</summary>
                /// <returns>The entry.</returns>|]
                public string Load() => "";

                [|/// <summary>Handles it.</summary>|]
                public override void Handle() { }
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task TrueOrFalseOnABoolOverride_IsNotFreeFiller()
    {
        // Markdig: "true for YAML" narrows the base contract to one case, so it is documentation.
        const string source = """
            public abstract class BlockParser
            {
                /// <summary>Gets a value indicating whether this parser handles the block.</summary>
                public abstract bool Handles { get; }

                /// <summary>Returns true when this parser closes the block.</summary>
                public abstract bool Closes { get; }
            }

            public class YamlBlockParser : BlockParser
            {
                /// <summary>True for YAML block.</summary>
                public override bool Handles => true;

                [|/// <summary>True for the block.</summary>|]
                public override bool Closes => true;
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task ReversedOperands_AreNotAParaphrase()
    {
        const string source = """
            public interface ICopier
            {
                /// <summary>Copy source to destination.</summary>
                void Copy(string source, string destination);
            }

            public class Copier : ICopier
            {
                /// <summary>Copy destination to source.</summary>
                public void Copy(string source, string destination) { }
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task SummaryOrderCannotBorrowWordsFromParameterDocs()
    {
        const string source = """
            public interface ICopier
            {
                /// <summary>Copies source to destination.</summary>
                /// <param name="source">The source path.</param>
                /// <param name="destination">The output path.</param>
                void Copy(string source, string destination);
            }

            public class Copier : ICopier
            {
                /// <summary>Copies destination from source path.</summary>
                public void Copy(string source, string destination) { }
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task RepeatedArticlesDoNotPreventAParaphraseReport()
    {
        const string source = """
            public interface IRepository
            {
                /// <summary>Deletes the entry.</summary>
                void Delete(int id);
            }

            public class Repository : IRepository
            {
                [|/// <summary>Deletes the entry for the id.</summary>|]
                public void Delete(int id) { }
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task MultiplePossibleBases_PreventAutomaticReplacement()
    {
        const string source = """
            public interface IImmediate
            {
                /// <summary>Writes to disk immediately.</summary>
                void Save();
            }

            public interface IBuffered
            {
                /// <summary>Buffers changes in memory.</summary>
                void Save();
            }

            public class Repository : IImmediate, IBuffered
            {
                [|/// <summary>Writes to disk immediately.</summary>|]
                public void Save() { }
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task IdenticalMultiLineSummaries_AreReportedWithoutAFix()
    {
        const string source = """
            public interface IRepository
            {
                /// <summary>
                /// Loads the entry from disk.
                /// </summary>
                string Load();
            }

            public class Repository : IRepository
            {
                [|/// <summary>
                /// Loads the entry from disk.
                /// </summary>|]
                public string Load() => "";
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task InheritdocAndOwnMembers_AreKept()
    {
        const string source = Base + """
            public class Repository : Handler, IRepository
            {
                /// <inheritdoc />
                public string Load() => "";

                /// <inheritdoc cref="Handler.Handle"/>
                public override void Handle() { }

                /// <summary>Clears the cache; not part of any contract.</summary>
                public void Reset() { }
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task UndocumentedBase_IsNotReported()
    {
        // Like Swashbuckle's IExamplesProvider<T>: nothing to inherit, so <inheritdoc /> would erase the only docs.
        const string source = """
            public interface IExamplesProvider<T>
            {
                T GetExamples();
            }

            public class CreateOperatorExample : IExamplesProvider<string>
            {
                /// <summary>Gets the examples for create operator request.</summary>
                /// <returns>The examples for create operator request.</returns>
                public string GetExamples() => "";
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task RemarksWithoutMatchingBaseElement_AreKept()
    {
        const string source = Base + """
            public class Repository : Handler, IRepository
            {
                /// <summary>Loads the entry.</summary>
                /// <remarks>Reads through the cache.</remarks>
                public string Load() => "";

                public override void Handle() { }
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task DocsAddingFactsToTheBase_AreNotReported()
    {
        // Each implementation doc says something its base does not; <inheritdoc /> would lose it.
        const string source = Base + """
            public class ErasureDeclaration { }

            public interface IUserDataContributor
            {
                /// <summary>Must be idempotent: the deletion job retries.</summary>
                void EraseForUser();
            }

            public interface ITrackedCache
            {
                /// <summary>True once a warm-all pass has completed.</summary>
                bool IsWarmedUp { get; }
            }

            public class Repository : Handler, IRepository, IUserDataContributor, ITrackedCache
            {
                /// <summary>Loads the entry.</summary>
                /// <remarks>Never touches the network.</remarks>
                public string Load() => "";

                /// <summary>Prints the coupons based on provided print job data.</summary>
                public override void Handle() { }

                /// <summary>Deletes only temporary entries: the permanent side is retained (see <see cref="ErasureDeclaration"/>).</summary>
                public void EraseForUser() { }

                /// <summary>True once a warm-all pass has completed; resets on Clear. Readers use EnsureWarmedAsync, not this directly.</summary>
                public bool IsWarmedUp => true;
            }

            public class Named
            {
                // The base is in a referenced assembly: never reported.
                /// <summary>Returns the account name.</summary>
                public override string ToString() => "";
            }
            """;
        return Test(source).RunAsync();
    }

    [Fact]
    public Task ParaphraseWithACrossReferenceTheBaseLacks_IsNotReported()
    {
        const string source = Base + """
            public class CacheEntry { }

            public class Repository : Handler, IRepository
            {
                /// <summary>Loads the <see cref="CacheEntry"/>, reading through the cache.</summary>
                public string Load() => "";

                public override void Handle() { }
            }
            """;
        return Test(source).RunAsync();
    }

    // An IDE compiles a referenced project from source, so it reports across the boundary; `dotnet build` does not.
    [Fact]
    public Task ProjectReferenceBase_IsReported()
    {
        var test = Test("""
            public class AuditSink : IAuditSink
            {
                [|/// <summary>Gets the name.</summary>|]
                public string Name => "audit";
            }
            """);
        var abstractions = new ProjectState("Abstractions", LanguageNames.CSharp, "/Abstractions/", "cs");
        abstractions.Sources.Add("""
            public interface IAuditSink
            {
                /// <summary>Gets the name.</summary>
                string Name { get; }
            }
            """);
        test.TestState.AdditionalProjects.Add("Abstractions", abstractions);
        test.TestState.AdditionalProjectReferences.Add("Abstractions");
        return test.RunAsync();
    }

    private static CSharpCodeFixTest<RewrittenInheritedDocAnalyzer, EmptyCodeFixProvider, DefaultVerifier> Test(string source) =>
        new() { TestCode = source };
}
