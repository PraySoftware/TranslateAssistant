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
    private static string CommandKeyLabel => OperatingSystem.IsMacOS() ? "⌘" : "Ctrl";
    private static bool HasCommandModifier(KeyModifiers modifiers) =>
        (modifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0 && (modifiers & KeyModifiers.Alt) == 0;

    private ReaderChord Chord(ShortcutAction action) => ReaderShortcuts.Get(action, settings.Shortcuts);
    private BlenderHint Hint(ShortcutAction action, string? label = null, bool lit = false) =>
        new(Chord(action).Label, label ?? ReaderShortcuts.Actions.First(item => item.Id == action).Label, BlenderHintKind.Key, lit);
    private BlenderHint OpenShortcut => Hint(ShortcutAction.Open);
    private BlenderHint SaveShortcut => Hint(ShortcutAction.Save);
    private BlenderHint SettingsShortcut => Hint(ShortcutAction.Settings);
    private BlenderHint ConfirmShortcut(string label, bool lit = false) => Hint(ShortcutAction.Confirm, label, lit);

    private KeyModifiers heldModifiers = KeyModifiers.None;
    private BlenderHint[] visibleShortcuts = [];
    private string visibleShortcutMode = "";
    private bool shortcutRefreshQueued;

    private void TrackLiveModifierDown(object? sender, KeyEventArgs e)
    {
        KeyModifiers next = e.KeyModifiers | ModifierFromKey(e.Key);
        if (next != heldModifiers)
        {
            heldModifiers = next;
            QueueShortcutHints();
        }
    }

    private void TrackLiveModifierUp(object? sender, KeyEventArgs e)
    {
        KeyModifiers released = ModifierFromKey(e.Key);
        KeyModifiers next = released != KeyModifiers.None ? e.KeyModifiers & ~released : e.KeyModifiers;
        if (next != heldModifiers)
        {
            heldModifiers = next;
            QueueShortcutHints();
        }
    }

    private void ClearLiveModifiers()
    {
        if (heldModifiers == KeyModifiers.None)
            return;
        heldModifiers = KeyModifiers.None;
        QueueShortcutHints();
    }

    private static KeyModifiers ModifierFromKey(Key key) => key switch
    {
        Key.LeftCtrl or Key.RightCtrl => KeyModifiers.Control,
        Key.LeftShift or Key.RightShift => KeyModifiers.Shift,
        Key.LeftAlt or Key.RightAlt => KeyModifiers.Alt,
        Key.LWin or Key.RWin => KeyModifiers.Meta,
        _ => KeyModifiers.None
    };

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
        (string mode, IEnumerable<BlenderHint> raw) = CurrentShortcutBarState();
        BlenderHint[] next = [.. raw.Where(hint => hint.Kind != BlenderHintKind.Key || hint.Keys != "未设置")];
        ShortcutHelpButton.IsEnabled = !busyWithFile && !closing;
        if (mode == visibleShortcutMode && next.SequenceEqual(visibleShortcuts))
            return;

        visibleShortcutMode = mode;
        visibleShortcuts = next;
        ShortcutModePill.IsVisible = !string.IsNullOrEmpty(mode);
        ShortcutModeText.Text = mode;
        ShortcutHints.IsVisible = next.Length != 0;
        BlenderShortcutBar.Populate(ShortcutHints, next);
    }

    private (string Mode, IEnumerable<BlenderHint> Hints) CurrentShortcutBarState()
    {
        if (busyWithFile || closing)
            return ("", []);
        if (session is null)
            return ("未打开文档", [OpenShortcut, SettingsShortcut]);

        bool cmdHeld = HasCommandModifier(heldModifiers);
        bool shiftHeld = (heldModifiers & KeyModifiers.Shift) != 0 && !cmdHeld;

        if (DictionaryPanel.IsVisible)
        {
            var close = new BlenderHint("Esc", "关闭词典");
            if (DictionaryQuery.IsKeyboardFocusWithin)
                return ("查词", [new("Enter", "查找"), close]);
            return ("词典", [new("", "拖拽标题移动", BlenderHintKind.MouseLeft), close]);
        }

        if (PageNumber.IsKeyboardFocusWithin)
            return ("跳页", [new("Enter", "跳转页码"), new("Esc", "取消")]);

        if (IsEditingTag)
            return ("标签", [new("Enter", "添加标签"), SaveShortcut]);

        if (IsEditingSentence)
        {
            if (cmdHeld)
            {
                return ($"{CommandKeyLabel} 编辑", [
                    ConfirmShortcut(FocusedConfirmation?.Content?.ToString() ?? "确认修改", lit: true),
                    Hint(ShortcutAction.Save, lit: true),
                    new(CommandKeyLabel, "缩放画面", BlenderHintKind.MouseWheel, Lit: true)
                ]);
            }
            var hints = new List<BlenderHint>();
            if (FocusedConfirmation is { IsEnabled: true } button)
                hints.Add(ConfirmShortcut(button.Content?.ToString() ?? "确认修改"));
            hints.Add(new("Enter", "换行"));
            hints.Add(Hint(ShortcutAction.AssistReview, "辅助判断"));
            hints.Add(Hint(ShortcutAction.AssistTranslation, "辅助翻译"));
            return ("编辑句子", hints);
        }

        if (runningOcr is not null)
            return ("识别中", [new("Esc", "停止识别"), .. NavigationHints()]);

        if (mergeSentenceIds.Count >= 2)
            return ($"已多选 {mergeSentenceIds.Count} 句", [
                new("", "右键直接合并", BlenderHintKind.MouseRight),
                new("Enter", "合并所选"),
                new(CommandKeyLabel, "增减句子", BlenderHintKind.MouseLeft, Lit: cmdHeld),
                new("Esc", "清空多选")
            ]);

        if (selectingSentenceMerge)
            return ("选择待合并句", [new("", "点选/拖框选句（支持非相邻）", BlenderHintKind.MouseLeft), new("Enter", "确认合并"), new("Esc", "取消")]);

        if (selectingAssistantContext)
            return ("选上下文", [new("", "点选参考句", BlenderHintKind.MouseLeft), new("Esc", "完成选择")]);

        // Live Blender-style modifier overlay: holding Ctrl / ⌘ or Shift immediately reveals matching chords.
        if (cmdHeld)
        {
            var cmdHints = new List<BlenderHint>
            {
                new(CommandKeyLabel, "多选句子", BlenderHintKind.MouseLeft, Lit: true),
                new(CommandKeyLabel, "缩放", BlenderHintKind.MouseWheel, Lit: true),
                Hint(ShortcutAction.Save, lit: true),
                Hint(ShortcutAction.Open, lit: true),
                Hint(ShortcutAction.Assistant, "AI 助手", lit: true),
                Hint(ShortcutAction.Sync, "Git", lit: true)
            };
            if (PageCanvas.OcrSelections.Count > 0 || session.CanUndoRegionOcr(CurrentPage))
                cmdHints.Insert(1, Hint(ShortcutAction.UndoRegion, "撤回选区", lit: true));
            return ($"{CommandKeyLabel} 快捷键", cmdHints);
        }

        if (shiftHeld)
        {
            var shiftHints = new List<BlenderHint>();
            if (selectedSentenceId is not null)
            {
                shiftHints.Add(Hint(ShortcutAction.Merge, "合并句子", lit: true));
                shiftHints.Add(Hint(ShortcutAction.CopyOriginal, "复制原文", lit: true));
            }
            if (session.HasLayoutEdits)
                shiftHints.Add(Hint(ShortcutAction.UndoLayout, "撤销布局", lit: true));
            if (shiftHints.Count == 0)
                shiftHints.Add(new("Shift", "组合快捷操作（选中句子后可用合并/复制）", BlenderHintKind.Key, Lit: true));
            return ("Shift 快捷键", shiftHints);
        }

        if (PageCanvas.OcrSelections.Count > 0)
        {
            return ("待识别选区", [
                new("Enter", "识别选区"),
                new("", "继续追加选框", BlenderHintKind.MouseLeft),
                Hint(ShortcutAction.UndoRegion, "撤回一框"),
                new("Esc", "清除选区")
            ]);
        }

        if (PageCanvas.Tool == PageTool.Select)
        {
            return ("框选 OCR", [
                new("", "拖拽框选区域", BlenderHintKind.MouseLeft),
                new(CommandKeyLabel, "缩放", BlenderHintKind.MouseWheel),
                new("Esc", "返回浏览"),
                .. NavigationHints()
            ]);
        }

        if (PageCanvas.Tool == PageTool.Lookup)
        {
            return ("框选查词", [
                new("", "拖拽取词", BlenderHintKind.MouseLeft),
                new("Esc", "返回浏览"),
                .. NavigationHints()
            ]);
        }

        if (PageCanvas.Tool is PageTool.Text or PageTool.Ink)
        {
            string toolLabel = PageCanvas.Tool == PageTool.Text ? "点击放置批注" : "拖拽绘制笔迹";
            return (PageCanvas.Tool == PageTool.Text ? "文本批注" : "画笔模式", [
                new("", toolLabel, BlenderHintKind.MouseLeft),
                new("Esc", "返回浏览"),
                .. NavigationHints()
            ]);
        }

        if (selectedSentenceId is not null)
        {
            var selectedHints = new List<BlenderHint>
            {
                Hint(ShortcutAction.QuickConfirm, "快速确认"),
                Hint(ShortcutAction.AssistReview, "判断"),
                Hint(ShortcutAction.AssistTranslation, "翻译"),
                Hint(ShortcutAction.Split, "拆分"),
                Hint(ShortcutAction.Merge, "合并"),
                new("", "更多操作", BlenderHintKind.MouseRight)
            };
            if (session.IsDirty)
                selectedHints.Add(SaveShortcut);
            selectedHints.AddRange(NavigationHints());
            return ("已选句子", selectedHints);
        }

        var browseHints = new List<BlenderHint>
        {
            new("", "点选 / 拖框多选", BlenderHintKind.MouseLeft),
            new(CommandKeyLabel, "多选合并", BlenderHintKind.MouseLeft),
            new("", "右键菜单", BlenderHintKind.MouseRight),
            Hint(ShortcutAction.Select, "框选OCR"),
            Hint(ShortcutAction.Lookup, "查词"),
            new(CommandKeyLabel, "缩放", BlenderHintKind.MouseWheel)
        };
        if (session.CanUndoRegionOcr(CurrentPage))
            browseHints.Insert(2, Hint(ShortcutAction.UndoRegion, "撤回选区"));
        else if (session.IsDirty)
            browseHints.Add(SaveShortcut);
        browseHints.AddRange(NavigationHints());
        return ("浏览模式", browseHints);
    }

    private BlenderHint[] NavigationHints() =>
        (PreviousButton.IsEnabled && Chord(ShortcutAction.Previous).IsBound,
            NextButton.IsEnabled && Chord(ShortcutAction.Next).IsBound) switch
        {
            (true, true) => [new($"{Chord(ShortcutAction.Previous).Label} / {Chord(ShortcutAction.Next).Label}", "翻页")],
            (true, false) => [Hint(ShortcutAction.Previous)],
            (false, true) => [Hint(ShortcutAction.Next)],
            _ => []
        };

    private static Border MakeKeycap(string keys) => BlenderShortcutBar.MakeKeycap(keys);

    private async void ShortcutHelpClicked(object? sender, RoutedEventArgs e) => await ShowShortcutHelp();

    private async Task ShowShortcutHelp()
    {
        if (busyWithFile || closing)
            return;

        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(new Border
        {
            Classes = { "mdTonalCard" },
            Padding = new Thickness(12, 9),
            Child = new TextBlock
            {
                Text = $"提示：底部状态栏会随当前工具、选区和按住的修饰键（{CommandKeyLabel} / Shift）实时切换可用快捷键。",
                FontSize = 12,
                Foreground = App.Brush("ReaderSecondaryInk"),
                TextWrapping = TextWrapping.Wrap
            }
        });
        foreach (string group in ReaderShortcuts.GroupOrder)
        {
            BlenderHint[] items = [.. ReaderShortcuts.Actions.Where(item =>
                ReaderShortcuts.Group(item.Id) == group && Chord(item.Id).IsBound).Select(item => Hint(item.Id))];
            if (items.Length > 0)
                content.Children.Add(ShortcutSection(group, items));
        }
        content.Children.Add(ShortcutSection("鼠标与通用交互",
        [
            new("", "浏览选句 / 框选 OCR / 查词取词", BlenderHintKind.MouseLeft),
            new("", "画布上下文菜单（识别、分析、辅助翻译）", BlenderHintKind.MouseRight),
            new(CommandKeyLabel, "缩放 PDF 视图", BlenderHintKind.MouseWheel),
            new("Enter", "跳转页码、识别选区、文本换行或查词"),
            new("Esc", "清除选区、关闭词典、停止识别或返回浏览")
        ]));
        var settingsButton = new Button { Content = "自定义快捷键", Classes = { "secondary" } };
        var done = new Button { Content = "完成", Classes = { "primary" }, IsDefault = true };
        var scroll = new ScrollViewer
        {
            Content = content,
            MaxHeight = 480,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        };
        Window dialog = MakeDialog("快捷键参考", scroll, settingsButton, done);
        dialog.Width = 510;
        settingsButton.Click += async (_, _) => { dialog.Close(); await ShowSettings(focusShortcuts: true); };
        done.Click += (_, _) => dialog.Close();
        await dialog.ShowDialog(this);
    }

    private static StackPanel ShortcutSection(string title, IEnumerable<BlenderHint> items)
    {
        var section = new StackPanel { Spacing = 5 };
        section.Children.Add(new TextBlock
        {
            Text = title,
            FontWeight = FontWeight.SemiBold,
            FontSize = 13,
            Foreground = App.Brush("ReaderAccent")
        });
        foreach (BlenderHint item in items)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("132,*"), ColumnSpacing = 10 };
            Control visual = item.Kind == BlenderHintKind.Key
                ? MakeKeycap(item.Keys)
                : BlenderShortcutBar.BuildItem(item with { Action = "" });
            visual.HorizontalAlignment = HorizontalAlignment.Left;
            var label = new TextBlock { Text = item.Action, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(label, 1);
            row.Children.Add(visual);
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
}
