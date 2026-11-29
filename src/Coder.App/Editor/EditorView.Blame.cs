using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Coder.App.Theme;

namespace Coder.App.Editor;

/// <summary>
/// Inline blame: who last changed the caret's line, in faint italics after its end, like VS Code
/// ("You, 2 days ago • Fix the parser"). Shown only with a single caret and no selection.
/// </summary>
public sealed partial class EditorView
{
    private const int BlameGapColumns = 4;

    private Func<int, string?> _blame = _ => null;
    private (string Text, double FontSize, TextLayout Layout)? _blameLayout;

    /// <summary>Where the annotation was last drawn (view coordinates) and for which line; null when none shows.</summary>
    private (Rect Bounds, int Line)? _blameArea;

    private Avalonia.Threading.DispatcherTimer? _blameHoverTimer;
    private bool _isOverBlame;

    /// <summary>For tests: where the inline blame was last drawn.</summary>
    internal Rect? BlameBounds => _blameArea?.Bounds;

    /// <summary>The pointer rested on the inline blame: show its card (the line, and where the annotation is, in view coordinates).</summary>
    public event EventHandler<(int Line, Rect Bounds)>? BlameHoverRequested;

    /// <summary>The annotation for a line, or null (read on every repaint).</summary>
    public void SetBlameSource(Func<int, string?> blame)
    {
        _blame = blame;
        InvalidateVisual();
    }

    /// <summary>For tests: the annotation shown now, if any.</summary>
    internal string? ShownBlame => _editor is { } editor && editor.Selections.All.Count == 1 && editor.Selection.IsEmpty && CurrentSuggestion() is null
        ? _blame(editor.CaretPosition.Line)
        : null;

    private void DrawBlame(DrawingContext context)
    {
        if (ShownBlame is not { } text)
        {
            _blameArea = null;
            return;
        }

        // Shaped once per annotation: the caret blinks (repaints) far more often than the line changes.
        if (_blameLayout is not { } cached || cached.Text != text || cached.FontSize != _metrics.FontSize)
        {
            var layout = new TextLayout(text, new Typeface(Typography.Ui, FontStyle.Italic), _metrics.FontSize * 0.92, Palette.TextMuted);
            _blameLayout = cached = (text, _metrics.FontSize, layout);
        }

        var line = _editor!.CaretPosition.Line;
        var x = DecorationEndX(line) + BlameGapColumns * _metrics.CharWidth; // after any inlay hint and decoration at the line end
        var y = LineTop(line) + (_metrics.LineHeight - cached.Layout.Height) / 2;
        using (context.PushOpacity(0.8))
        {
            cached.Layout.Draw(context, new Point(x, y));
        }

        _blameArea = (new Rect(x, LineTop(line), cached.Layout.WidthIncludingTrailingWhitespace, _metrics.LineHeight), line);
    }

    /// <summary>
    /// Over the annotation, the pointer starts the blame card (after the same short pause as other hovers);
    /// returns true while it's there, so the word hover stays out of the way.
    /// </summary>
    private bool TrackBlameHover(Point position)
    {
        var over = _blameArea is { } area && area.Bounds.Contains(position);
        if (over == _isOverBlame)
        {
            return over;
        }

        _isOverBlame = over;
        if (!over)
        {
            _blameHoverTimer?.Stop();
            HoverEnded?.Invoke(this, EventArgs.Empty); // the card goes after its grace period, unless the pointer moves onto it
            return false;
        }

        EndHover();
        _blameHoverTimer ??= new Avalonia.Threading.DispatcherTimer(HoverDelay, Avalonia.Threading.DispatcherPriority.Input, (_, _) =>
        {
            _blameHoverTimer!.Stop();
            if (_isOverBlame && _blameArea is { } shown)
            {
                BlameHoverRequested?.Invoke(this, (shown.Line, shown.Bounds));
            }
        });
        _blameHoverTimer.Stop();
        _blameHoverTimer.Start();
        return true;
    }
}
