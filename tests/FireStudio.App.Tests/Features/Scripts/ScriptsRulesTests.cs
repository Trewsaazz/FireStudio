using System.IO;
using FireStudio.App.Tests.Theming;

namespace FireStudio.App.Tests.Features.Scripts;

public sealed class ScriptsRulesTests
{
    [Fact]
    public void Engine_DoesNotUseWpf()
    {
        var scriptsDirectory = Path.Combine(ThemeRulesTests.FindRepositoryRoot(), "src", "FireStudio.App", "Features", "Scripts");
        var files = Directory.GetFiles(scriptsDirectory, "*.cs", SearchOption.AllDirectories);
        Assert.NotEmpty(files);

        var violations =
            from file in files
            from line in File.ReadLines(file).Select((text, index) => (text, number: index + 1))
            where line.text.Contains("System.Windows", StringComparison.Ordinal)
                || line.text.Contains("FireStudio.App.Theming", StringComparison.Ordinal)
            select $"{Path.GetFileName(file)}({line.number}): {line.text.Trim()}";

        var list = violations.ToList();
        Assert.True(list.Count == 0, "Features/Scripts must stay UI-free:" + Environment.NewLine + string.Join(Environment.NewLine, list));
    }
}
