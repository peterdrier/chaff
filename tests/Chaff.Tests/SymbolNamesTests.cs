using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Chaff.Tests;

public class SymbolNamesTests
{
    [Fact]
    public void IsNamespace_AgreesWithToDisplayString()
    {
        var tree = CSharpSyntaxTree.ParseText("""
            namespace System.Runtime.CompilerServices.Extra { class A { } }
            namespace Runtime.CompilerServices { class B { } }
            namespace My.System.Runtime.CompilerServices { class C { } }
            namespace Microsoft.Extensions.Logging { class D { } }
            """);
        var runtimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location);
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(path => Path.GetDirectoryName(path) == runtimeDirectory)
            .Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("Names", new[] { tree }, references);
        string[] names = { "System", "System.Runtime.CompilerServices", "Microsoft.Extensions.Logging", "Runtime.CompilerServices", "CompilerServices", "" };

        var checkedCount = 0;
        var pending = new Stack<INamespaceSymbol>(new[] { compilation.GlobalNamespace });
        while (pending.Count > 0)
        {
            var ns = pending.Pop();
            foreach (var name in names)
            {
                Assert.Equal(ns.ToDisplayString() == name, SymbolNames.IsNamespace(ns, name));
                checkedCount++;
            }

            foreach (var child in ns.GetNamespaceMembers())
                pending.Push(child);
        }

        Assert.False(SymbolNames.IsNamespace(null, "System"));
        Assert.True(checkedCount > 100);
    }
}
