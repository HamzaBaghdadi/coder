using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Coder.Core.Ai;
using Coder.Presentation.Agent;

namespace Coder.App.Tests;

public sealed partial class WorkbenchUiTests
{
    /// <summary>
    /// A long chat builds only the messages in view (it used to build every one: seconds to show, hundreds of
    /// MB to keep), shows the newest at the bottom, and keeps following a reply as it streams in.
    /// </summary>
    [AvaloniaFact]
    public void A_long_chat_builds_only_the_messages_in_view_and_opens_at_the_newest()
    {
        var (window, workbench) = CreateWindow();
        window.Show();
        var agent = workbench.EnableAgent(new AgentServices(new HttpClient(), new MemoryApiKeyStore(), new ShellCommandRunner()));
        workbench.ShowAgent();
        for (var i = 0; i < 600; i++)
        {
            agent.Items.Add(new UserMessageItem($"Question {i}", []));
            var reply = new AssistantMessageItem();
            reply.AppendText($"Answer {i}: some text with `code`.\n\n```ts\nconst value{i} = {i};\n```\n");
            reply.Complete();
            agent.Items.Add(reply);
        }

        Dispatcher.UIThread.RunJobs();
        var list = window.GetVisualDescendants().OfType<ItemsControl>().Single(c => ReferenceEquals(c.ItemsSource, agent.Items));
        Assert.InRange(list.GetRealizedContainers().Count(), 1, 80); // of 1,200
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains("Question 599", StringComparison.Ordinal) == true);
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Question 0");

        var streaming = new AssistantMessageItem { IsStreaming = true };
        agent.Items.Add(streaming);
        for (var i = 0; i < 30; i++)
        {
            streaming.AppendText($"Line {i} of a reply that keeps coming.\n\n");
            Dispatcher.UIThread.RunJobs();
        }

        var scroller = list.FindAncestorOfType<ScrollViewer>()!;
        Assert.True(scroller.Offset.Y >= scroller.Extent.Height - scroller.Viewport.Height - 2, "still following the reply at the bottom");
        Assert.NotNull(list.ContainerFromItem(streaming)); // the reply is in view
    }

    /// <summary>
    /// While a reply streams in, the user can scroll up to read: the chat stays where they put it instead of
    /// snapping back to the bottom, and follows the reply again once they scroll back down to it.
    /// </summary>
    [AvaloniaFact]
    public void Scrolling_up_while_a_reply_streams_stays_put_until_back_at_the_bottom()
    {
        var (window, workbench) = CreateWindow();
        window.Show();
        var agent = workbench.EnableAgent(new AgentServices(new HttpClient(), new MemoryApiKeyStore(), new ShellCommandRunner()));
        workbench.ShowAgent();
        for (var i = 0; i < 40; i++)
        {
            agent.Items.Add(new UserMessageItem($"Question {i}", []));
            var answer = new AssistantMessageItem();
            answer.AppendText($"Answer {i}: a few words of text.");
            answer.Complete();
            agent.Items.Add(answer);
        }

        var reply = new AssistantMessageItem { IsStreaming = true };
        agent.Items.Add(reply);
        Dispatcher.UIThread.RunJobs();
        var list = window.GetVisualDescendants().OfType<ItemsControl>().Single(c => ReferenceEquals(c.ItemsSource, agent.Items));
        var scroller = list.FindAncestorOfType<ScrollViewer>()!;
        bool AtBottom() => scroller.Offset.Y >= scroller.Extent.Height - scroller.Viewport.Height - 2;
        void Stream(int lines)
        {
            for (var i = 0; i < lines; i++)
            {
                reply.AppendText($"Streaming line {i}.\n\n");
                Dispatcher.UIThread.RunJobs();
            }
        }

        Stream(5);
        Assert.True(AtBottom()); // following the reply

        var over = scroller.TranslatePoint(new Point(scroller.Bounds.Width / 2, scroller.Bounds.Height / 2), window)!.Value;
        window.MouseWheel(over, new Vector(0, 3)); // up, to read something above
        Dispatcher.UIThread.RunJobs();
        var reading = scroller.Offset.Y;
        Assert.False(AtBottom());
        Stream(10);
        Assert.Equal(reading, scroller.Offset.Y, 1); // stays where the user put it while the reply grows

        for (var i = 0; i < 200 && !AtBottom(); i++)
        {
            window.MouseWheel(over, new Vector(0, -3)); // back down to the reply
            Dispatcher.UIThread.RunJobs();
        }

        Stream(5);
        Assert.True(AtBottom()); // and follows it again
    }
}
