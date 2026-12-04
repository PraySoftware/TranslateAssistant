using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private static readonly (Key Key, PageTool Tool, string Label)[] ToolShortcuts =
    [
        (Key.V, PageTool.Browse, "浏览"),
        (Key.R, PageTool.Select, "框选 OCR"),
        (Key.D, PageTool.Lookup, "框选查词"),
        (Key.T, PageTool.Text, "文本批注"),
        (Key.P, PageTool.Ink, "画笔")
    ];

    private static string ShortcutModifier => OperatingSystem.IsMacOS() ? "⌘" : "Ctrl+";
    private static string SaveAsShortcut => OperatingSystem.IsMacOS() ? "⌘⇧S" : "Ctrl+Shift+S";
    private static ShortcutHint OpenShortcut => new(ShortcutModifier + "O", "打开文件");
    private static ShortcutHint SaveShortcut => new(ShortcutModifier + "S", "保存工程");
    private static ShortcutHint SettingsShortcut => new(ShortcutModifier + ",", "设置");
    private static ShortcutHint ConfirmShortcut(string label) => new(ShortcutModifier + "Enter", label);
    private static bool HasCommandModifier(KeyModifiers modifiers) =>
        (modifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0 && (modifiers & KeyModifiers.Alt) == 0;

    private ShortcutHint[] visibleShortcuts = [];
    private bool shortcutRefreshQueued;

    private void QueueShortcutHints()
    {
        if (shortcutRefreshQueued)
            return;
        shortcutRefreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            shortcutRefreshQueued = false;
            RefreshShortcutHints();
        }, DispatcherPriority.Input);
    }

    private void RefreshShortcutHints()
    {
        ShortcutHint[] next = [.. CurrentShortcutHints()];
        ShortcutHelpButton.IsEnabled = !busyWithFile && !closing;
        if (next.SequenceEqual(visibleShortcuts))
            return;

        visibleShortcuts = next;
        ShortcutHints.IsVisible = next.Length != 0;
        ShortcutHints.Children.Clear();
        foreach (ShortcutHint hint in next)
            ShortcutHints.Children.Add(MakeShortcutHint(hint));
    }

    private IEnumerable<ShortcutHint> CurrentShortcutHints()
    {
        if (busyWithFile || closing)
            return [];
        if (session is null)
            return [OpenShortcut, SettingsShortcut];

        if (DictionaryPanel.IsVisible)
        {
            var close = new ShortcutHint("Esc", "关闭词典");
            if (DictionaryQuery.IsKeyboardFocusWithin)
                return [new("Enter", "查找"), close];
            return [close];
        }

        if (PageNumber.IsKeyboardFocusWithin)
            return [new("Enter", "跳到页码")];

        if (IsEditingTag)
            return [new("Enter", "添加标签"), SaveShortcut];

        if (IsEditingSentence)
        {
            var lineBreak = new ShortcutHint("Enter", "换行");
            if (FocusedConfirmation is { IsEnabled: true } button)
                return [ConfirmShortcut(button.Content?.ToString() ?? "确认修改"), lineBreak];
            return [lineBreak, SaveShortcut];
        }

        ShortcutHint[] navigation = (PreviousButton.IsEnabled, NextButton.IsEnabled) switch
        {
            (true, true) => [new("PgUp / PgDn", "翻页")],
            (true, false) => [new("PgUp", "上一页")],
            (false, true) => [new("PgDn", "下一页")],
            _ => []
        };

        if (runningOcr is not null)
            return [new("Esc", "停止识别"), .. navigation];
        if (PageCanvas.OcrSelections.Count > 0)
            return [new("Enter", "识别选区"), new(ShortcutModifier + "Z", "撤回一框"), new("Esc", "清除选区")];
        if (session.CanUndoRegionOcr(CurrentPage))
            return [new(ShortcutModifier + "Z", "撤销框选 OCR"), .. navigation];
        if (PageCanvas.Tool != PageTool.Browse)
            return [new("Esc", "返回浏览"), .. navigation];

        return session.IsDirty
            ? [SaveShortcut, new("D", "框选查词"), .. navigation]
            : [new("R", "框选 OCR"), new("D", "框选查词"), .. navigation];
    }

    private static Control MakeShortcutHint(ShortcutHint hint)
    {
        var item = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        item.Children.Add(MakeKeycap(hint.Keys));
        item.Children.Add(new TextBlock { Text = hint.Action, Classes = { "shortcutLabel" }, VerticalAlignment = VerticalAlignment.Center });
        AutomationProperties.SetName(item, $"{hint.Keys} {hint.Action}");
        return item;
    }

    private static Border MakeKeycap(string keys) => new()
    {
        Classes = { "shortcutKeycap" },
        Child = new TextBlock { Text = keys, Classes = { "shortcutKey" } }
    };

    private async void ShortcutHelpClicked(object? sender, RoutedEventArgs e) => await ShowShortcutHelp();

    private async Task ShowShortcutHelp()
    {
        if (busyWithFile || closing)
            return;

        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(ShortcutSection("文件与阅读",
        [
            OpenShortcut, SaveShortcut, new(SaveAsShortcut, "另存为"), SettingsShortcut,
            new("PgUp / PgDn", "上一页 / 下一页"), new("Enter", "输入页码后跳转"),
            new(ShortcutModifier.TrimEnd('+') + " + 滚轮", "缩放")
        ]));
        content.Children.Add(ShortcutSection("页面工具", ToolShortcuts.Select(tool => new ShortcutHint(tool.Key.ToString(), tool.Label))));
        content.Children.Add(ShortcutSection("编辑与关闭",
        [
            ConfirmShortcut("确认正在编辑的原文或译文"),
            new("Enter", "识别已划定的选区，或在词典输入框查找"),
            new(ShortcutModifier + "Z", "撤回一框或撤销本页上一次框选 OCR"),
            new("Esc", "清除选区、关闭词典、停止识别或返回浏览")
        ]));
        var done = new Button { Content = "完成", Classes = { "primary" }, IsDefault = true };
        Window dialog = MakeDialog("快捷键", content, done);
        dialog.Width = 472;
        done.Click += (_, _) => dialog.Close();
        await dialog.ShowDialog(this);
    }

    private static StackPanel ShortcutSection(string title, IEnumerable<ShortcutHint> items)
    {
        var section = new StackPanel { Spacing = 5 };
        section.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, FontSize = 13 });
        foreach (ShortcutHint item in items)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("116,*"), ColumnSpacing = 10 };
            var key = MakeKeycap(item.Keys);
            key.HorizontalAlignment = HorizontalAlignment.Left;
            var label = new TextBlock { Text = item.Action, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(label, 1);
            row.Children.Add(key);
            row.Children.Add(label);
            section.Children.Add(row);
        }
        return section;
    }

    private Button? FocusedConfirmation => sentenceInput?.IsKeyboardFocusWithin == true ? sentenceConfirmButton :
        translationInput?.IsKeyboardFocusWithin == true ? translationConfirmButton : null;

    private void ConfirmSentenceShortcut(object? sender, KeyEventArgs e)
    {
        if (!ReaderWorkspace.IsVisible || busyWithFile || closing || e.Key != Key.Enter || !HasCommandModifier(e.KeyModifiers) ||
            FocusedConfirmation is not { } button)
            return;
        e.Handled = true;
        if (button.IsEnabled)
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private readonly record struct ShortcutHint(string Keys, string Action);
}
