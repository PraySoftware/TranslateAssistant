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
    private static string ShortcutModifier => OperatingSystem.IsMacOS() ? "⌘" : "Ctrl+";
    private static bool HasCommandModifier(KeyModifiers modifiers) =>
        (modifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0 && (modifiers & KeyModifiers.Alt) == 0;

    private ReaderChord Chord(ShortcutAction action) => ReaderShortcuts.Get(action, settings.Shortcuts);
    private ShortcutHint Hint(ShortcutAction action, string? label = null) =>
        new(Chord(action).Label, label ?? ReaderShortcuts.Actions.First(item => item.Id == action).Label);
    private ShortcutHint OpenShortcut => Hint(ShortcutAction.Open);
    private ShortcutHint SaveShortcut => Hint(ShortcutAction.Save);
    private ShortcutHint SettingsShortcut => Hint(ShortcutAction.Settings);
    private ShortcutHint ConfirmShortcut(string label) => Hint(ShortcutAction.Confirm, label);

    private void UpdateShortcutToolTips()
    {
        OpenFileButton.InputGesture = Gesture(ShortcutAction.Open);
        SaveButton.InputGesture = Gesture(ShortcutAction.Save);
        SaveAsButton.InputGesture = Gesture(ShortcutAction.SaveAs);
        SettingsButton.InputGesture = Gesture(ShortcutAction.Settings);
        GitSyncButton.InputGesture = Gesture(ShortcutAction.Sync);
        AssistantHubButton.InputGesture = Gesture(ShortcutAction.Assistant);
        OcrLayerMenu.InputGesture = Gesture(ShortcutAction.OcrBounds);
        TranslationLayerMenu.InputGesture = Gesture(ShortcutAction.HoverTranslation);
        ExportTranslationButton.InputGesture = Gesture(ShortcutAction.ExportTranslation);

        KeyGesture? Gesture(ShortcutAction action)
        {
            ReaderChord chord = Chord(action);
            return chord.IsBound ? new KeyGesture(chord.Key, chord.Modifiers) : null;
        }
        ToolTip.SetTip(BrowseMode, $"浏览 · {Chord(ShortcutAction.Browse).Label}");
        ToolTip.SetTip(SelectMode, $"框选 OCR · {Chord(ShortcutAction.Select).Label}");
        ToolTip.SetTip(DictionaryMode, $"框选查词 · {Chord(ShortcutAction.Lookup).Label}");
        ToolTip.SetTip(TextMode, $"文本批注 · {Chord(ShortcutAction.Text).Label}");
        ToolTip.SetTip(InkMode, $"画笔 · {Chord(ShortcutAction.Ink).Label}");
        ToolTip.SetTip(PageNavigatorToggle, $"页面导航 · {Chord(ShortcutAction.Pages).Label}");
        ToolTip.SetTip(ShortcutHelpButton, $"查看全部快捷键 · {Chord(ShortcutAction.Help).Label}");
        ToolTip.SetTip(ZoomInButton, Chord(ShortcutAction.ZoomIn).IsBound ? $"放大 · {Chord(ShortcutAction.ZoomIn).Label}" : "放大");
        ToolTip.SetTip(ZoomOutButton, Chord(ShortcutAction.ZoomOut).IsBound ? $"缩小 · {Chord(ShortcutAction.ZoomOut).Label}" : "缩小");
        ToolTip.SetTip(FitButton, Chord(ShortcutAction.FitPage).IsBound ? $"适合窗口 · {Chord(ShortcutAction.FitPage).Label}" : "适合窗口");
        ShortcutHelpKey.Text = Chord(ShortcutAction.Help).Label;
    }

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
        ShortcutHint[] next = [.. CurrentShortcutHints().Where(hint => hint.Keys != "未设置")];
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

        ShortcutHint[] navigation = (PreviousButton.IsEnabled && Chord(ShortcutAction.Previous).IsBound,
            NextButton.IsEnabled && Chord(ShortcutAction.Next).IsBound) switch
        {
            (true, true) => [new($"{Chord(ShortcutAction.Previous).Label} / {Chord(ShortcutAction.Next).Label}", "翻页")],
            (true, false) => [Hint(ShortcutAction.Previous)],
            (false, true) => [Hint(ShortcutAction.Next)],
            _ => []
        };

        if (runningOcr is not null)
            return [new("Esc", "停止识别"), .. navigation];
        if (PageCanvas.OcrSelections.Count > 0)
            return [new("Enter", "识别选区"), Hint(ShortcutAction.UndoRegion, "撤回一框"), new("Esc", "清除选区")];
        if (session.CanUndoRegionOcr(CurrentPage))
            return [Hint(ShortcutAction.UndoRegion), .. navigation];
        if (PageCanvas.Tool != PageTool.Browse)
            return [new("Esc", "返回浏览"), .. navigation];
        if (selectedSentenceId is not null)
            return session.IsDirty
                ? [Hint(ShortcutAction.QuickConfirm), Hint(ShortcutAction.AssistReview), SaveShortcut, .. navigation]
                : [Hint(ShortcutAction.QuickConfirm), Hint(ShortcutAction.AssistReview),
                    Hint(ShortcutAction.DeleteSentence), .. navigation];

        return session.IsDirty
            ? [SaveShortcut, Hint(ShortcutAction.Lookup), .. navigation]
            : [Hint(ShortcutAction.Select), Hint(ShortcutAction.Lookup), .. navigation];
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
        foreach (string group in ReaderShortcuts.GroupOrder)
        {
            ShortcutHint[] items = [.. ReaderShortcuts.Actions.Where(item =>
                ReaderShortcuts.Group(item.Id) == group && Chord(item.Id).IsBound).Select(item => Hint(item.Id))];
            if (items.Length > 0)
                content.Children.Add(ShortcutSection(group, items));
        }
        content.Children.Add(ShortcutSection("编辑与关闭",
        [
            new("Enter", "跳转页码、识别选区、文本换行或查词"),
            new("Esc", "清除选区、关闭词典、停止识别或返回浏览"),
            new(ShortcutModifier.TrimEnd('+') + " + 滚轮", "缩放")
        ]));
        var settingsButton = new Button { Content = "自定义快捷键", Classes = { "secondary" } };
        var done = new Button { Content = "完成", Classes = { "primary" }, IsDefault = true };
        var scroll = new ScrollViewer { Content = content, MaxHeight = 465, HorizontalScrollBarVisibility =
            Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        Window dialog = MakeDialog("快捷键", scroll, settingsButton, done);
        dialog.Width = 472;
        settingsButton.Click += async (_, _) => { dialog.Close(); await ShowSettings(focusShortcuts: true); };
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
        if (!ReaderWorkspace.IsVisible || busyWithFile || closing || !Chord(ShortcutAction.Confirm).Matches(e) ||
            FocusedConfirmation is not { } button)
            return;
        e.Handled = true;
        if (button.IsEnabled)
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private readonly record struct ShortcutHint(string Keys, string Action);
}
