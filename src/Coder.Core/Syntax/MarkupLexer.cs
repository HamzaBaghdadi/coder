namespace Coder.Core.Syntax;

/// <summary>
/// Colors HTML and XML: tags, attributes and their values, comments and entities, with a start tag's
/// attributes continuing over several lines. With <see cref="LanguageDefinition.TemplateSyntax"/> (HTML), it
/// also colors Angular templates (Vue's look alike): bindings (<c>[value]</c>, <c>(click)</c>, <c>[(ngModel)]</c>,
/// <c>*ngIf</c>, <c>#ref</c>, <c>@trigger</c>, <c>:prop</c>, <c>v-if</c>) with their values as code,
/// <c>{{ interpolation }}</c> and pipes, and control flow blocks (<c>@if (…) {</c>, <c>@for</c>, <c>@switch</c>,
/// <c>@defer</c>, <c>@let</c>…). Approximate by design, like <see cref="LineLexer"/>: fast, one line at a time.
/// </summary>
internal sealed class MarkupLexer(LanguageDefinition language)
{
    private const string Operators = "+-*/%=<>!&|^~?:";
    private const string Punctuation = "()[]{};,.";

    private static readonly System.Buffers.SearchValues<char> NotInEntity = System.Buffers.SearchValues.Create(" <>&\"'");

    private static readonly HashSet<string> Blocks = new(StringComparer.Ordinal)
    {
        "if", "else", "for", "empty", "switch", "case", "default", "defer", "placeholder", "loading", "error", "let",
    };

    private static readonly HashSet<string> ExpressionKeywords = new(StringComparer.Ordinal)
    {
        "let", "of", "as", "track", "when", "else", "then", "index", "typeof", "in", "this", "async", "await",
    };

    private static readonly HashSet<string> ExpressionConstants = new(StringComparer.Ordinal)
    {
        "true", "false", "null", "undefined", "NaN", "Infinity",
    };

    private bool Template => language.TemplateSyntax;

    public LexState Tokenize(ReadOnlySpan<char> line, LexState state, List<Token> tokens)
    {
        var i = 0;
        var mode = state;
        var bindingValue = false;

        // Carried over from the line before: finish what it left open.
        switch (state)
        {
            case LexState.BlockComment:
                if (!TryClose(line, ref i, "-->", TokenKind.Comment, tokens, 0))
                {
                    return LexState.BlockComment;
                }

                mode = LexState.Normal;
                break;
            case LexState.MarkupValueDouble or LexState.MarkupValueSingle:
                if (!CloseValue(line, ref i, state == LexState.MarkupValueDouble ? '"' : '\'', tokens))
                {
                    return state;
                }

                mode = LexState.MarkupTag;
                break;
            case LexState.MarkupExpressionDouble or LexState.MarkupExpressionSingle:
                var quote = state == LexState.MarkupExpressionDouble ? '"' : '\'';
                Expression(line, ref i, tokens, stopAt: quote);
                if (i >= line.Length)
                {
                    return state;
                }

                Add(tokens, i, 1, TokenKind.String); // the closing quote
                i++;
                mode = LexState.MarkupTag;
                break;
            case LexState.MarkupInterpolation:
                if (!CloseInterpolation(line, ref i, tokens))
                {
                    return LexState.MarkupInterpolation;
                }

                mode = LexState.Normal;
                break;
        }

        while (i < line.Length)
        {
            if (mode == LexState.MarkupTag)
            {
                var c = line[i];
                if (char.IsWhiteSpace(c))
                {
                    i++;
                }
                else if (c == '>' || (c == '/' && i + 1 < line.Length && line[i + 1] == '>') || (c == '?' && i + 1 < line.Length && line[i + 1] == '>'))
                {
                    var length = c == '>' ? 1 : 2;
                    Add(tokens, i, length, TokenKind.Punctuation);
                    i += length;
                    mode = LexState.Normal;
                }
                else if (c == '=')
                {
                    Add(tokens, i, 1, TokenKind.Operator);
                    i++;
                }
                else if (c is '"' or '\'')
                {
                    var quoteStart = i;
                    i++;
                    if (bindingValue)
                    {
                        // A binding's value is code between its quotes.
                        Add(tokens, quoteStart, 1, TokenKind.String);
                        Expression(line, ref i, tokens, stopAt: c);
                        if (i >= line.Length)
                        {
                            return c == '"' ? LexState.MarkupExpressionDouble : LexState.MarkupExpressionSingle;
                        }

                        Add(tokens, i, 1, TokenKind.String);
                        i++;
                    }
                    else if (!CloseValue(line, ref i, c, tokens, start: quoteStart))
                    {
                        return c == '"' ? LexState.MarkupValueDouble : LexState.MarkupValueSingle;
                    }

                    bindingValue = false;
                }
                else
                {
                    // An attribute name, or an unquoted value right after "=".
                    var start = i;
                    var afterEquals = PreviousNonSpace(line, start) == '=';
                    while (i < line.Length && !char.IsWhiteSpace(line[i]) && line[i] is not ('=' or '>' or '"' or '\'')
                           && !(line[i] == '/' && i + 1 < line.Length && line[i + 1] == '>'))
                    {
                        i++;
                    }

                    if (i == start)
                    {
                        i++; // a stray character: move on
                        continue;
                    }

                    if (afterEquals)
                    {
                        Add(tokens, start, i - start, TokenKind.String);
                        bindingValue = false;
                    }
                    else
                    {
                        bindingValue = Template && IsBinding(line[start..i]);
                        Add(tokens, start, i - start, bindingValue ? TokenKind.Function : TokenKind.Type);
                    }
                }

                continue;
            }

            // Between tags: text, comments, tags, entities, and (in templates) interpolation and blocks.
            var rest = line[i..];
            if (rest.StartsWith("<!--"))
            {
                var start = i;
                i += 4;
                if (!TryClose(line, ref i, "-->", TokenKind.Comment, tokens, start))
                {
                    return LexState.BlockComment;
                }
            }
            else if (rest.Length > 1 && rest[0] == '<' && (char.IsLetter(rest[1]) || rest[1] is '/' or '!' or '?'))
            {
                var start = i;
                i += rest[1] is '/' or '!' or '?' ? 2 : 1;
                Add(tokens, start, i - start, TokenKind.Punctuation);
                var name = i;
                while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] is '-' or '_' or ':' or '.'))
                {
                    i++;
                }

                Add(tokens, name, i - name, TokenKind.Keyword);
                mode = LexState.MarkupTag;
                bindingValue = false;
            }
            else if (rest[0] == '&' && rest.IndexOf(';') is > 1 and < 12 and var end && IsEntity(rest[1..end]))
            {
                Add(tokens, i, end + 1, TokenKind.Constant);
                i += end + 1;
            }
            else if (Template && rest.StartsWith("{{"))
            {
                Add(tokens, i, 2, TokenKind.Punctuation);
                i += 2;
                if (!CloseInterpolation(line, ref i, tokens))
                {
                    return LexState.MarkupInterpolation;
                }
            }
            else if (Template && rest[0] == '@' && (i == 0 || !char.IsLetterOrDigit(line[i - 1])) && BlockName(rest) is { Length: > 0 } block)
            {
                Add(tokens, i, block.Length + 1, TokenKind.Keyword);
                i += block.Length + 1;
                ControlFlowTail(line, ref i, tokens, block);
            }
            else if (Template && rest[0] == '}' && IsBlockClose(line, i))
            {
                Add(tokens, i, 1, TokenKind.Punctuation);
                i++;
            }
            else
            {
                i++; // plain text
            }
        }

        return mode == LexState.MarkupTag ? LexState.MarkupTag : LexState.Normal;
    }

    /// <summary>Angular and Vue binding names: <c>[x]</c> <c>(x)</c> <c>[(x)]</c> <c>*x</c> <c>#x</c> <c>@x</c> <c>:x</c> <c>v-x</c> <c>bind-x</c> <c>on-x</c> <c>let-x</c>.</summary>
    private static bool IsBinding(ReadOnlySpan<char> name) =>
        name.Length > 1 && (name[0] is '[' or '(' or '*' or '#' or '@' or ':'
            || name.StartsWith("v-") || name.StartsWith("bind-") || name.StartsWith("on-") || name.StartsWith("bindon-") || name.StartsWith("let-"));

    private static bool IsEntity(ReadOnlySpan<char> name) =>
        name.Length > 0 && (name[0] == '#' || char.IsLetter(name[0])) && !name.ContainsAny(NotInEntity);

    private static string? BlockName(ReadOnlySpan<char> rest)
    {
        var end = 1;
        while (end < rest.Length && char.IsLetter(rest[end]))
        {
            end++;
        }

        var name = rest[1..end].ToString();
        return Blocks.Contains(name) ? name : null;
    }

    /// <summary>A "}" that closes a control flow block: alone, or before "@else" (not a "}" in plain prose… mostly).</summary>
    private static bool IsBlockClose(ReadOnlySpan<char> line, int index)
    {
        var before = line[..index].Trim();
        var after = line[(index + 1)..].TrimStart();
        return before.Length == 0 && (after.Length == 0 || after[0] == '@' || after[0] == '<');
    }

    /// <summary>After a block keyword: "else if", the "(…)" expression (Angular's "; track x" inside it too), "{", and "@let x = …;".</summary>
    private void ControlFlowTail(ReadOnlySpan<char> line, ref int i, List<Token> tokens, string block)
    {
        SkipSpaces(line, ref i);
        if (block == "else" && line[i..].StartsWith("if") && (i + 2 >= line.Length || !char.IsLetterOrDigit(line[i + 2])))
        {
            Add(tokens, i, 2, TokenKind.Keyword);
            i += 2;
            SkipSpaces(line, ref i);
        }

        if (block == "let")
        {
            Expression(line, ref i, tokens, stopAt: ';');
            if (i < line.Length)
            {
                Add(tokens, i, 1, TokenKind.Punctuation);
                i++;
            }

            return;
        }

        if (i < line.Length && line[i] == '(')
        {
            Add(tokens, i, 1, TokenKind.Punctuation);
            i++;
            Expression(line, ref i, tokens, stopAt: ')');
            if (i < line.Length)
            {
                Add(tokens, i, 1, TokenKind.Punctuation);
                i++;
            }

            SkipSpaces(line, ref i);
        }

        if (i < line.Length && line[i] == '{')
        {
            Add(tokens, i, 1, TokenKind.Punctuation);
            i++;
        }
    }

    private bool CloseInterpolation(ReadOnlySpan<char> line, ref int i, List<Token> tokens)
    {
        Expression(line, ref i, tokens, stopAt: '}', stopTwice: true);
        if (i >= line.Length)
        {
            return false;
        }

        Add(tokens, i, 2, TokenKind.Punctuation);
        i += 2;
        return true;
    }

    /// <summary>
    /// Code in a template (a binding's value, an interpolation, a block's condition): strings, numbers,
    /// keywords and constants, calls, and pipes (<c>| date</c>). Stops at <paramref name="stopAt"/> outside
    /// strings and brackets (<c>}}</c> when <paramref name="stopTwice"/>), or at the end of the line.
    /// </summary>
    private static void Expression(ReadOnlySpan<char> line, ref int i, List<Token> tokens, char stopAt, bool stopTwice = false)
    {
        var depth = 0;
        var afterPipe = false;
        while (i < line.Length)
        {
            var c = line[i];
            if (depth == 0 && c == stopAt && (!stopTwice || (i + 1 < line.Length && line[i + 1] == stopAt)))
            {
                return;
            }

            if (char.IsWhiteSpace(c))
            {
                i++;
            }
            else if ((c is '\'' or '"' or '`') && c != stopAt)
            {
                var start = i;
                i++;
                while (i < line.Length && line[i] != c)
                {
                    i += line[i] == '\\' ? 2 : 1;
                }

                i = Math.Min(i + 1, line.Length);
                Add(tokens, start, i - start, TokenKind.String);
            }
            else if (char.IsAsciiDigit(c))
            {
                var start = i;
                while (i < line.Length && (char.IsAsciiDigit(line[i]) || line[i] == '.'))
                {
                    i++;
                }

                Add(tokens, start, i - start, TokenKind.Number);
            }
            else if (char.IsLetter(c) || c is '_' or '$')
            {
                var start = i;
                while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] is '_' or '$'))
                {
                    i++;
                }

                var word = line[start..i].ToString();
                var kind = afterPipe ? TokenKind.Function
                    : ExpressionConstants.Contains(word) ? TokenKind.Constant
                    : ExpressionKeywords.Contains(word) ? TokenKind.Keyword
                    : line[i..].TrimStart().StartsWith('(') ? TokenKind.Function
                    : TokenKind.Text;
                Add(tokens, start, i - start, kind);
                afterPipe = false;
            }
            else
            {
                if (c is '(' or '[' or '{')
                {
                    depth++;
                }
                else if (c is ')' or ']' or '}' && depth > 0)
                {
                    depth--;
                }

                // A pipe is a single "|" ("||" is "or"): the name after it is the pipe's.
                afterPipe = c == '|' && (i + 1 >= line.Length || line[i + 1] != '|') && (i == 0 || line[i - 1] != '|');
                Add(tokens, i, 1, Operators.Contains(c) ? TokenKind.Operator : Punctuation.Contains(c) ? TokenKind.Punctuation : TokenKind.Text);
                i++;
            }
        }
    }

    /// <summary>The rest of a quoted value: up to and including the closing quote (true), or to the end of the line.</summary>
    private static bool CloseValue(ReadOnlySpan<char> line, ref int i, char quote, List<Token> tokens, int start = -1)
    {
        start = start < 0 ? i : start;
        var found = line[i..].IndexOf(quote);
        if (found < 0)
        {
            Add(tokens, start, line.Length - start, TokenKind.String);
            i = line.Length;
            return false;
        }

        i += found + 1;
        Add(tokens, start, i - start, TokenKind.String);
        return true;
    }

    private static bool TryClose(ReadOnlySpan<char> line, ref int i, string close, TokenKind kind, List<Token> tokens, int start)
    {
        var found = line[i..].IndexOf(close);
        if (found < 0)
        {
            Add(tokens, start, line.Length - start, kind);
            i = line.Length;
            return false;
        }

        i += found + close.Length;
        Add(tokens, start, i - start, kind);
        return true;
    }

    private static char PreviousNonSpace(ReadOnlySpan<char> line, int index)
    {
        for (var j = index - 1; j >= 0; j--)
        {
            if (!char.IsWhiteSpace(line[j]))
            {
                return line[j];
            }
        }

        return '\0';
    }

    private static void SkipSpaces(ReadOnlySpan<char> line, ref int i)
    {
        while (i < line.Length && char.IsWhiteSpace(line[i]))
        {
            i++;
        }
    }

    private static void Add(List<Token> tokens, int start, int length, TokenKind kind)
    {
        if (length > 0)
        {
            tokens.Add(new Token(start, length, kind));
        }
    }
}
