using Coder.Core.Lsp;
using Coder.Core.Text;

namespace Coder.Presentation.Editors;

/// <summary>
/// Error Lens, built into the editor: on each line with a problem, the most severe one's message is shown after
/// the line's end, colored by severity, with "+N" when the line has more. Hints are left out (they mostly fade
/// unused code). The lines follow edits, since the diagnostics they come from do.
/// </summary>
public static class ErrorLens
{
    /// <summary>One decoration per line with an error, warning or information, keyed by zero-based line.</summary>
    public static Dictionary<int, LineDecoration> Decorations(IReadOnlyList<DiagnosticMarker> diagnostics, TextDocument document)
    {
        var result = new Dictionary<int, LineDecoration>();
        var counts = new Dictionary<int, int>();
        var length = document.Length;
        foreach (var marker in diagnostics)
        {
            if (marker.Severity == DiagnosticSeverity.Hint || FirstLine(marker.Diagnostic.Message) is not { Length: > 0 } message)
            {
                continue;
            }

            var line = document.GetLineOfOffset(Math.Clamp(marker.Start, 0, length));
            var kind = Kind(marker.Severity);
            counts[line] = counts.GetValueOrDefault(line) + 1;
            if (!result.TryGetValue(line, out var shown) || kind > shown.Kind)
            {
                result[line] = new LineDecoration(line, message, kind); // the first reported among equals stays
            }
        }

        foreach (var (line, count) in counts.Where(c => c.Value > 1))
        {
            result[line] = result[line] with { Text = $"{result[line].Text}  +{count - 1}" };
        }

        return result;
    }

    private static DecorationKind Kind(DiagnosticSeverity severity) => severity switch
    {
        DiagnosticSeverity.Error => DecorationKind.Error,
        DiagnosticSeverity.Warning => DecorationKind.Warning,
        _ => DecorationKind.Information,
    };

    private static string FirstLine(string message)
    {
        var line = message.Split('\n', 2)[0].Trim();
        return line.Length > LineDecorations.MaxTextLength ? line[..LineDecorations.MaxTextLength] + "…" : line;
    }
}
