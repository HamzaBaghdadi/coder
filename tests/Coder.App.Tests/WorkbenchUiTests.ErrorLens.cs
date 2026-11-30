using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Coder.App.Editor;
using Coder.Core.Lsp;
using Coder.Core.Text;
using Coder.Presentation.Editors;

namespace Coder.App.Tests;

public sealed partial class WorkbenchUiTests
{
    /// <summary>
    /// Error Lens is built in: each line's most severe problem shows at its end with "+N" for the rest, hints are
    /// left out, the message follows the line when lines are added above it, and the setting turns it off.
    /// </summary>
    [AvaloniaFact]
    public async Task Error_lens_shows_each_lines_worst_problem_and_can_be_turned_off()
    {
        var folder = Directory.CreateTempSubdirectory("coder-error-lens-");
        try
        {
            var file = Path.Combine(folder.FullName, "app.ts");
            await File.WriteAllTextAsync(file, "let a = 1;\nlet total = price * qty;\nlet unused = 2;\n");
            var (window, workbench) = CreateWindow();
            window.Show();
            await workbench.OpenFileAsync(file);
            Dispatcher.UIThread.RunJobs();
            var tab = Assert.IsType<EditorTabViewModel>(workbench.Editors.ActiveEditor);
            var view = window.GetVisualDescendants().OfType<EditorView>().Single();
            Assert.True(workbench.IsErrorLensEnabled); // on by default

            tab.SetDiagnostics(
            [
                Problem(1, DiagnosticSeverity.Warning, "'price' is declared but never read."),
                Problem(1, DiagnosticSeverity.Error, "Cannot find name 'qty'.\nDid you mean 'quantity'?"),
                Problem(2, DiagnosticSeverity.Hint, "'unused' is declared but its value is never read."),
            ]);
            Dispatcher.UIThread.RunJobs();
            Assert.Null(view.ShownDecoration(0));
            Assert.Equal(new LineDecoration(1, "Cannot find name 'qty'.  +1", DecorationKind.Error), view.ShownDecoration(1));
            Assert.Null(view.ShownDecoration(2)); // hints only fade code
            Save(window, "error-lens");

            tab.Editor.SetCaret(0);
            tab.Editor.TypeText("// header\n");
            Dispatcher.UIThread.RunJobs();
            Assert.Null(view.ShownDecoration(1));
            Assert.Equal(DecorationKind.Error, view.ShownDecoration(2)?.Kind); // moved down with its line

            workbench.IsErrorLensEnabled = false;
            Dispatcher.UIThread.RunJobs();
            Assert.Null(view.ShownDecoration(2));
            Assert.False(workbench.CurrentSettings().ErrorLens);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static Diagnostic Problem(int line, DiagnosticSeverity severity, string message) =>
        new(new TextRange(new TextPosition(line, 4), new TextPosition(line, 9)), severity, message, "test", null);
}
