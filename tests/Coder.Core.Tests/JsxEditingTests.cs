using Coder.Core.Editing;
using Coder.Core.Emmet;
using Coder.Core.Syntax;
using Coder.Core.Text;

namespace Coder.Core.Tests;

/// <summary>Writing JSX: Emmet with className and self-closed tags, where elements can start, and Enter between tags.</summary>
public sealed class JsxEditingTests
{
    private static readonly EmmetOptions Jsx = new("  ", Jsx: true);

    private static string? Expand(string abbreviation) =>
        EmmetEngine.Complete(abbreviation, new TextPosition(0, abbreviation.Length), Jsx).Abbreviation?.InsertText;

    [Fact]
    public void Emmet_writes_jsx()
    {
        Assert.StartsWith("<div className=\"flex flex-col\">", Expand(".flex.flex-col"));
        Assert.Contains("<img src=\"${1}\" alt=\"${2}\" />", Expand("img"), StringComparison.Ordinal);
        Assert.Contains("<label htmlFor=\"email\">", Expand("label[for=email]"), StringComparison.Ordinal);
        Assert.Contains("className=\"item\"", Expand("ul>li.item*2"), StringComparison.Ordinal);

        // HTML keeps class and its own empty elements.
        Assert.StartsWith("<div class=\"card\">", EmmetEngine.Complete(".card", new TextPosition(0, 5)).Abbreviation?.InsertText);
    }

    [Theory]
    [InlineData("count.toFixed")] // a member access
    [InlineData("Card.Header")] // a component's part
    [InlineData("total")] // a variable
    [InlineData("items*2")]
    public void Emmet_leaves_code_alone_in_jsx(string code) => Assert.Null(Expand(code));

    [Fact]
    public void Elements_start_among_children_and_where_an_expression_starts()
    {
        var document = new TextDocument(string.Join('\n',
            "export function Card() {",          // 0
            "  const label = \"a.b\"",           // 1
            "  return (",                         // 2
            "    <section className=\"x\">",     // 3
            "      ",                             // 4
            "    </section>",                     // 5
            "  )",                                // 6
            "}"));
        var highlighter = new SyntaxHighlighter(document, Languages.FromFileName("card.tsx"));

        Assert.True(highlighter.CanStartJsxElement(4, 6)); // among the children
        Assert.True(highlighter.CanStartJsxElement(3, 4)); // after "return ("
        Assert.False(highlighter.CanStartJsxElement(3, 13)); // inside the start tag
        Assert.False(highlighter.CanStartJsxElement(1, 19)); // in a string
        Assert.False(highlighter.CanStartJsxElement(0, 20)); // right after a name ("Card"): code
        Assert.False(new SyntaxHighlighter(document, Languages.FromFileName("card.ts")).CanStartJsxElement(4, 6));
    }

    [Theory]
    [InlineData("card.tsx", "    <div>|</div>", "    <div>\n      |\n    </div>")]
    [InlineData("index.html", "<ul>|</ul>", "<ul>\n  |\n</ul>")]
    [InlineData("card.tsx", "<br />|</div>", "<br />\n|</div>")] // not a start tag before the caret
    [InlineData("card.tsx", "</p>|</div>", "</p>\n|</div>")]
    public void Enter_between_a_start_tag_and_its_end_tag_opens_a_line(string file, string before, string after)
    {
        var caret = before.IndexOf('|', StringComparison.Ordinal);
        var editor = new EditorState(new TextDocument(before.Remove(caret, 1)), Languages.FromFileName(file), new EditorOptions { TabSize = 2 });
        editor.SetCaret(caret);
        editor.InsertNewLine();
        Assert.Equal(after, editor.Document.GetText().Insert(editor.Selection.Active, "|"));
    }
}
