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

    private void FindReplaceShortcut(object? sender, KeyEventArgs e)
    {
        if (!ReaderWorkspace.IsVisible || busyWithFile || closing) return;
        if (FindReplaceBar.IsVisible && e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseSearchClicked(sender, e);
        }
        else if (Chord(ShortcutAction.FindReplace).Matches(e) &&
            (e.Source is not TextBox || HasCommandModifier(e.KeyModifiers)))
        {
            e.Handled = true;
            OpenFindReplace();
        }
    }

    private void TrackLiveModifierDown(object? sender, KeyEventArgs e)
    {
        if (word?.Forwarding == true) return;
        KeyModifiers next = e.KeyModifiers | ModifierFromKey(e.Key);
        if (next != heldModifiers)
        {
            heldModifiers = next;
            SyncSourceModifiers();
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
            SyncSourceModifiers();
            QueueShortcutHints();
        }
    }

    private void ClearLiveModifiers()
    {
        if (heldModifiers == KeyModifiers.None)
            return;
        heldModifiers = KeyModifiers.None;
        SyncSourceModifiers();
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
        TerminologyMenu.InputGesture = Gesture(ShortcutAction.Terminology);
        QaMenu.InputGesture = Gesture(ShortcutAction.QualityCheck);
        OcrLayerMenu.InputGesture = Gesture(ShortcutAction.OcrBounds);
        TranslationLayerMenu.InputGesture = Gesture(ShortcutAction.HoverTranslation);
        // Find is handled before focused text editors consume the command chord.
        ExportTranslationButton.InputGesture = Gesture(ShortcutAction.ExportTranslation);
        UndoProjectMenu.InputGesture = Gesture(ShortcutAction.UndoProject);

        KeyGesture? Gesture(ShortcutAction action)
        {
            ReaderChord chord = Chord(action);
            return chord.IsBound ? new KeyGesture(chord.Key, chord.Modifiers) : null;
        }
        ToolTip.SetTip(BrowseMode, Ui.Format($"浏览 · {Chord(ShortcutAction.Browse).Label}"));
        ToolTip.SetTip(SelectMode, Ui.Format($"框选 OCR · {Chord(ShortcutAction.Select).Label}"));
        ToolTip.SetTip(DictionaryMode, Ui.Format($"框选查词 · {Chord(ShortcutAction.Lookup).Label}"));
        ToolTip.SetTip(TextMode, Ui.Format($"文本批注 · {Chord(ShortcutAction.Text).Label}"));
        ToolTip.SetTip(InkMode, Ui.Format($"画笔 · {Chord(ShortcutAction.Ink).Label}"));
        ToolTip.SetTip(PageNavigatorToggle, Ui.Format($"页面导航 · {Chord(ShortcutAction.Pages).Label}"));
        ToolTip.SetTip(ShortcutHelpButton, Ui.Format($"查看全部快捷键 · {Chord(ShortcutAction.Help).Label}"));
        ToolTip.SetTip(ZoomInButton, Chord(ShortcutAction.ZoomIn).IsBound ? Ui.Format($"放大 · {Chord(ShortcutAction.ZoomIn).Label}") : Ui.Text("放大"));
        ToolTip.SetTip(ZoomOutButton, Chord(ShortcutAction.ZoomOut).IsBound ? Ui.Format($"缩小 · {Chord(ShortcutAction.ZoomOut).Label}") : Ui.Text("缩小"));
        ToolTip.SetTip(FitButton, Chord(ShortcutAction.FitPage).IsBound ? Ui.Format($"适合窗口 · {Chord(ShortcutAction.FitPage).Label}") : Ui.Text("适合窗口"));
        void Tip(Control button, string name, ShortcutAction action)
        {
            var chord = Chord(action);
            ToolTip.SetTip(button, chord.IsBound ? $"{name} · {chord.Label}" : name);
        }
        Tip(QuickFindButton, Ui.Text("查找与替换"), ShortcutAction.FindReplace);
        Tip(WordExpand, Ui.Text("切换全窗排版"), ShortcutAction.WordExpand);
        Tip(WordSettings, Ui.Text("设置"), ShortcutAction.Settings);
        Tip(SourceTextTool, Ui.Text("文字工具"), ShortcutAction.WordText);
        Tip(SourcePictureTool, Ui.Text("图片工具"), ShortcutAction.WordPicture);
        Tip(SourceOpen, Ui.Text("打开 PDF 或工程"), ShortcutAction.WordSource);
        Tip(SourceOutlineToggle, Ui.Text("句子大纲"), ShortcutAction.WordOutline);
        Tip(SourceOutlineClose, Ui.Text("收起大纲"), ShortcutAction.WordOutline);
        Tip(SourcePrevious, Ui.Text("上一页"), ShortcutAction.WordPrevious);
        Tip(SourceNext, Ui.Text("下一页"), ShortcutAction.WordNext);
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
        BlenderHint[] next = [.. raw.Where(hint => hint.Kind != BlenderHintKind.Key || hint.Keys != Ui.Text("未设置"))];
        ShortcutStrip.MaxWidth = Math.Clamp(Bounds.Width - 330, 340, 780);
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

    private void SyncSourceModifiers()
    {
        if (!WordWorkspace.IsVisible || !pictureTool || overOutline) return;
        UpdateSourceHover();
        SourceHint.Text = SourceInstruction();
    }

    private static BlenderHint[] SourceMouseHints() =>
    [
        new("", Ui.Text("插入原文"), BlenderHintKind.MouseLeft),
        new("", Ui.Text("插入译文"), BlenderHintKind.MouseRight)
    ];

    private (string Mode, IEnumerable<BlenderHint> Hints) WordBarState()
    {
        if (wordCommandRunning) return (Ui.Text("排版"), []);
        if (SourceNumber.IsKeyboardFocusWithin)
            return (Ui.Text("跳页"), [new("Enter", Ui.Text("跳转页码"))]);
        bool compact = Bounds.Width < 1150;
        bool source = SourcePane.IsVisible && (overSource || word?.Editing != true);
        if (heldModifiers != KeyModifiers.None && !(AltImage && overSource))
        {
            ShortcutAction[] candidates = source
                ? [ShortcutAction.WordPrevious, ShortcutAction.WordNext, ShortcutAction.WordSource,
                    ShortcutAction.Save, ShortcutAction.Settings, ShortcutAction.WordText,
                    ShortcutAction.WordPicture, ShortcutAction.WordOutline]
                : [ShortcutAction.Save, ShortcutAction.UndoProject, ShortcutAction.WordRedo,
                    ShortcutAction.WordBold, ShortcutAction.WordItalic, ShortcutAction.WordUnderline,
                    ShortcutAction.SaveAs, ShortcutAction.WordZoomIn, ShortcutAction.WordZoomOut];
            var matches = candidates.Where(a => Chord(a).Modifiers == heldModifiers)
                .Select(a => Hint(a, a == ShortcutAction.Save ? Ui.Text("保存") : null, true)).Take(compact ? 3 : 5).ToList();
            if (HasCommandModifier(heldModifiers) && !heldModifiers.HasFlag(KeyModifiers.Shift))
                matches.Insert(0, new(CommandKeyLabel, Ui.Text("缩放"), BlenderHintKind.MouseWheel, true));
            if (matches.Count > 0) return (source ? "PDF" : Ui.Text("排版"), matches);
        }
        if (!source)
        {
            var actions = new List<BlenderHint> { Hint(ShortcutAction.Save, Ui.Text("保存")),
                Hint(ShortcutAction.UndoProject), Hint(ShortcutAction.WordRedo) };
            actions.Add(Hint(ShortcutAction.WordExpand, SourcePane.IsVisible ? Ui.Text("收起 PDF") : Ui.Text("展开 PDF")));
            if (!compact) actions.AddRange([Hint(ShortcutAction.WordBold), Hint(ShortcutAction.WordItalic),
                Hint(ShortcutAction.WordUnderline)]);
            return (Ui.Text("排版"), actions);
        }
        if (session is null) return ("PDF", [Hint(ShortcutAction.WordSource), SettingsShortcut]);
        bool image = pictureTool && !overOutline;
        var hints = new List<BlenderHint>();
        if (image)
        {
            if (!AltImage || sourceImages.Count == 0)
                hints.Add(new("", Ui.Text("拖框截图"), BlenderHintKind.MouseLeft));
            if (sourceImages.Count != 0)
                hints.Add(new(OperatingSystem.IsMacOS() ? "Option" : "Alt", Ui.Text("选取独立图片"), BlenderHintKind.MouseLeft, AltImage));
        }
        else hints.AddRange(SourceMouseHints());
        hints.Add(Hint(image ? ShortcutAction.WordText : ShortcutAction.WordPicture));
        if (!compact) hints.AddRange([Hint(ShortcutAction.WordOutline), new(CommandKeyLabel, Ui.Text("缩放"), BlenderHintKind.MouseWheel)]);
        return (image ? Ui.Text("图片工具") : Ui.Text("文字工具"), hints);
    }

    private (string Mode, IEnumerable<BlenderHint> Hints) CurrentShortcutBarState()
    {
        if (busyWithFile || closing)
            return ("", []);
        if (WordWorkspace.IsVisible) return WordBarState();
        if (session is null)
            return (Ui.Text("未打开文档"), [OpenShortcut, SettingsShortcut]);

        bool cmdHeld = HasCommandModifier(heldModifiers);
        bool shiftHeld = (heldModifiers & KeyModifiers.Shift) != 0 && !cmdHeld;

        if (DictionaryPanel.IsVisible)
        {
            var close = new BlenderHint("Esc", Ui.Text("关闭词典"));
            if (DictionaryQuery.IsKeyboardFocusWithin)
                return (Ui.Text("查词"), [new("Enter", Ui.Text("查找")), close]);
            return (Ui.Text("词典"), [new("", Ui.Text("拖拽标题移动"), BlenderHintKind.MouseLeft), close]);
        }

        if (PageNumber.IsKeyboardFocusWithin)
            return (Ui.Text("跳页"), [new("Enter", Ui.Text("跳转页码")), new("Esc", Ui.Text("取消"))]);

        if (IsEditingTag)
            return (Ui.Text("标签"), [new("Enter", Ui.Text("添加标签")), SaveShortcut]);

        bool showConfirmAndNext = cmdHeld && selectedSentenceId is not null &&
            Chord(ShortcutAction.ConfirmAndNext).Modifiers == heldModifiers;
        if (IsEditingSentence)
        {
            if (cmdHeld)
            {
                var editHints = new List<BlenderHint>
                {
                    ConfirmShortcut(FocusedConfirmation?.Content?.ToString() ?? Ui.Text("确认修改"), lit: true),
                    Hint(ShortcutAction.Save, lit: true),
                    new(CommandKeyLabel, Ui.Text("缩放画面"), BlenderHintKind.MouseWheel, Lit: true)
                };
                if (showConfirmAndNext && translationInput?.IsKeyboardFocusWithin == true)
                    editHints.Insert(0, Hint(ShortcutAction.ConfirmAndNext, lit: true));
                return (Ui.Format($"{CommandKeyLabel} 编辑"), editHints);
            }
            var hints = new List<BlenderHint>();
            if (FocusedConfirmation is { IsEnabled: true } button)
                hints.Add(ConfirmShortcut(button.Content?.ToString() ?? Ui.Text("确认修改")));
            hints.Add(new("Enter", Ui.Text("换行")));
            hints.Add(Hint(ShortcutAction.AssistReview, Ui.Text("辅助判断")));
            hints.Add(Hint(ShortcutAction.AssistTranslation, Ui.Text("辅助翻译")));
            return (Ui.Text("编辑句子"), hints);
        }

        if (runningOcr is not null)
            return (Ui.Text("识别中"), [new("Esc", Ui.Text("停止识别")), .. NavigationHints()]);

        if (mergeSentenceIds.Count >= 2)
            return (Ui.Format($"已多选 {mergeSentenceIds.Count} 句"), [
                new("", Ui.Text("右键直接合并"), BlenderHintKind.MouseRight),
                new("Enter", Ui.Text("合并所选")),
                Hint(ShortcutAction.DeleteSentence, Ui.Text("删除所选")),
                new(CommandKeyLabel, Ui.Text("增减句子"), BlenderHintKind.MouseLeft, Lit: cmdHeld),
                new("Esc", Ui.Text("清空多选"))
            ]);

        if (selectingSentenceMerge)
            return (Ui.Text("选择待合并句"), [new("", Ui.Text("点选/拖框选句（支持非相邻）"), BlenderHintKind.MouseLeft), new("Enter", Ui.Text("确认合并")), new("Esc", Ui.Text("取消"))]);

        if (selectingAssistantContext)
            return (Ui.Text("选上下文"), [new("", Ui.Text("点选参考句"), BlenderHintKind.MouseLeft), new("Esc", Ui.Text("完成选择"))]);

        // Live Blender-style modifier overlay: holding Ctrl / ⌘ or Shift immediately reveals matching chords.
        if (cmdHeld)
        {
            var cmdHints = new List<BlenderHint>
            {
                new(CommandKeyLabel, Ui.Text("多选句子"), BlenderHintKind.MouseLeft, Lit: true),
                new(CommandKeyLabel, Ui.Text("缩放"), BlenderHintKind.MouseWheel, Lit: true),
                Hint(ShortcutAction.Save, lit: true),
                Hint(ShortcutAction.Open, lit: true),
                Hint(ShortcutAction.Assistant, Ui.Text("AI 助手"), lit: true),
                Hint(ShortcutAction.Sync, "Git", lit: true)
            };
            if (CanUndoProject)
                cmdHints.Insert(1, Hint(ShortcutAction.UndoProject, PageCanvas.OcrSelections.Count > 0 ? Ui.Text("撤回一框") : null, lit: true));
            if (showConfirmAndNext)
                cmdHints.Insert(0, Hint(ShortcutAction.ConfirmAndNext, lit: true));
            return (Ui.Format($"{CommandKeyLabel} 快捷键"), cmdHints);
        }

        if (shiftHeld)
        {
            var shiftHints = new List<BlenderHint>();
            if (selectedSentenceId is not null)
            {
                shiftHints.Add(Hint(ShortcutAction.Merge, Ui.Text("合并句子"), lit: true));
                shiftHints.Add(Hint(ShortcutAction.CopyOriginal, Ui.Text("复制原文"), lit: true));
            }
            if (session.HasLayoutEdits)
                shiftHints.Add(Hint(ShortcutAction.UndoLayout, Ui.Text("撤销布局"), lit: true));
            if (shiftHints.Count == 0)
                shiftHints.Add(new("Shift", Ui.Text("组合快捷操作（选中句子后可用合并/复制）"), BlenderHintKind.Key, Lit: true));
            return (Ui.Text("Shift 快捷键"), shiftHints);
        }

        if (PageCanvas.OcrSelections.Count > 0)
        {
            return (Ui.Text("待识别选区"), [
                new("Enter", Ui.Text("识别选区")),
                new("", Ui.Text("继续追加选框"), BlenderHintKind.MouseLeft),
                Hint(ShortcutAction.UndoProject, Ui.Text("撤回一框")),
                new("Esc", Ui.Text("清除选区"))
            ]);
        }

        if (PageCanvas.Tool == PageTool.Select)
        {
            return (Ui.Text("框选 OCR"), [
                new("", Ui.Text("拖拽框选区域"), BlenderHintKind.MouseLeft),
                new(CommandKeyLabel, Ui.Text("缩放"), BlenderHintKind.MouseWheel),
                new("Esc", Ui.Text("返回浏览")),
                .. NavigationHints()
            ]);
        }

        if (PageCanvas.Tool == PageTool.Lookup)
        {
            return (Ui.Text("框选查词"), [
                new("", Ui.Text("拖拽取词"), BlenderHintKind.MouseLeft),
                new("Esc", Ui.Text("返回浏览")),
                .. NavigationHints()
            ]);
        }

        if (PageCanvas.Tool is PageTool.Text or PageTool.Ink)
        {
            string toolLabel = PageCanvas.Tool == PageTool.Text ? Ui.Text("点击放置批注") : Ui.Text("拖拽绘制笔迹");
            return (PageCanvas.Tool == PageTool.Text ? Ui.Text("文本批注") : Ui.Text("画笔模式"), [
                new("", toolLabel, BlenderHintKind.MouseLeft),
                new("Esc", Ui.Text("返回浏览")),
                .. NavigationHints()
            ]);
        }

        if (selectedSentenceId is not null)
        {
            var selectedHints = new List<BlenderHint>
            {
                Hint(ShortcutAction.QuickConfirm, Ui.Text("快速确认")),
                Hint(ShortcutAction.AssistReview, Ui.Text("判断")),
                Hint(ShortcutAction.AssistTranslation, Ui.Text("翻译")),
                Hint(ShortcutAction.Split, Ui.Text("拆分")),
                Hint(ShortcutAction.Merge, Ui.Text("合并")),
                new("", Ui.Text("更多操作"), BlenderHintKind.MouseRight)
            };
            if (session.IsDirty)
                selectedHints.Add(SaveShortcut);
            selectedHints.AddRange(NavigationHints());
            return (Ui.Text("已选句子"), selectedHints);
        }

        var browseHints = new List<BlenderHint>
        {
            new("", Ui.Text("点选 / 拖框多选"), BlenderHintKind.MouseLeft),
            new(CommandKeyLabel, Ui.Text("多选合并"), BlenderHintKind.MouseLeft),
            new("", Ui.Text("右键菜单"), BlenderHintKind.MouseRight),
            Hint(ShortcutAction.Select, Ui.Text("框选OCR")),
            Hint(ShortcutAction.Lookup, Ui.Text("查词")),
            new(CommandKeyLabel, Ui.Text("缩放"), BlenderHintKind.MouseWheel)
        };
        if (CanUndoProject)
            browseHints.Insert(2, Hint(ShortcutAction.UndoProject));
        else if (session.IsDirty)
            browseHints.Add(SaveShortcut);
        browseHints.AddRange(NavigationHints());
        return (Ui.Text("浏览模式"), browseHints);
    }

    private BlenderHint[] NavigationHints() =>
        (PreviousButton.IsEnabled && Chord(ShortcutAction.Previous).IsBound,
            NextButton.IsEnabled && Chord(ShortcutAction.Next).IsBound) switch
        {
            (true, true) => [new($"{Chord(ShortcutAction.Previous).Label} / {Chord(ShortcutAction.Next).Label}", Ui.Text("翻页"))],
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
                Text = Ui.Format($"提示：底部状态栏会随当前工具、选区和按住的修饰键（{CommandKeyLabel} / Shift）实时切换可用快捷键。"),
                FontSize = 12,
                Foreground = App.Brush("ReaderSecondaryInk"),
                TextWrapping = TextWrapping.Wrap
            }
        });
        foreach (string group in ReaderShortcuts.GroupOrder)
        {
            BlenderHint[] items = [.. ReaderShortcuts.Actions.Where(item =>
                ReaderShortcuts.InWorkspace(item.Id, WordWorkspace.IsVisible) &&
                ReaderShortcuts.Group(item.Id) == group && Chord(item.Id).IsBound).Select(item => Hint(item.Id))];
            if (items.Length > 0)
                content.Children.Add(ShortcutSection(group, items));
        }
        content.Children.Add(ShortcutSection(Ui.Text("鼠标与通用交互"), WordWorkspace.IsVisible ?
        [
            .. SourceMouseHints(),
            new("", Ui.Text("拖框截图"), BlenderHintKind.MouseLeft),
            new(OperatingSystem.IsMacOS() ? "Option" : "Alt", Ui.Text("选取独立图片"), BlenderHintKind.MouseLeft),
            new(CommandKeyLabel, Ui.Text("缩放"), BlenderHintKind.MouseWheel)
        ] :
        [
            new("", Ui.Text("浏览选句 / 框选 OCR / 查词取词"), BlenderHintKind.MouseLeft),
            new("", Ui.Text("画布上下文菜单（识别、分析、辅助翻译）"), BlenderHintKind.MouseRight),
            new(CommandKeyLabel, Ui.Text("缩放 PDF 视图"), BlenderHintKind.MouseWheel),
            new("Enter", Ui.Text("跳转页码、识别选区、文本换行或查词")),
            new("Esc", Ui.Text("清除选区、关闭词典、停止识别或返回浏览"))
        ]));
        var settingsButton = new Button { Content = Ui.Text("自定义快捷键"), Classes = { "secondary" } };
        var done = new Button { Content = Ui.Text("完成"), Classes = { "primary" }, IsDefault = true };
        var scroll = new ScrollViewer
        {
            Content = content,
            MaxHeight = 480,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        };
        Window dialog = MakeDialog(Ui.Text("快捷键参考"), scroll, settingsButton, done);
        dialog.Width = 510;
        settingsButton.Click += async (_, _) => { dialog.Close(); await ShowSettings(window => window.FocusShortcutSettings()); };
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

    private async void ConfirmSentenceShortcut(object? sender, KeyEventArgs e)
    {
        if (!ReaderWorkspace.IsVisible || busyWithFile || closing)
            return;
        var next = Chord(ShortcutAction.ConfirmAndNext);
        if (next.Matches(e) && selectedSentenceId is not null &&
            (e.Source is not TextBox || translationInput?.IsKeyboardFocusWithin == true && ReaderShortcuts.SafeForEditor(next)))
        {
            e.Handled = true;
            if (confirmAndNext is null && SelectedEntry() is { } entry)
                SelectSentence(entry, expand: true);
            if (confirmAndNext is { } confirm && !string.IsNullOrWhiteSpace(translationInput?.Text))
                await confirm();
            return;
        }
        if (!Chord(ShortcutAction.Confirm).Matches(e) || FocusedConfirmation is not { } button)
            return;
        e.Handled = true;
        if (button.IsEnabled)
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}
