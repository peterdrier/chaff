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

    private static CSharpCodeFixTest<RewrittenInheritedDocAnalyzer, RewrittenInheritedDocCodeFix, DefaultVerifier> Test(string source, string fixedSource) =>
        new() { TestCode = source, FixedCode = fixedSource };
}
