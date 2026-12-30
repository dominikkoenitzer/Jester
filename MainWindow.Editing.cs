using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Input;
using ICSharpCode.AvalonEdit.Document;

namespace Jester;

/// <summary>Text-entry behaviour: auto-indent, ctrl-wheel zoom, drag and drop.</summary>
public partial class MainWindow
{
    // ------------------------------------------------------------- Edit extras

    private void InsertDateTime()
    {
        if (ActiveEditor is not { } ed)
            return;

        string stamp = DateTimeStamp(DateTime.Now, CultureInfo.CurrentCulture);
        int caret = ed.SelectionStart;
        ed.SelectedText = stamp;
        ed.Select(caret + stamp.Length, 0);
        ed.TextArea.Caret.BringCaretToView();
        ed.Focus();
    }

    /// <summary>The short time, a space, then the short date, in the user's own formats.</summary>
    internal static string DateTimeStamp(DateTime when, CultureInfo culture)
    {
        var format = culture.DateTimeFormat;
        return when.ToString(format.ShortTimePattern + " " + format.ShortDatePattern, culture);
    }

    private void Editor_PreviewKeyDown(DocumentTab tab, KeyEventArgs e)
    {
        // Enter is handled even without auto-indent: the editor would take the ending of the
        // caret's line, not the file's, and indent whatever the setting. Shift+Enter is a
        // line break too, but has never auto-indented.
        if (e.Key != Key.Return)
            return;
        var modifiers = Keyboard.Modifiers;
        if ((modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0)
            return;

        var ed = tab.Editor;
        var lines = tab.View.Lines;
        int start = ed.SelectionStart;
        bool indent = _autoIndent && modifiers == ModifierKeys.None;
        // Only the current line up to the caret decides the indent.
        int lineStart = lines.StartOf(lines.LineAt(start));
        string before = indent ? tab.View.Read(lineStart, start - lineStart) : "";
        string lineBreak = LineBreakAt(lines.LineEnding, before, before.Length, indent);

        ed.Select(PutLineBreak(ed.Document, start, ed.SelectionLength, lineBreak), 0);
        ed.TextArea.Caret.BringCaretToView();
        e.Handled = true;
    }

    /// <summary>Puts Enter's break in place of the selection, before lone CRs just ahead so an LF cannot make a CRLF of one; returns the caret.</summary>
    internal static int PutLineBreak(TextDocument document, int start, int length, string lineBreak)
    {
        int at = start, end = start + length;
        if (lineBreak.StartsWith('\n') && (end == document.TextLength || document.GetCharAt(end) != '\n'))
            while (at > 0 && document.GetCharAt(at - 1) == '\r')
                at--;
        document.Replace(at, end - at, lineBreak + new string('\r', start - at));
        return start + lineBreak.Length;
    }

    /// <summary>What Enter inserts: the document's own line ending, the one the status bar
    /// shows, and with <paramref name="indent"/> the current line's leading whitespace.</summary>
    internal static string LineBreakAt(string text, int caret, bool indent) =>
        LineBreakAt(DetectLineEnding(text), text, caret, indent);

    /// <summary>The same, with the document's line ending already known.</summary>
    internal static string LineBreakAt(string ending, string text, int caret, bool indent)
    {
        var result = new StringBuilder(ending switch
        {
            "LF" => "\n",
            "CR" => "\r",
            _ => "\r\n",
        });

        if (indent)
        {
            int lineStart = caret == 0 ? 0 : text.LastIndexOfAny(['\n', '\r'], caret - 1) + 1;
            for (int i = lineStart; i < caret && (text[i] == ' ' || text[i] == '\t'); i++)
                result.Append(text[i]);
        }
        return result.ToString();
    }

    private void Editor_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            int steps = WheelZoom.Steps(ref _wheelCarry, e.Delta);
            if (steps != 0)
                StepZoom(steps * 0.1);
            e.Handled = true;
        }
    }

    // What the wheel turned since its last zoom step.
    private int _wheelCarry;

    // ------------------------------------------------------ Drag & drop support

    private void Editor_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void Editor_PreviewDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            return;

        e.Handled = true;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
            foreach (string file in files)
                OpenFile(file);
    }
}

/// <summary>How far a turn of the wheel with Ctrl zooms, without a window.</summary>
internal static class WheelZoom
{
    /// <summary>The zoom steps for one wheel event of <paramref name="delta"/>; <paramref name="carry"/> keeps what the wheel turned since.</summary>
    internal static int Steps(ref int carry, int delta)
    {
        // A turn the other way starts afresh, so what was left of the last one does not hold it back.
        if ((carry > 0 && delta < 0) || (carry < 0 && delta > 0))
            carry = 0;
        carry += delta;
        // One notch of a mouse wheel is 120; a touchpad sends many smaller parts of it.
        int steps = carry / Mouse.MouseWheelDeltaForOneLine;
        carry -= steps * Mouse.MouseWheelDeltaForOneLine;
        return steps;
    }
}
