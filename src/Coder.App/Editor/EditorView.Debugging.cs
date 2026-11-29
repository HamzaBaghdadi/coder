using Avalonia;
using Avalonia.Media;
using Coder.App.Theme;

namespace Coder.App.Editor;

/// <summary>How a line's breakpoint is drawn in the gutter.</summary>
public enum BreakpointGlyph
{
    None,
    Enabled,
    Conditional,
    Disabled,
}

/// <summary>
/// Debugging in the editor, like VS Code: breakpoints as red dots left of the line numbers (a click there
/// sets or removes one, and a faint dot shows where the pointer would set it), and the line where the
/// program is paused, highlighted with a yellow arrow.
/// </summary>
public sealed partial class EditorView
{
    private const double BreakpointRadius = 4.5;

    private static readonly IBrush BreakpointBrush = new SolidColorBrush(Color.Parse("#E5484D"));
    private static readonly IBrush BreakpointHoverBrush = new SolidColorBrush(Color.Parse("#E5484D"), 0.4);
    private static readonly IPen DisabledBreakpointPen = new Pen(new SolidColorBrush(Color.Parse("#8B8D98")), 1.5);
    private static readonly IBrush ConditionMark = new SolidColorBrush(Color.Parse("#1A1B1F"));
    private static readonly IBrush ExecutionLineBrush = new SolidColorBrush(Color.Parse("#FFC53D"), 0.16);
    private static readonly IBrush ExecutionArrowBrush = new SolidColorBrush(Color.Parse("#FFC53D"));

    private Func<int, BreakpointGlyph> _breakpoints = _ => BreakpointGlyph.None;
    private Func<int?> _executionLine = () => null;
    private int? _breakpointHoverLine;

    /// <summary>A click left of the line numbers, on this (zero-based) line: set or remove its breakpoint.</summary>
    public event EventHandler<int>? BreakpointToggleRequested;

    /// <summary>Each line's breakpoint, and the paused line (zero-based) in this file; read on every repaint.</summary>
    public void SetDebugSource(Func<int, BreakpointGlyph> breakpoints, Func<int?> executionLine)
    {
        _breakpoints = breakpoints;
        _executionLine = executionLine;
        InvalidateVisual();
    }

    /// <summary>For tests: the breakpoint drawn on a line, and the highlighted paused line.</summary>
    internal BreakpointGlyph ShownBreakpoint(int line) => _breakpoints(line);

    internal int? ShownExecutionLine => _executionLine();

    /// <summary>For tests: the center of a line's breakpoint dot (view coordinates).</summary>
    internal Point BreakpointCenter(int line) => new(GutterPaddingLeft / 2 + 1, LineTop(line) + _metrics.LineHeight / 2);

    /// <summary>Breakpoints take the space left of the line numbers.</summary>
    private static bool IsInBreakpointColumn(Point position) => position.X >= 0 && position.X < GutterPaddingLeft;

    private bool TryClickBreakpointColumn(Point position)
    {
        if (_editor is null || !IsInBreakpointColumn(position) || BreakpointToggleRequested is null)
        {
            return false;
        }

        BreakpointToggleRequested(this, LineAtY(position.Y));
        return true;
    }

    private void TrackBreakpointHover(Point? position)
    {
        int? line = position is { } p && _editor is not null && IsInBreakpointColumn(p) && BreakpointToggleRequested is not null ? LineAtY(p.Y) : null;
        if (line != _breakpointHoverLine)
        {
            _breakpointHoverLine = line;
            InvalidateVisual();
        }
    }

    /// <summary>The paused line's highlight, under the text.</summary>
    private void DrawExecutionLine(DrawingContext context, int firstLine, int lastLine, double width)
    {
        if (_executionLine() is { } line && line >= firstLine && line <= lastLine)
        {
            context.FillRectangle(ExecutionLineBrush, new Rect(0, LineTop(line), width, _metrics.LineHeight));
        }
    }

    /// <summary>The dots and the paused line's arrow, in the gutter.</summary>
    private void DrawBreakpoints(DrawingContext context, int firstLine, int lastLine)
    {
        var centerX = GutterPaddingLeft / 2 + 1;
        for (var line = firstLine; line <= lastLine; line = NextLine(line))
        {
            var center = new Point(centerX, LineTop(line) + _metrics.LineHeight / 2);
            switch (_breakpoints(line))
            {
                case BreakpointGlyph.Enabled:
                    context.DrawEllipse(BreakpointBrush, null, center, BreakpointRadius, BreakpointRadius);
                    break;
                case BreakpointGlyph.Conditional:
                    context.DrawEllipse(BreakpointBrush, null, center, BreakpointRadius, BreakpointRadius);
                    context.FillRectangle(ConditionMark, new Rect(center.X - 2.5, center.Y - 2, 5, 1.2));
                    context.FillRectangle(ConditionMark, new Rect(center.X - 2.5, center.Y + 0.8, 5, 1.2));
                    break;
                case BreakpointGlyph.Disabled:
                    context.DrawEllipse(null, DisabledBreakpointPen, center, BreakpointRadius - 0.75, BreakpointRadius - 0.75);
                    break;
                default:
                    if (line == _breakpointHoverLine)
                    {
                        context.DrawEllipse(BreakpointHoverBrush, null, center, BreakpointRadius, BreakpointRadius);
                    }

                    break;
            }
        }

        if (_executionLine() is { } paused && paused >= firstLine && paused <= lastLine)
        {
            // A right-pointing arrow over the dot column, as VS Code draws it.
            var top = LineTop(paused) + _metrics.LineHeight / 2;
            var left = 3.0;
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                g.BeginFigure(new Point(left, top - 3), true);
                g.LineTo(new Point(left + 8, top - 3));
                g.LineTo(new Point(left + 8, top - 6));
                g.LineTo(new Point(left + 14, top));
                g.LineTo(new Point(left + 8, top + 6));
                g.LineTo(new Point(left + 8, top + 3));
                g.LineTo(new Point(left, top + 3));
                g.EndFigure(true);
            }

            context.DrawGeometry(ExecutionArrowBrush, null, geometry);
        }
    }
}
