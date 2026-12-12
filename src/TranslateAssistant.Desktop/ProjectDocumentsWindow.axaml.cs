using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Interactivity;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

internal enum DocumentAction { Cancel, New, Embed, Rename, Delete, Open, Export, Pdf, Epub, Print }
internal record DocumentChoice(DocumentAction Action, ProjectDocument? Item);

public sealed partial class ProjectDocumentsWindow : Window
{
    public ProjectDocumentsWindow() : this([], null) { }

    internal ProjectDocumentsWindow(IEnumerable<ProjectDocument> items, Guid? current)
    {
        InitializeComponent();
        var docs = items.OrderBy(x => x.Name).ToArray();
        EmptyList.IsVisible = docs.Length == 0;
        ItemsList.ItemsSource = docs.Select(doc => doc.Name + ".docx" +
            (doc.Id == current ? "   ·   " + Ui.Text("当前文档") : "")).ToArray();
        ItemsList.SelectionChanged += (_, _) => Refresh();
        ItemsList.SelectedIndex = docs.Length == 0 ? -1 : Math.Max(0, Array.FindIndex(docs, d => d.Id == current));
        Refresh();
        void Refresh()
        {
            Selected = docs.ElementAtOrDefault(ItemsList.SelectedIndex);
            PublishActions.IsEnabled = RenameAction.IsEnabled = RemoveAction.IsEnabled = ExportAction.IsEnabled = OpenAction.IsEnabled = Selected != null;
            FileInfo.Text = Selected is null ? "" : $"{Selected.Name}.docx    ·    {Selected.Content.Length / 1024d:N1} KB";
        }
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
            if (e.Key == Key.Enter && ItemsList.IsKeyboardFocusWithin && Selected != null)
                Close(new DocumentChoice(DocumentAction.Open, Selected));
        };
    }

    private ProjectDocument? Selected { get; set; }
    private void OpenSelected(object? sender, TappedEventArgs e)
    {
        if (Selected != null && e.Source is Avalonia.Visual visual &&
            (visual is ListBoxItem || visual.FindAncestorOfType<ListBoxItem>() != null))
            Close(new DocumentChoice(DocumentAction.Open, Selected));
    }
    private void Choose(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag }) Close(new DocumentChoice(Enum.Parse<DocumentAction>(tag), Selected));
    }
}
