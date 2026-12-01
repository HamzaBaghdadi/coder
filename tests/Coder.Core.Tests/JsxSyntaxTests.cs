using Coder.Core.Syntax;

namespace Coder.Core.Tests;

/// <summary>JSX in .tsx/.jsx files: elements colored like HTML, code inside { }, and plain .ts untouched.</summary>
public sealed class JsxSyntaxTests
{
    private static readonly LanguageDefinition Tsx = Languages.FromFileName("Hero.tsx");

    /// <summary>Lexes the lines in order; returns each line's tokens as "text=Kind", and the state after the last line.</summary>
    private static (List<List<string>> Lines, LexState End) Lex(LanguageDefinition language, params string[] lines)
    {
        var lexer = new LineLexer(language);
        var state = LexState.Normal;
        var shown = new List<List<string>>();
        foreach (var line in lines)
        {
            var tokens = new List<Token>();
            state = lexer.Tokenize(line, state, tokens);
            shown.Add(tokens.Select(t => $"{line.Substring(t.Start, t.Length)}={t.Kind}").ToList());
        }

        return (shown, state);
    }

    [Fact]
    public void Tsx_and_jsx_files_color_jsx_and_keep_their_language_id()
    {
        Assert.True(Tsx.Jsx);
        Assert.Equal("typescript", Tsx.Id); // the language servers, snippets and settings key on the id
        Assert.True(Languages.FromFileName("App.jsx") is { Jsx: true, Id: "javascript" });
        Assert.False(Languages.FromFileName("api.ts").Jsx);
    }

    [Fact]
    public void A_component_colors_tags_attributes_text_and_expressions()
    {
        var (lines, end) = Lex(Tsx,
            "export default function Hero({ title }: { title: string }) {",
            "  return (",
            "    <section className=\"hero\" id='top'>",
            "      <h1>{title}</h1>",
            "      <p>We're here &amp; ready, don't wait</p>",
            "      <Button variant=\"primary\" onClick={() => setOpen(true)} />",
            "    </section>",
            "  );",
            "}");

        Assert.Contains("section=Keyword", lines[2]);
        Assert.Contains("className=Type", lines[2]);
        Assert.Contains("\"hero\"=String", lines[2]);
        Assert.Contains("'top'=String", lines[2]);
        Assert.Equal(["<=Punctuation", "h1=Keyword", ">=Punctuation", "{=Punctuation", "}=Punctuation", "</=Punctuation", "h1=Keyword", ">=Punctuation"], lines[3]);

        // Text: apostrophes are not strings, words are not keywords; entities stand out.
        Assert.DoesNotContain(lines[4], t => t.EndsWith("=String", StringComparison.Ordinal));
        Assert.Contains("&amp;=Constant", lines[4]);

        Assert.Contains("Button=Type", lines[5]); // a component
        Assert.Contains("onClick=Type", lines[5]);
        Assert.Contains("setOpen=Function", lines[5]); // code inside { }
        Assert.Contains("true=Constant", lines[5]);
        Assert.Contains("/>=Punctuation", lines[5]);

        Assert.Contains("section=Keyword", lines[6]);
        Assert.Equal([")=Punctuation", ";=Punctuation"], lines[7]); // back in code after the element
        Assert.Equal(LexState.Normal, end);
    }

    [Fact]
    public void Attributes_and_expressions_can_span_lines()
    {
        var (lines, end) = Lex(Tsx,
            "  return (",
            "    <ul",
            "      className=\"list\"",
            "      onClick={() => {",
            "        track('open');",
            "      }}",
            "    >",
            "      {items.map((item) => (",
            "        <li key={item.id}>{item.name}</li>",
            "      ))}",
            "      Don't stop",
            "    </ul>",
            "  );");

        Assert.Equal(["className=Type", "==Operator", "\"list\"=String"], lines[2]);
        Assert.Contains("track=Function", lines[4]); // code inside a { } that opened a line earlier
        Assert.Contains("'open'=String", lines[4]);
        Assert.Equal([">=Punctuation"], lines[6]);
        Assert.Contains("map=Function", lines[7]);
        Assert.Contains("li=Keyword", lines[8]);
        Assert.Contains("key=Type", lines[8]);
        Assert.Empty(lines[10]); // children text again after the expression, apostrophe and all
        Assert.Contains("ul=Keyword", lines[11]);
        Assert.Equal(LexState.Normal, end);
    }

    [Fact]
    public void Generics_and_comparisons_are_not_tags()
    {
        var (lines, end) = Lex(Tsx,
            "const [name, setName] = useState<string>('');",
            "if (count < limit && a<b) { go(); }",
            "const el = <Fragment>ok</Fragment>;");

        Assert.Contains("string=Type", lines[0]);
        Assert.DoesNotContain(lines[0], t => t == "string=Keyword");
        // "limit" and "b" are never tag names, and the comparisons stay operators.
        Assert.Equal(["if=Keyword"], lines[1].Where(t => t.EndsWith("=Keyword", StringComparison.Ordinal) || t.EndsWith("=Type", StringComparison.Ordinal)));
        Assert.Equal(2, lines[1].Count(t => t == "<=Operator"));
        Assert.Contains("Fragment=Type", lines[2]);
        Assert.Equal(LexState.Normal, end);
    }

    [Fact]
    public void Fragments_and_plain_typescript()
    {
        var (lines, _) = Lex(Tsx, "return <>", "  <Header />", "</>;");
        Assert.Contains("Header=Type", lines[1]);
        Assert.Equal(["</=Punctuation", ">=Punctuation", ";=Punctuation"], lines[2]);

        // A .ts file has no JSX: <T> is a type assertion.
        var (ts, _) = Lex(Languages.FromFileName("api.ts"), "const x = <Config>load();");
        Assert.DoesNotContain("Config=Keyword", ts[0]);
    }
}
