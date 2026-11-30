using Coder.Core.Formatting;

namespace Coder.Core.Tests;

public sealed class PrettierFormatterTests
{
    [Fact]
    public void Uses_the_projects_own_prettier_from_the_nearest_node_modules()
    {
        var root = Directory.CreateTempSubdirectory("coder-prettier-").FullName;
        try
        {
            var package = Path.Combine(root, "node_modules", "prettier");
            Directory.CreateDirectory(Path.Combine(package, "bin"));
            File.WriteAllText(Path.Combine(package, "package.json"), "{ \"name\": \"prettier\", \"bin\": { \"prettier\": \"./bin/prettier.cjs\" } }");
            File.WriteAllText(Path.Combine(package, "bin", "prettier.cjs"), "");
            var file = Path.Combine(root, "apps", "web", "src", "app.component.html");

            Assert.Equal(Path.Combine(package, "bin", "prettier.cjs"), PrettierFormatter.ProjectPrettier(file));
            // A file outside the project never gets this project's Prettier.
            Assert.False(PrettierFormatter.ProjectPrettier(Path.Combine(Path.GetTempPath(), "elsewhere", "x.html"))?.StartsWith(root, StringComparison.OrdinalIgnoreCase) == true);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Errors_read_as_one_clean_line()
    {
        const string path = @"D:\Projects\VEMS\apps\vmes\src\app\app.component.html";
        var error = "\u001b[31m[error]\u001b[39m D:/Projects/VEMS/apps/vmes/src/app/app.component.html: SyntaxError: Unexpected closing tag \"div\". (12:3)\n[error]   10 | <p>\n";

        Assert.Equal("SyntaxError: Unexpected closing tag \"div\". (12:3)", PrettierFormatter.Describe(error, path));
    }
}
