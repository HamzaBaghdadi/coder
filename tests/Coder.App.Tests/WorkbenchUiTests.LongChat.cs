using Avalonia.Controls;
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
}
