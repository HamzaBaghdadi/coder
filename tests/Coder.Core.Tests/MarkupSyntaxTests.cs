using Coder.Core.Syntax;

namespace Coder.Core.Tests;

/// <summary>HTML and Angular template coloring: what each piece of a line is colored as.</summary>
public sealed class MarkupSyntaxTests
{
    private static readonly LanguageDefinition Html = Languages.All.Single(l => l.Id == "html");
    private static readonly LanguageDefinition Xml = Languages.All.Single(l => l.Id == "xml");

    /// <summary>Lexes the lines in order and lists "text=Kind" for every token (state carried line to line).</summary>
    private static List<string> Lex(LanguageDefinition language, params string[] lines)
    {
        var lexer = new LineLexer(language);
        var state = LexState.Normal;
        var shown = new List<string>();
        foreach (var line in lines)
        {
            var tokens = new List<Token>();
            state = lexer.Tokenize(line, state, tokens);
            shown.AddRange(tokens.Select(t => $"{line.Substring(t.Start, t.Length)}={t.Kind}"));
        }

        return shown;
    }

    [Fact]
    public void Attributes_on_their_own_lines_stay_attributes()
    {
        var tokens = Lex(Html,
            "<lib-form-control-error",
            "  class=\"whitespace-nowrap\"",
            "  [control]=\"spaceForm.get('endTime')\"",
            "></lib-form-control-error>");

        Assert.Equal(
        [
            "<=Punctuation", "lib-form-control-error=Keyword",
            "class=Type", "==Operator", "\"whitespace-nowrap\"=String",
            "[control]=Function", "==Operator", "\"=String", "spaceForm=Text", ".=Punctuation", "get=Function", "(=Punctuation",
            "'endTime'=String", ")=Punctuation", "\"=String",
            ">=Punctuation", "</=Punctuation", "lib-form-control-error=Keyword", ">=Punctuation",
        ], tokens);
    }

    [Fact]
    public void Bindings_events_structural_directives_and_references_are_colored_as_bindings()
    {
        var tokens = Lex(Html, "<p-button (onClick)=\"save($event)\" *ngIf=\"canSave && !busy\" #saveButton [(ngModel)]=\"name\" disabled>");

        Assert.Contains("(onClick)=Function", tokens);
        Assert.Contains("save=Function", tokens);
        Assert.Contains("*ngIf=Function", tokens);
        Assert.Contains("&=Operator", tokens);
        Assert.Contains("#saveButton=Function", tokens);
        Assert.Contains("[(ngModel)]=Function", tokens);
        Assert.Contains("disabled=Type", tokens);
    }

    [Fact]
    public void Interpolation_is_code_and_pipes_are_named()
    {
        var tokens = Lex(Html, "<span>Total: {{ booking.total | currency: 'EUR' }} of {{ count || 0 }}</span>");

        Assert.Contains("{{=Punctuation", tokens);
        Assert.Contains("booking=Text", tokens);
        Assert.Contains("currency=Function", tokens); // after a single "|"
        Assert.Contains("'EUR'=String", tokens);
        Assert.Contains("count=Text", tokens); // after "||": not a pipe
        Assert.Contains("0=Number", tokens);
        Assert.Contains("}}=Punctuation", tokens);
        Assert.DoesNotContain(tokens, t => t.StartsWith("Total", StringComparison.Ordinal)); // plain text stays plain
    }

    [Fact]
    public void Control_flow_blocks_are_keywords_with_their_conditions_as_code()
    {
        var tokens = Lex(Html,
            "@if (items.length > 0) {",
            "  @for (item of items; track item.id) {",
            "    <li>{{ item.name }}</li>",
            "  } @empty {",
            "  }",
            "} @else if (loading) {",
            "  @let total = items.length;",
            "}");

        Assert.Contains("@if=Keyword", tokens);
        Assert.Contains("@for=Keyword", tokens);
        Assert.Contains("of=Keyword", tokens);
        Assert.Contains("track=Keyword", tokens);
        Assert.Contains("@empty=Keyword", tokens);
        Assert.Contains("@else=Keyword", tokens);
        Assert.Contains("if=Keyword", tokens);
        Assert.Contains("@let=Keyword", tokens);
        Assert.Equal(4, tokens.Count(t => t == "}=Punctuation"));
    }

    [Fact]
    public void Comments_entities_and_values_over_several_lines()
    {
        var tokens = Lex(Html,
            "<!-- a comment",
            "   <div>still a comment</div> -->",
            "<p title=\"first line",
            "second line\">a &amp; b, mail@example.com</p>");

        Assert.Equal("<!-- a comment=Comment", tokens[0]);
        Assert.Equal("   <div>still a comment</div> -->=Comment", tokens[1]);
        Assert.Contains("\"first line=String", tokens);
        Assert.Contains("second line\"=String", tokens);
        Assert.Contains("&amp;=Constant", tokens);
        Assert.DoesNotContain(tokens, t => t.StartsWith("@example", StringComparison.Ordinal)); // not a block
    }

    [Fact]
    public void Xml_has_no_template_syntax()
    {
        var tokens = Lex(Xml, "<Item Include=\"{{ x }}\" Condition=\"'$(A)' == ''\">{{ text }}</Item>");

        Assert.Contains("Include=Type", tokens);
        Assert.Contains("\"{{ x }}\"=String", tokens);
        Assert.DoesNotContain("{{=Punctuation", tokens);
    }
}
