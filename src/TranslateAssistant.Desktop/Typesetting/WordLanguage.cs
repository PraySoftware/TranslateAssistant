using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.VisualTree;
using ProEdit.Ribbon;
using ProEdit.Ribbon.Avalonia;
using ProEdit.Word.Avalonia;

namespace TranslateAssistant.Desktop.Typesetting;

internal static class WordLanguage
{
    private static readonly Dictionary<string, string[]> Words = Load();

    private static Dictionary<string, string[]> Load()
    {
        using var stream = AssetLoader.Open(new Uri("avares://TranslateAssistant.Desktop/Assets/Localization/word.json"));
        return new Dictionary<string, string[]>(JsonSerializer.Deserialize<Dictionary<string, string[]>>(stream)!, StringComparer.OrdinalIgnoreCase);
    }

    public static string Text(string key)
    {
        if (Ui.LanguageTag == "en") return key;
        if (!Words.TryGetValue(key, out var row))
        {
            if (key.EndsWith(':')) return Text(key[..^1]) + (Ui.LanguageTag == "ko" ? ":" : "：");
            if (key.EndsWith("...", StringComparison.Ordinal)) return Text(key[..^3]) + "…";
            return key;
        }
        return Ui.LanguageTag switch { "zh-CN" => row[0], "ja" => row[1], "ko" => row[2], _ => key };
    }

    private static string Caption(object? context, string label) => (context, label) switch
    {
        (IRibbonControl { Id: "layout-size" }, "Size") when Ui.LanguageTag != "en" => Text("Paper Size"),
        (IRibbonControl { Id: "view-outline" }, "Outline") when Ui.LanguageTag != "en" => Text("Outline View"),
        _ => Text(label)
    };

    static WordLanguage()
    {
        WordRibbonStyle.Install();
        // Only translate command labels, never the editable document or user-defined values.
        Control.LoadedEvent.AddClassHandler<TextBlock>((text, _) =>
        {
            if (Ui.LanguageTag == "en" || text.Text is not { Length: > 0 and < 100 } label) return;
            if (label is "Left:" or "Right:" && TopLevel.GetTopLevel(text) is ParagraphDialog)
            {
                text.Text = Text(label == "Left:" ? "Indent Left" : "Indent Right") + ":";
                return;
            }
            if (text.FindAncestorOfType<CollabStatusChip>() is not null)
            {
                text.PropertyChanged -= UpdateConnection;
                text.PropertyChanged += UpdateConnection;
                text.SetCurrentValue(TextBlock.TextProperty, Text(label));
                return;
            }
            if (text.DataContext is IRibbonControl or RibbonMenuItem or RibbonTab or RibbonGroup or RibbonGroupLauncher ||
                text.FindAncestorOfType<RibbonGroupContainer>() is { } group && group.Header as string == label ||
                (text.TemplatedParent is null && IsDialogLabel(text, TextBlock.TextProperty)))
                text.SetCurrentValue(TextBlock.TextProperty, Caption(text.DataContext, label));
        });
        Control.LoadedEvent.AddClassHandler<ComboBox>((combo, _) =>
        {
            // Preserve the option objects used by ProEdit, including their enum values.
            if (TopLevel.GetTopLevel(combo) is FontDialog && combo.Items.Count > 0 &&
                combo.Items[0]?.GetType().DeclaringType == typeof(FontDialog) && combo.ItemTemplate is null)
                combo.ItemTemplate = new FuncDataTemplate<object>((item, _) =>
                    new TextBlock { Text = item is null ? null : Text(item.ToString()!) });
        });
        Control.LoadedEvent.AddClassHandler<MenuItem>((menu, _) =>
        {
            if (menu.DataContext is not IRibbonMenuEntry || menu.Header is not string label) return;
            menu.SetCurrentValue(MenuItem.HeaderProperty, Text(label));
            ToolTip.SetTip(menu, Text(label));
        });
        Control.LoadedEvent.AddClassHandler<ContentControl>((control, _) =>
        {
            if (control is Button { DataContext: IRibbonControl action } button && Text(action.Label) != action.Label)
                ToolTip.SetTip(button, Caption(action, action.Label));
            if (control is Window window && window.Title is { } title && IsDialogLabel(control, Window.TitleProperty))
                window.Title = Text(title);
            if (control is Button or ComboBoxItem && control.Content is string content && IsDialogLabel(control, ContentControl.ContentProperty))
            {
                if (control is Button)
                {
                    if (content is "OK" or "Apply") control.Classes.Add("primary");
                    else if (content is "Cancel" or "Close") control.Classes.Add("secondary");
                }
                control.Content = Text(content);
            }
            if (control is TabItem { Header: string header } tab && IsDialogLabel(tab, TabItem.HeaderProperty))
                tab.Header = Text(header);
        });
    }

    private static void UpdateConnection(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == TextBlock.TextProperty && sender is TextBlock { Text: { } label } text && Text(label) != label)
            text.SetCurrentValue(TextBlock.TextProperty, Text(label));
    }

    private static bool IsDialogLabel(Control control, AvaloniaProperty property) =>
        TopLevel.GetTopLevel(control) is Window dialog &&
        dialog.GetType().Assembly == typeof(WordEditorControl).Assembly &&
        BindingOperations.GetBindingExpressionBase(control, property) is null;

    public static void Attach(WordEditorControl control)
    {
        var status = control.FindControl<TextBlock>("StatusPageText")!;
        void Page()
        {
            if (status.Text?.Split(' ') is ["Page", var page, "of", var total] && Ui.LanguageTag != "en")
                status.Text = string.Format(Text("Page {0} of {1}"), page, total);
        }
        status.PropertyChanged += (_, e) => { if (e.Property == TextBlock.TextProperty) Page(); };
        Page();
    }
}
