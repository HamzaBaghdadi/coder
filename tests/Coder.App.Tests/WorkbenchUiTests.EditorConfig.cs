using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Coder.Presentation.Editors;

namespace Coder.App.Tests;

public sealed partial class WorkbenchUiTests
{
    /// <summary>
    /// The project's style wins over the user's settings: .editorconfig sets indentation, line endings and the
    /// save clean-ups; a new file without .editorconfig rules follows the project's Prettier settings; and an
    /// edited .editorconfig applies to open files as soon as it is saved.
    /// </summary>
    [AvaloniaFact]
    public async Task Files_follow_editorconfig_and_the_projects_style()
    {
        var folder = Directory.CreateTempSubdirectory("coder-editorconfig-ui-").FullName;
        try
        {
            var config = Path.Combine(folder, ".editorconfig");
            await File.WriteAllTextAsync(config, "root = true\n\n[*.cs]\nindent_style = tab\ntab_width = 8\nend_of_line = crlf\ntrim_trailing_whitespace = true\ninsert_final_newline = true\n");
            await File.WriteAllTextAsync(Path.Combine(folder, ".prettierrc"), "{ \"tabWidth\": 2 }");
            var code = Path.Combine(folder, "Program.cs");
            await File.WriteAllTextAsync(code, "class A\n{\n    int x;   \n}"); // spaces inside, but .editorconfig says tabs
            var script = Path.Combine(folder, "new.ts");
            await File.WriteAllTextAsync(script, string.Empty);

            var (window, workbench) = CreateWindow();
            window.Show();
            workbench.OpenFolder(folder);

            await workbench.OpenFileAsync(code);
            var tab = Assert.IsType<EditorTabViewModel>(workbench.Editors.ActiveEditor);
            Assert.False(tab.Editor.Options.InsertSpaces);
            Assert.Equal(8, tab.Editor.Options.TabSize);
            Assert.False(workbench.CurrentSettings().TrimTrailingWhitespace); // the user's settings say otherwise
            await workbench.Editors.SaveAsync(tab);
            Assert.Equal("class A\r\n{\r\n    int x;\r\n}\r\n", await File.ReadAllTextAsync(code)); // trimmed, final newline, CRLF

            await workbench.OpenFileAsync(script);
            var empty = Assert.IsType<EditorTabViewModel>(workbench.Editors.ActiveEditor);
            Assert.True(empty.Editor.Options.InsertSpaces);
            Assert.Equal(2, empty.Editor.Options.TabSize); // from .prettierrc: the file has nothing to detect

            // Editing .editorconfig in the editor: open files follow it when it is saved.
            await workbench.OpenFileAsync(config);
            var configTab = Assert.IsType<EditorTabViewModel>(workbench.Editors.ActiveEditor);
            configTab.Editor.ReplaceText("root = true\n\n[*]\nindent_style = space\nindent_size = 3\n");
            await workbench.Editors.SaveAsync(configTab);
            Dispatcher.UIThread.RunJobs();
            Assert.True(tab.Editor.Options.InsertSpaces);
            Assert.Equal(3, tab.Editor.Options.TabSize);
            Assert.Equal(3, empty.Editor.Options.TabSize);
            window.Close();
        }
        finally
        {
            DeleteFolder(folder);
        }
    }
}
