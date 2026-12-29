using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Xunit;

namespace Jester.Tests;

/// <summary>
/// The editing commands with the keyboard in the Find in Files results belong to the results. The window has
/// them too, for the text of the open tab, and must not get them from there.
/// </summary>
public class FindResultsKeysTests
{
    private static readonly RoutedUICommand[] Others =
    [
        ApplicationCommands.Cut, ApplicationCommands.Paste, ApplicationCommands.Undo, ApplicationCommands.Redo, ApplicationCommands.SelectAll,
    ];

    [Fact]
    public void DeleteTakesTheRowOutOfTheResultsAndNothingElse() => StaThread.Run(() =>
    {
        var results = new Results("one", "two", "three");
        results.List.SelectedIndex = 1;

        ApplicationCommands.Delete.Execute(null, results.List);
        Assert.Equal(["one", "three"], results.Rows.Select(r => r.Preview));
        Assert.Equal(1, results.List.SelectedIndex);

        // The last row has none after it, so the one before is next.
        ApplicationCommands.Delete.Execute(null, results.List);
        Assert.Equal(["one"], results.Rows.Select(r => r.Preview));
        Assert.Equal(0, results.List.SelectedIndex);

        ApplicationCommands.Delete.Execute(null, results.List);
        Assert.Empty(results.Rows);
        Assert.Equal(0, results.ReachedTheWindow);
    });

    [Fact]
    public void CopyTakesTheRowsText() => StaThread.Run(() =>
    {
        var results = new Results("one", "two");
        results.List.SelectedIndex = 1;

        ApplicationCommands.Copy.Execute(null, results.List);

        Assert.Equal("made-up.txt:2 two", results.Copied);
        Assert.Equal(2, results.Rows.Count);
        Assert.Equal(0, results.ReachedTheWindow);
    });

    [Fact]
    public void WithNoRowTheKeysDoNothing() => StaThread.Run(() =>
    {
        foreach (var command in new[] { ApplicationCommands.Copy, ApplicationCommands.Delete })
        {
            Assert.False(command.CanExecute(null, new Results().List));
            Assert.False(command.CanExecute(null, new Results("one").List));

            var searching = new Results();
            searching.List.ItemsSource = null;
            Assert.False(command.CanExecute(null, searching.List));
        }
    });

    [Fact]
    public void TheOtherEditingCommandsDoNothingThere() => StaThread.Run(() =>
    {
        foreach (var command in Others)
        {
            var results = new Results("one", "two");
            results.List.SelectedIndex = 1;

            Assert.False(command.CanExecute(null, results.List));
            command.Execute(null, results.List);

            Assert.Equal(2, results.Rows.Count);
            Assert.Null(results.Copied);
            Assert.Equal(0, results.ReachedTheWindow);
            Assert.False(command.CanExecute(null, new Results().List));
        }
    });

    // The results panel inside a stand-in for the window, whose own commands only count that they were reached.
    private sealed class Results
    {
        public Results(params string[] previews)
        {
            Rows = new(previews.Select((text, i) => new FindResult
            {
                FilePath = @"C:\made-up.txt",
                Line = i + 1,
                Location = $"made-up.txt:{i + 1}",
                Preview = text,
            }));
            List.ItemsSource = Rows;
            var panel = new Border { Child = List };
            var window = new Border { Child = panel };
            foreach (var command in Others.Concat([ApplicationCommands.Copy, ApplicationCommands.Delete]))
                window.CommandBindings.Add(new CommandBinding(command, (_, _) => ReachedTheWindow++));
            MainWindow.BindFindResults(panel, List, text => Copied = text);
        }

        public ObservableCollection<FindResult> Rows { get; }
        public ListBox List { get; } = new();
        public string? Copied { get; private set; }
        public int ReachedTheWindow { get; private set; }
    }
}
