using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Chaff;

/// <summary>A `///` block as source text. Without documentation parsing the compiler leaves `///` lines as plain comments.</summary>
internal readonly struct DocBlock
{
    public DocBlock(int start, string text)
    {
        Start = start;
        Text = text;
    }

    public int Start { get; }

    public string Text { get; }

    public TextSpan Span => new(Start, Text.Length);
}

internal static class DocComments
{
    // Reparse with documentation enabled when the source tree left /// lines as ordinary comments.
    public static IEnumerable<DocumentationCommentTriviaSyntax> Parse(string text) =>
        SyntaxFactory.ParseLeadingTrivia(text + "\n")
            .Select(trivia => trivia.GetStructure()).OfType<DocumentationCommentTriviaSyntax>();

    public static IEnumerable<(DocumentationCommentTriviaSyntax Doc, int Offset)> Parse(DocBlock block, SyntaxNode declaration)
    {
        if (declaration.SyntaxTree.Options.DocumentationMode == DocumentationMode.None)
        {
            foreach (var doc in Parse(block.Text))
                yield return (doc, block.Start);

            yield break;
        }

        foreach (var trivia in declaration.GetLeadingTrivia())
        {
            if (trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia)
                && trivia.GetStructure() is DocumentationCommentTriviaSyntax doc)
                yield return (doc, 0);
        }
    }

    /// <summary>The declarations of <paramref name="symbol"/> that can carry a doc comment of their own.</summary>
    public static IEnumerable<MemberDeclarationSyntax> Declarations(ISymbol symbol, CancellationToken cancellationToken)
    {
        foreach (var reference in symbol.DeclaringSyntaxReferences)
        {
            SyntaxNode? node = reference.GetSyntax(cancellationToken);
            if (node is VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax declaration } declarator)
            {
                // `int a, b;` shares one doc comment; judge it once, against the first name.
                if (declaration.Variables[0] != declarator)
                    continue;
                node = declaration.Parent;
            }

            // A record's primary constructor points at the record declaration, whose comment belongs to the type.
            if (node is MemberDeclarationSyntax member && (symbol is not IMethodSymbol || member is BaseMethodDeclarationSyntax))
                yield return member;
        }
    }

    public static DocBlock? Find(SyntaxNode node, CancellationToken cancellationToken)
    {
        int start = -1, end = -1;
        foreach (var trivia in node.GetLeadingTrivia())
        {
            var isDoc = trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia)
                || (trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) && IsDocLine(trivia.ToString()));
            if (!isDoc)
                continue;

            if (start < 0)
                start = trivia.FullSpan.Start;
            end = trivia.FullSpan.End;
        }

        if (start < 0)
            return null;

        return new DocBlock(start, node.SyntaxTree.GetText(cancellationToken).ToString(TextSpan.FromBounds(start, end)).TrimEnd());
    }

    private static bool IsDocLine(string comment) =>
        comment.StartsWith("///", System.StringComparison.Ordinal) && !comment.StartsWith("////", System.StringComparison.Ordinal);
}
