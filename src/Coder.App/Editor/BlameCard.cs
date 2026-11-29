using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Coder.App.Controls;
using Coder.App.Mvvm;
using Coder.App.Theme;
using Coder.Presentation.SourceControl;

namespace Coder.App.Editor;

/// <summary>
/// The card shown when hovering the inline blame, like VS Code's: who changed the line (with an initials
/// avatar), when (relative, then the exact date), the commit's whole message, and its hash with Copy and
/// Show in Graph. Lines changed since the last commit say just that.
/// </summary>
public sealed class BlameCard : Decorator
{
    private const double CardWidth = 440;

    private readonly StackPanel _content = new() { Spacing = Spacing.S, Margin = new Thickness(Spacing.M, Spacing.M - 2) };

    public BlameCard()
    {
        Width = CardWidth;
        IsVisible = false;
        var card = new Border
        {
            Background = Palette.Elevated,
            BorderBrush = Palette.BorderStrong,
            BorderThickness = new Thickness(1),
            CornerRadius = Spacing.RadiusLarge,
            Child = new ScrollViewer
            {
                MaxHeight = 340,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                Content = _content,
            },
        };
        ThemeManager.BindShadow(card, "0 8 24 0");
        AutomationProperties.SetName(this, "Blame");
        Child = card;
    }

    /// <summary>The details shown now (for tests).</summary>
    internal BlameDetails? Details { get; private set; }

    private Border? _avatar;

    /// <summary>The author's picture, once it has loaded, in place of the initials (only for the details still shown).</summary>
    public void SetAvatar(BlameDetails details, Avalonia.Media.Imaging.Bitmap picture)
    {
        if (ReferenceEquals(details, Details) && _avatar is { } avatar)
        {
            avatar.Child = new Image { Source = picture, Width = avatar.Width, Height = avatar.Height, Stretch = Stretch.UniformToFill };
            avatar.Background = Brushes.Transparent;
        }
    }

    /// <summary>For tests: whether the author's picture replaced the initials.</summary>
    internal bool ShowsPicture => _avatar?.Child is Image;

    /// <summary>Fills the card. <paramref name="copyHash"/> and <paramref name="showInGraph"/> act on the commit.</summary>
    public void Show(BlameDetails details, Action<string> copyHash, Action<string> showInGraph)
    {
        Details = details;
        _content.Children.Clear();

        var who = new TextBlock { Text = details.IsYou ? $"{details.Author} (you)" : details.Author, FontWeight = Typography.Strong, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var when = new TextBlock { Text = details.IsCommitted ? details.Relative : string.Empty, Foreground = Palette.TextSecondary, FontSize = Typography.SmallSize, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(Spacing.S, 0, 0, 0) };
        var header = new DockPanel
        {
            Children =
            {
                (_avatar = Avatar(details.Author)).Dock(Dock.Left),
                new StackPanel
                {
                    Margin = new Thickness(Spacing.S, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Spacing = 1,
                    Children =
                    {
                        new StackPanel { Orientation = Orientation.Horizontal, Children = { who, when } },
                        new TextBlock
                        {
                            Text = details.IsCommitted ? details.Exact + (details.Email is { Length: > 0 } email ? $" · {email}" : string.Empty) : "Not committed yet",
                            Foreground = Palette.TextMuted,
                            FontSize = Typography.CaptionSize,
                            TextTrimming = TextTrimming.CharacterEllipsis,
                        },
                    },
                },
            },
        };
        _content.Children.Add(header);

        // The message: its subject line stands out; the body follows as written.
        var lines = details.Message.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var subject = lines[0].Trim();
        var body = string.Join('\n', lines.Skip(1)).Trim('\n', ' ');
        _content.Children.Add(new SelectableTextBlock { Text = subject, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold, Foreground = Palette.TextPrimary });
        if (body.Length > 0)
        {
            _content.Children.Add(new SelectableTextBlock { Text = body, TextWrapping = TextWrapping.Wrap, Foreground = Palette.TextSecondary, FontSize = Typography.SmallSize, LineHeight = 18 });
        }

        if (details.IsCommitted)
        {
            var hash = new Border
            {
                Background = Palette.Hover,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new SelectableTextBlock { Text = details.ShortHash, FontFamily = Typography.Code, FontSize = Typography.CaptionSize, Foreground = Palette.TextSecondary },
            };
            ToolTip.SetTip(hash, details.Hash);
            var footer = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = Spacing.XS,
                Margin = new Thickness(0, Spacing.XS, 0, 0),
                Children =
                {
                    new Icon(Icons.Commit, 14) { Foreground = Palette.TextMuted, VerticalAlignment = VerticalAlignment.Center },
                    hash,
                    Action(Icons.Copy, "Copy Commit Hash", () => copyHash(details.Hash)),
                    Action(Icons.Branch, "Show in Graph", () => showInGraph(details.Hash)),
                },
            };
            _content.Children.Add(new Border { Height = 1, Background = Palette.Border, Margin = new Thickness(0, Spacing.XS, 0, 0) });
            _content.Children.Add(footer);
        }
    }

    private static FlatButton Action(Geometry icon, string name, Action act)
    {
        var button = new FlatButton(icon, name, iconSize: 14);
        button.Click += (_, _) => act();
        return button;
    }

    /// <summary>A round badge with the author's initials, in a color of its own (the same author, the same color).</summary>
    private static Border Avatar(string author)
    {
        var initials = string.Concat(author.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(w => char.ToUpperInvariant(w[0])));
        Color[] colors = [Color.Parse("#3B82F6"), Color.Parse("#8B5CF6"), Color.Parse("#10B981"), Color.Parse("#F59E0B"), Color.Parse("#EF4444"), Color.Parse("#06B6D4"), Color.Parse("#EC4899")];
        var hash = author.Aggregate(17, (h, c) => unchecked(h * 31 + c));
        return new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(15),
            ClipToBounds = true, // a picture is cut to the circle too
            Background = new SolidColorBrush(colors[(int)((uint)hash % (uint)colors.Length)]),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = initials.Length > 0 ? initials : "?",
                Foreground = Brushes.White,
                FontWeight = FontWeight.SemiBold,
                FontSize = Typography.SmallSize,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
    }
}
