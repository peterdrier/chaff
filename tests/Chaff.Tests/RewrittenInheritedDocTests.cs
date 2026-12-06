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
    public Task RewrittenDocs_BecomeInheritdoc() => Test(
        Base + """
        public class Repository : Handler, IRepository
        {
            [|/// <summary>Loads the entry.</summary>
            /// <returns>The entry.</returns>|]
            public string Load() => "";

            [|/// <summary>Handles it.</summary>|]
            public override void Handle() { }
        }
        """,
        Base + """
        public class Repository : Handler, IRepository
        {
            /// <inheritdoc />
            public string Load() => "";

            /// <inheritdoc />
            public override void Handle() { }
        }
        """).RunAsync();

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
        return Test(source, source).RunAsync();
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
        return Test(source, source).RunAsync();
    }

    [Fact]
    public Task WordsFromADifferentBaseElement_DoNotCount()
    {
        // "cache" is in the base <summary>, not in a base <remarks>: the remarks would be lost.
        const string source = Base + """
            public class Repository : Handler, IRepository
            {
                [|/// <summary>Loads the entry.</summary>
                /// <remarks>Reads through the cache.</remarks>|]
                public string Load() => "";

                public override void Handle() { }
            }
            """;
        return Test(source, source).RunAsync();
    }

    [Fact]
    public Task DocsAddingToTheBase_AreReportedWithoutFix()
    {
        const string source = Base + """
            public class Repository : Handler, IRepository
            {
                [|/// <summary>Loads the entry.</summary>
                /// <remarks>Never touches the network.</remarks>|]
                public string Load() => "";

                [|/// <summary>Prints the coupons based on provided print job data.</summary>|]
                public override void Handle() { }
            }

            public class Named
            {
                [|/// <summary>Returns the account name.</summary>|]
                public override string ToString() => "";
            }
            """;
        return Test(source, source).RunAsync();
    }

    private static CSharpCodeFixTest<RewrittenInheritedDocAnalyzer, RewrittenInheritedDocCodeFix, DefaultVerifier> Test(string source, string fixedSource) =>
        new() { TestCode = source, FixedCode = fixedSource };
}
