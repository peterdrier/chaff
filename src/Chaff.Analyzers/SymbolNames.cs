using Microsoft.CodeAnalysis;

namespace Chaff;

internal static class SymbolNames
{
    /// <summary>
    /// True when <paramref name="ns"/> displays as <paramref name="qualifiedName"/>, such as <c>"System.Runtime.CompilerServices"</c>:
    /// the <c>ToDisplayString()</c> comparison without building the string.
    /// </summary>
    public static bool IsNamespace(INamespaceSymbol? ns, string qualifiedName)
    {
        if (ns is null)
            return false;

        // Match the segments from the innermost namespace outwards; `end` is where the unmatched prefix ends.
        var end = qualifiedName.Length;
        for (; !ns.IsGlobalNamespace; ns = ns.ContainingNamespace)
        {
            if (end <= 0)
                return false;

            var start = qualifiedName.LastIndexOf('.', end - 1) + 1;
            var name = ns.Name;
            if (end - start != name.Length || string.CompareOrdinal(qualifiedName, start, name, 0, name.Length) != 0)
                return false;

            end = start - 1;
        }

        return end == -1;
    }
}
