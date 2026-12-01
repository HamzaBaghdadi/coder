namespace Coder.Core.Syntax;

/// <summary>
/// JSX in .jsx/.tsx files: elements, attributes and children colored like HTML, with code inside <c>{ }</c>.
/// Within a line a small stack follows code → element → expression → element…; across lines the state keeps
/// the innermost element run (its depth, and whether it is in a tag, its children, or a <c>{ }</c> inside them).
/// Deeper nesting that ends a line falls back to that innermost run, which keeps the colors right in practice.
/// </summary>
public sealed partial class LineLexer
{
    // Line states for JSX, packed into LexState's byte (see LexState): a start tag left open at depth d,
    // children of d open elements, or a { } expression (b braces deep) in a tag or in children.
    private const int JsxTagBase = 32;        // 32..47:   in a start tag, d = 0..15 elements around it
    private const int JsxChildrenBase = 48;   // 48..63:   in children, d = 1..15
    private const int JsxTagExprBase = 64;    // 64..127:  { } in a tag, d * 4 + (b - 1)
    private const int JsxChildExprBase = 128; // 128..191: { } in children, d * 4 + (b - 1)
    private const int MaxDepth = 15;
    private const int MaxBraces = 4;

    private enum FrameKind : byte
    {
        Code,
        Element,
    }

    /// <summary>Code (Braces: open braces of a { } expression; -1 at the top), or a run of elements.</summary>
    private struct Frame
    {
        public FrameKind Kind;
        public int Depth;     // Element: elements open in this run
        public bool InTag;    // Element: inside a start tag (attributes)
        public int Braces;    // Code: braces open in this expression
    }

    private readonly List<Frame> _frames = [];

    /// <summary>Among the children of an element (text, tags), at the end of a line or a prefix of one.</summary>
    public static bool IsJsxChildren(LexState state) => (byte)state is >= JsxChildrenBase and < JsxTagExprBase;

    /// <summary>In a { } expression inside JSX (code).</summary>
    public static bool IsJsxExpression(LexState state) => (byte)state >= JsxTagExprBase;

    private LexState TokenizeJsx(ReadOnlySpan<char> line, LexState state, List<Token> tokens)
    {
        var i = 0;
        _frames.Clear();
        _frames.Add(new Frame { Kind = FrameKind.Code, Braces = -1 });
        var value = (byte)state;
        switch (state)
        {
            case LexState.BlockComment:
                if (!TryClose(line, ref i, _language.BlockComment!.Value.Close, TokenKind.Comment, tokens))
                {
                    return LexState.BlockComment;
                }

                break;
            case LexState.MultiLineString:
                if (!TryClose(line, ref i, _language.MultiLineStringDelimiter!, TokenKind.String, tokens))
                {
                    return LexState.MultiLineString;
                }

                break;
            default:
                if (value >= JsxChildExprBase)
                {
                    var packed = value - JsxChildExprBase;
                    _frames.Add(new Frame { Kind = FrameKind.Element, Depth = packed / 4 });
                    _frames.Add(new Frame { Kind = FrameKind.Code, Braces = packed % 4 + 1 });
                }
                else if (value >= JsxTagExprBase)
                {
                    var packed = value - JsxTagExprBase;
                    _frames.Add(new Frame { Kind = FrameKind.Element, Depth = packed / 4, InTag = true });
                    _frames.Add(new Frame { Kind = FrameKind.Code, Braces = packed % 4 + 1 });
                }
                else if (value >= JsxChildrenBase)
                {
                    _frames.Add(new Frame { Kind = FrameKind.Element, Depth = value - JsxChildrenBase });
                }
                else if (value >= JsxTagBase)
                {
                    _frames.Add(new Frame { Kind = FrameKind.Element, Depth = value - JsxTagBase, InTag = true });
                }

                break;
        }

        // What came before, for telling a tag ("return <div>") from a comparison or a generic ("a < b", "useState<T>").
        var previous = '\0';
        var previousWord = default(Range);
        while (i < line.Length)
        {
            var top = _frames[^1];
            var c = line[i];
            if (top.Kind == FrameKind.Element && !top.InTag)
            {
                // Children: text until a tag or a { } expression.
                if (c == '{')
                {
                    Add(tokens, i, 1, TokenKind.Punctuation);
                    _frames.Add(new Frame { Kind = FrameKind.Code, Braces = 1 });
                    previous = '{';
                    i++;
                }
                else if (c == '<' && i + 1 < line.Length && line[i + 1] == '/')
                {
                    i = CloseTag(line, i, tokens);
                    top.Depth--;
                    SetTop(top);
                    if (top.Depth <= 0)
                    {
                        _frames.RemoveAt(_frames.Count - 1);
                        previous = ')'; // back in code after an element: what follows is an operator, not a tag
                    }
                }
                else if (c == '<' && i + 1 < line.Length && (IsTagNameStart(line[i + 1]) || line[i + 1] == '>'))
                {
                    i = OpenTag(line, i, tokens, ref top);
                    SetTop(top);
                }
                else if (c == '&' && Entity(line, i) is > 0 and var length)
                {
                    Add(tokens, i, length, TokenKind.Constant); // &nbsp; &amp; …
                    i += length;
                }
                else
                {
                    i++; // text
                }

                continue;
            }

            if (top.Kind == FrameKind.Element)
            {
                // A start tag: attribute names, values, { } expressions, until > or />.
                if (char.IsWhiteSpace(c))
                {
                    i++;
                }
                else if (c == '/' && i + 1 < line.Length && line[i + 1] == '>')
                {
                    Add(tokens, i, 2, TokenKind.Punctuation);
                    i += 2;
                    top.InTag = false;
                    SetTop(top);
                    if (top.Depth == 0)
                    {
                        _frames.RemoveAt(_frames.Count - 1); // a self-closed element on its own: back in code
                        previous = ')';
                    }
                }
                else if (c == '>')
                {
                    Add(tokens, i, 1, TokenKind.Punctuation);
                    i++;
                    top.InTag = false;
                    top.Depth = Math.Min(top.Depth + 1, MaxDepth);
                    SetTop(top);
                }
                else if (c == '{')
                {
                    Add(tokens, i, 1, TokenKind.Punctuation);
                    _frames.Add(new Frame { Kind = FrameKind.Code, Braces = 1 });
                    previous = '{';
                    i++;
                }
                else if (c is '"' or '\'')
                {
                    var start = i;
                    i = SkipString(line, i);
                    Add(tokens, start, i - start, TokenKind.String);
                }
                else if (IsTagNameStart(c))
                {
                    var start = i;
                    while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] is '-' or ':' or '_' or '$'))
                    {
                        i++;
                    }

                    Add(tokens, start, i - start, TokenKind.Type); // an attribute, colored as in HTML
                }
                else
                {
                    Add(tokens, i, 1, c == '=' ? TokenKind.Operator : TokenKind.Punctuation);
                    i++;
                }

                continue;
            }

            // Code: the language's usual tokens, plus braces that end an expression and tags that start JSX.
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            var rest = line[i..];
            if (_language.BlockComment is { } block && rest.StartsWith(block.Open))
            {
                var start = i;
                i += block.Open.Length;
                if (!TryClose(line, ref i, block.Close, TokenKind.Comment, tokens, start))
                {
                    return LexState.BlockComment;
                }

                continue;
            }

            if (_language.LineComment is { } lineComment && rest.StartsWith(lineComment))
            {
                Add(tokens, i, line.Length - i, TokenKind.Comment);
                break;
            }

            if (_language.MultiLineStringDelimiter is { } delimiter && rest.StartsWith(delimiter))
            {
                var start = i;
                i += delimiter.Length;
                if (!TryClose(line, ref i, delimiter, TokenKind.String, tokens, start))
                {
                    return LexState.MultiLineString;
                }

                previous = '"';
                continue;
            }

            if (c is '"' or '\'')
            {
                var start = i;
                i = SkipString(line, i);
                Add(tokens, start, i - start, TokenKind.String);
                previous = '"';
                continue;
            }

            if (char.IsAsciiDigit(c))
            {
                var start = i;
                i = SkipNumber(line, i);
                Add(tokens, start, i - start, TokenKind.Number);
                previous = '0';
                continue;
            }

            if (IsIdentifierStart(c))
            {
                var start = i;
                i = SkipIdentifier(line, i);
                var kind = ClassifyIdentifier(line, start, i, insideTag: false);
                if (kind != TokenKind.Text)
                {
                    Add(tokens, start, i - start, kind);
                }

                previous = 'a';
                previousWord = start..i;
                continue;
            }

            if (c == '<' && i + 1 < line.Length && (IsTagNameStart(line[i + 1]) || line[i + 1] == '>') && TagCanStart(line, previous, previousWord))
            {
                var element = new Frame { Kind = FrameKind.Element, InTag = true };
                _frames.Add(element);
                i = OpenTag(line, i, tokens, ref element);
                SetTop(element);
                continue;
            }

            if (c == '<' && i + 1 < line.Length && line[i + 1] == '/' && TagCanStart(line, previous, previousWord))
            {
                i = CloseTag(line, i, tokens); // closing an element opened above, where the run was lost
                previous = ')';
                continue;
            }

            if (top.Braces > 0 && c is '{' or '}')
            {
                Add(tokens, i, 1, TokenKind.Punctuation);
                i++;
                top.Braces += c == '{' ? 1 : -1;
                SetTop(top);
                if (top.Braces == 0)
                {
                    _frames.RemoveAt(_frames.Count - 1); // the expression ends: back in its tag or children
                }

                previous = c;
                continue;
            }

            Add(tokens, i, 1, Operators.Contains(c) ? TokenKind.Operator : Punctuation.Contains(c) ? TokenKind.Punctuation : TokenKind.Text);
            previous = c;
            i++;
        }

        return EndState();
    }

    private void SetTop(Frame frame) => _frames[^1] = frame;

    /// <summary>The state for the next line: the innermost element run, and the expression open in it if any.</summary>
    private LexState EndState()
    {
        var top = _frames[^1];
        if (top.Kind == FrameKind.Element)
        {
            var depth = Math.Min(top.Depth, MaxDepth);
            return top.InTag ? (LexState)(JsxTagBase + depth) : depth > 0 ? (LexState)(JsxChildrenBase + depth) : LexState.Normal;
        }

        if (top.Braces > 0 && _frames.Count >= 2 && _frames[^2] is { Kind: FrameKind.Element } owner)
        {
            var packed = Math.Min(owner.Depth, MaxDepth) * 4 + Math.Min(top.Braces, MaxBraces) - 1;
            return (LexState)((owner.InTag ? JsxTagExprBase : JsxChildExprBase) + packed);
        }

        return LexState.Normal;
    }

    /// <summary>
    /// A &lt; in code starts a tag after an operator, an opening bracket, a comma, =>, "return" and the like, or at
    /// the start of a line; not after a name or a closing bracket (a comparison, or a generic as in useState&lt;T&gt;).
    /// </summary>
    private static bool TagCanStart(ReadOnlySpan<char> line, char previous, Range previousWord)
    {
        if (previous == '\0')
        {
            return true;
        }

        if (previous == 'a')
        {
            return line[previousWord] is "return" or "yield" or "default" or "else" or "await";
        }

        return previous is '(' or ',' or '=' or ':' or '?' or '&' or '|' or '{' or '[' or '}' or '>' or ';' or '!';
    }

    private static bool IsTagNameStart(char c) => char.IsAsciiLetter(c) || c == '_' || c == '$';

    /// <summary>&lt;name (or the fragment &lt;&gt;): the name colored as a tag, lowercase as HTML, others as components.</summary>
    private static int OpenTag(ReadOnlySpan<char> line, int i, List<Token> tokens, ref Frame element)
    {
        Add(tokens, i, 1, TokenKind.Punctuation);
        i++;
        if (i < line.Length && line[i] == '>')
        {
            Add(tokens, i, 1, TokenKind.Punctuation); // <>: a fragment
            element.InTag = false;
            element.Depth = Math.Min(element.Depth + 1, MaxDepth);
            return i + 1;
        }

        var start = i;
        while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] is '.' or '-' or ':' or '_' or '$'))
        {
            i++;
        }

        Add(tokens, start, i - start, char.IsAsciiLetterLower(line[start]) ? TokenKind.Keyword : TokenKind.Type);
        element.InTag = true;
        return i;
    }

    /// <summary>&lt;/name&gt; (or &lt;/&gt;).</summary>
    private static int CloseTag(ReadOnlySpan<char> line, int i, List<Token> tokens)
    {
        Add(tokens, i, 2, TokenKind.Punctuation);
        i += 2;
        var start = i;
        while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] is '.' or '-' or ':' or '_' or '$'))
        {
            i++;
        }

        if (i > start)
        {
            Add(tokens, start, i - start, char.IsAsciiLetterLower(line[start]) ? TokenKind.Keyword : TokenKind.Type);
        }

        while (i < line.Length && char.IsWhiteSpace(line[i]))
        {
            i++;
        }

        if (i < line.Length && line[i] == '>')
        {
            Add(tokens, i, 1, TokenKind.Punctuation);
            i++;
        }

        return i;
    }

    /// <summary>The length of an entity (&amp;nbsp; &amp;#169;) at <paramref name="i"/>, or 0.</summary>
    private static int Entity(ReadOnlySpan<char> line, int i)
    {
        var end = i + 1;
        while (end < line.Length && end - i <= 10 && (char.IsAsciiLetterOrDigit(line[end]) || line[end] == '#'))
        {
            end++;
        }

        return end < line.Length && line[end] == ';' && end > i + 1 ? end - i + 1 : 0;
    }
}
