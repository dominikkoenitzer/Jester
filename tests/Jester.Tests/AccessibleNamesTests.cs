using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Markup;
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
    public void EveryListInTheMainWindowHasAName()
    {
        var lists = Xaml("MainWindow.xaml").Descendants(Wpf + "ListBox").ToList();

        Assert.NotEmpty(lists);
        foreach (var list in lists)
            Assert.True(list.Attribute("AutomationProperties.Name") is not null || list.Attribute("AutomationProperties.LabeledBy") is not null,
                $"MainWindow.xaml: {list.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value} has no name");
    }

    [Fact]
    public void AFindInFilesResultIsReadOutByItsLocationAndText() => StaThread.Run(() =>
    {
        var result = new FindResult { FilePath = @"C:\notes\todo.txt", Line = 3, Column = 1, Length = 4, Location = "todo.txt:3", Preview = "buy milk" };
        var item = new ListBoxItem { Content = result };

        string name = UIElementAutomationPeer.CreatePeerForElement(item).GetName();

        Assert.Equal("todo.txt:3 buy milk", name);
    });

    [Fact]
    public void AScreenReaderFindsTheTextOfTheOpenTab() => StaThread.Run(() =>
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var style = Xaml("Theme.xaml").Descendants(Wpf + "Style").Single(s => s.Attribute(x + "Key")?.Value == "JesterTabControl");
        style.Attribute(x + "Key")!.Remove();
        var tabs = new TabControl { Style = (Style)XamlReader.Parse(style.ToString()) };
        foreach (string text in new[] { "first tab", "second tab\nof two lines" })
        {
            var view = new EditorView();
            view.Editor.Text = text;
            tabs.Items.Add(new TabItem { Header = "made up", Content = view });
        }
        var host = new Border { Child = tabs };

        foreach (int open in new[] { 1, 0 })
        {
            tabs.SelectedIndex = open;
            host.Measure(new Size(400, 300));
            host.Arrange(new Rect(0, 0, 400, 300));
            host.UpdateLayout();
            var area = ((EditorView)((TabItem)tabs.Items[open]).Content).Editor.TextArea;

            var fields = Below(UIElementAutomationPeer.CreatePeerForElement(tabs))
                .Where(p => p.GetPattern(PatternInterface.Text) is not null)
                .ToList();

            var field = Assert.IsAssignableFrom<UIElementAutomationPeer>(Assert.Single(fields));
            Assert.Same(area, field.Owner);
            Assert.Equal(AutomationControlType.Document, field.GetAutomationControlType());
            Assert.Equal("Text", field.GetName());
            Assert.Equal(area.Document.Text, ((ITextProvider)field.GetPattern(PatternInterface.Text)).DocumentRange.GetText(-1));
        }
    });

    private static IEnumerable<AutomationPeer> Below(AutomationPeer peer)
    {
        peer.ResetChildrenCache();
        return (peer.GetChildren() ?? []).SelectMany(child => Below(child).Prepend(child));
    }

    private static XDocument Xaml(string file)
    {
        string dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "Jester.sln")))
            dir = Path.GetDirectoryName(dir)!;
        return XDocument.Load(Path.Combine(dir, file));
    }
}
