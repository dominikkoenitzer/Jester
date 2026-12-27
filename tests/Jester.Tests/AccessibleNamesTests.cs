using System.IO;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Xml.Linq;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// What a screen reader can say for controls that show no words of their own. The windows
/// need the app's resources, so their XAML is read as it stands in the source.
/// </summary>
public class AccessibleNamesTests
{
    private static readonly XNamespace Wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    [Theory]
    [InlineData("MainWindow.xaml")]
    [InlineData("FindPanel.xaml")]
    [InlineData("Theme.xaml")]
    public void EveryIconButtonHasAName(string file)
    {
        var buttons = Xaml(file).Descendants(Wpf + "Button")
            .Where(b => b.Attribute("Content")?.Value is { Length: 1 } c && c[0] is >= '\uE000' and <= '\uF8FF')
            .ToList();

        Assert.NotEmpty(buttons);
        foreach (var button in buttons)
            Assert.False(string.IsNullOrWhiteSpace(button.Attribute("AutomationProperties.Name")?.Value),
                $"{file}: the button with tooltip '{button.Attribute("ToolTip")?.Value}' has no name");
    }

    [Theory]
    [InlineData("FindInFilesWindow.xaml")]
    [InlineData("GoToWindow.xaml")]
    [InlineData("FontWindow.xaml")]
    public void EveryBoxAndListInADialogHasAName(string file)
    {
        var fields = Xaml(file).Descendants()
            .Where(e => e.Name == Wpf + "TextBox" || e.Name == Wpf + "ListBox")
            .ToList();

        Assert.NotEmpty(fields);
        foreach (var field in fields)
            Assert.True(field.Attribute("AutomationProperties.Name") is not null || field.Attribute("AutomationProperties.LabeledBy") is not null,
                $"{file}: {field.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value} has no name");
    }

    [Fact]
    public void AFindInFilesResultIsReadOutByItsLocationAndText() => StaThread.Run(() =>
    {
        var result = new FindResult { FilePath = @"C:\notes\todo.txt", Line = 3, Column = 1, Length = 4, Location = "todo.txt:3", Preview = "buy milk" };
        var item = new ListBoxItem { Content = result };

        string name = UIElementAutomationPeer.CreatePeerForElement(item).GetName();

        Assert.Equal("todo.txt:3 buy milk", name);
    });

    private static XDocument Xaml(string file)
    {
        string dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "Jester.sln")))
            dir = Path.GetDirectoryName(dir)!;
        return XDocument.Load(Path.Combine(dir, file));
    }
}
