namespace uNote.Extensibility;

/// <summary>
/// An extension of uNote. uNote makes one object of every public class with this interface that it
/// finds in an extension assembly (the class needs a public constructor without parameters), and calls
/// <see cref="Initialize"/> on it once.
/// </summary>
public interface IExtension
{
    /// <summary>Called once after the extension is loaded. Commands are added here.</summary>
    void Initialize(IExtensionHost host);

    /// <summary>
    /// The files that the commands of the extension are for, by the extension of their name: "*" for every
    /// file, "txt" for files named "*.txt", or several such as "txt;md". While another file is edited, or
    /// a text that has no file yet, the menu of the extension is disabled and its keys do nothing.
    /// An extension that does not say is for every file.
    /// </summary>
    string FileExtensions => "*";
}

/// <summary>What uNote offers to an extension.</summary>
public interface IExtensionHost
{
    /// <summary>
    /// Adds a command. It is listed in the "확장" menu and runs on the editor of the selected tab,
    /// from the menu or by its keys.
    /// </summary>
    /// <param name="name">The name shown in the menu.</param>
    /// <param name="keys">
    /// The keys that run the command, or an empty text for a command without keys. Either one key with
    /// its modifiers, such as "Ctrl+Alt+P" or "F9", or two keys pressed one after the other, such as
    /// "Ctrl+M, 3". The first key needs Ctrl or Alt, unless it is a function key. A second key written
    /// without modifiers also runs the command while Ctrl is still held down.
    /// </param>
    /// <param name="execute">Called on the UI thread with the editor of the selected tab.</param>
    /// <exception cref="ArgumentException">The keys cannot be understood.</exception>
    void AddCommand(string name, string keys, Action<IEditor> execute);

    /// <summary>Shows a text in the status bar of the window that a command of the extension last ran in.</summary>
    void ShowMessage(string text);

    /// <summary>Opens the file in a tab of that window, or selects the tab that already shows it.</summary>
    void OpenFile(string path);
}

/// <summary>The text editor of a tab. Positions count characters, with every line break as one character.</summary>
public interface IEditor
{
    /// <summary>The full path of the file, or null for a tab that was not saved yet.</summary>
    string? FilePath { get; }

    /// <summary>The whole text, with "\n" between lines. Setting it is one change that can be undone.</summary>
    string Text { get; set; }

    /// <summary>
    /// The selected text, with "\n" between lines; empty if nothing is selected. Setting it replaces the
    /// selection, or inserts the text at the caret if nothing is selected, and leaves the caret after it.
    /// </summary>
    string SelectedText { get; set; }

    /// <summary>Where the selection starts, which is the place of the caret if nothing is selected.</summary>
    int SelectionStart { get; }

    /// <summary>The number of selected characters.</summary>
    int SelectionLength { get; }

    /// <summary>Selects a part of the text. A length of 0 only moves the caret.</summary>
    void Select(int start, int length);

    /// <summary>
    /// Saves the text to its file, as "저장" of the menu does: a tab that has no file yet asks for one.
    /// Returns false if the text was not saved, because the user cancelled or the file could not be written.
    /// </summary>
    bool Save();
}
