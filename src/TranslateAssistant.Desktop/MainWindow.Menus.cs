using Avalonia.Input.Platform;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using TranslateAssistant.Core;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private async void BatchTranslateClicked(object? sender, RoutedEventArgs e)
    {
        if (session is not { } owner || !BatchTranslateMenu.IsEnabled)
            return;
        await ShowBatchTranslation(owner);
    }

    private async void QaClicked(object? sender, RoutedEventArgs e)
    {
        if (session is not { } owner || busyWithFile || closing) return;
        if (WordWorkspace.IsVisible)
        {
            if (!await StageEmbedded() || !ReferenceEquals(session, owner)) return;
            SwitchWorkspace(false);
        }
        if (!inspectorShown)
        {
            inspectorShown = true;
            SetControls();
        }
        if (InspectorTabs.SelectedItem == QaTab)
            await RefreshQaTab();
        else
            InspectorTabs.SelectedItem = QaTab;
    }

    private void OpenPiAgentClicked(object? sender, RoutedEventArgs e)
    {
        if (session is { } owner)
            OpenPiAgent(owner, null);
    }

    private void BindReaderContextMenu()
    {
        PageCanvas.AddHandler(ContextRequestedEvent, (_, args) =>
        {
            if (session is not { } owner || busyWithFile || closing)
                return;

            SentenceOutlineEntry? entry = args.TryGetPosition(PageCanvas, out Point position) && PageCanvas.Bounds.Width > 0
                ? CurrentOutline()?.Find(CurrentPage, new PagePoint(position.X / PageCanvas.Bounds.Width,
                    position.Y / PageCanvas.Bounds.Height)) : SelectedEntry();
            ContextMenu menu = entry is null ? new ContextMenu() : CreateSentenceMenu(owner, entry);
            if (entry is null && mergeSentenceIds.Count >= 2)
            {
                menu.Items.Add(WithShortcut(MenuAction(Ui.Format($"合并所选 {mergeSentenceIds.Count} 句"), () =>
                {
                    MergeSpecificSentences([.. mergeSentenceIds]);
                    return Task.CompletedTask;
                }, CanEditLayout), ShortcutAction.Merge));
                menu.Items.Add(DeleteSelectionItem());
                menu.Items.Add(MenuAction(Ui.Text("清空多选"), () =>
                {
                    CancelMergeClicked(null, new RoutedEventArgs());
                    return Task.CompletedTask;
                }));
                menu.Items.Add(new Separator());
            }
            if (PageCanvas.OcrSelections.Count > 0 || entry is null)
            {
                if (entry is not null)
                    menu.Items.Add(new Separator());
                if (PageCanvas.OcrSelections.Count > 0)
                    menu.Items.Add(MenuAction(Ui.Text("识别已框选区域"), RecognizeSelection, runningOcr is null));
                menu.Items.Add(MenuAction(Ui.Text("把本页加入 Pi Agent"), () =>
                {
                    OpenPiAgent(owner, null, null, CurrentPage);
                    return Task.CompletedTask;
                }));
                menu.Items.Add(MenuAction(showOcrLayer ? Ui.Text("隐藏 OCR 边界框") : Ui.Text("显示 OCR 边界框"), () =>
                {
                    OcrLayerClicked(null, new RoutedEventArgs());
                    return Task.CompletedTask;
                }));
            }
            menu.Open(PageCanvas);
            args.Handled = true;
        });
    }

    private SentenceOutlineEntry? SelectedEntry() =>
        CurrentOutline()?.Entries.FirstOrDefault(entry => entry.Id == selectedSentenceId);

    private MenuItem DeleteSelectionItem() =>
        WithShortcut(MenuAction(Ui.Text("删除所选"), () =>
        {
            DeleteSelectedSentences();
            return Task.CompletedTask;
        }, CanEditLayout), ShortcutAction.DeleteSentence);

    private ContextMenu CreateSentenceMenu(DocumentSession owner, SentenceOutlineEntry entry)
    {
        var menu = new ContextMenu();
        if (mergeSentenceIds.Count >= 2)
        {
            menu.Items.Add(WithShortcut(MenuAction(Ui.Format($"合并所选 {mergeSentenceIds.Count} 句"), () =>
            {
                MergeSpecificSentences([.. mergeSentenceIds]);
                return Task.CompletedTask;
            }, CanEditLayout), ShortcutAction.Merge));
            menu.Items.Add(DeleteSelectionItem());
            menu.Items.Add(MenuAction(Ui.Text("清空多选"), () =>
            {
                CancelMergeClicked(null, new RoutedEventArgs());
                return Task.CompletedTask;
            }));
            menu.Items.Add(new Separator());
        }
        else if (selectedSentenceId is { } activeId && activeId != entry.Id && CanEditLayout)
        {
            menu.Items.Add(WithShortcut(MenuAction(Ui.Text("与当前选中句直接合并"), () =>
            {
                MergeSpecificSentences([activeId, entry.Id]);
                return Task.CompletedTask;
            }, CanEditLayout), ShortcutAction.Merge));
            menu.Items.Add(new Separator());
        }

        menu.Items.Add(MenuAction(Ui.Text("定位并编辑"), () => NavigateSentence(entry, entry.Page, expand: true)));
        menu.Items.Add(WithShortcut(MenuAction(Ui.Text("复制原文"), async () =>
        {
            if (Clipboard is { } clipboard)
                await clipboard.SetTextAsync(owner.GetSentenceEdit(entry)?.OriginalText ?? entry.Text);
        }), ShortcutAction.CopyOriginal));
        menu.Items.Add(WithShortcut(MenuAction(Ui.Text("语言分析…"), () =>
        {
            OpenLanguageAnalysis(entry);
            return Task.CompletedTask;
        }), ShortcutAction.LanguageAnalysis));
        menu.Items.Add(MenuAction(assistantContextIds.Contains(entry.Id) ? Ui.Text("移出 AI 上下文") : Ui.Text("加入 AI 上下文"), () =>
        {
            ToggleAssistantContext(entry);
            return Task.CompletedTask;
        }));
        menu.Items.Add(MenuAction(Ui.Text("在 Pi Agent 中附上句子与选区"), () =>
        {
            OpenPiAgent(owner, null, entry);
            return Task.CompletedTask;
        }));
        menu.Items.Add(new Separator());
        menu.Items.Add(WithShortcut(MenuAction(Ui.Text("拆分句子…"), async () =>
        {
            SelectSentence(entry, expand: true);
            await ShowSplitSelectedSentence();
        }, CanEditLayout && mergeSentenceIds.Count < 2 && owner.GetSentenceEdit(entry)?.OriginalConfirmed == true), ShortcutAction.Split));
        bool inMulti = mergeSentenceIds.Contains(entry.Id);
        menu.Items.Add(MenuAction(inMulti ? Ui.Text("移出多选") : Ui.Text("加入多选"), () =>
        {
            ToggleMergeSentence(entry, seedWithActive: true);
            return Task.CompletedTask;
        }, CanEditLayout));
        bool marked = owner.GetSentenceEdit(entry)?.Tags?.Contains(ReviewTag, StringComparer.OrdinalIgnoreCase) == true;
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuAction(Ui.Text("加入术语库…"), () =>
        {
            string source = (owner.GetSentenceEdit(entry)?.OriginalText ?? entry.Text).Trim();
            if (source.Length > 60)
                source = source[..60];
            OpenTerminologyWorkbench(prefillSource: source);
            return Task.CompletedTask;
        }));
        menu.Items.Add(WithShortcut(MenuAction(marked ? Ui.Text("取消待复查") : Ui.Text("标为待复查"), () =>
        {
            ToggleReviewTag(owner, entry);
            return Task.CompletedTask;
        }), ShortcutAction.ReviewTag));
        if (mergeSentenceIds.Count < 2)
            menu.Items.Add(WithShortcut(MenuAction(Ui.Text("删除条目"), () =>
            {
                SetOutlineDeletion(owner, entry, deleted: true);
                return Task.CompletedTask;
            }, CanEditLayout), ShortcutAction.DeleteSentence));
        return menu;
    }

    private MenuItem WithShortcut(MenuItem item, ShortcutAction action)
    {
        ReaderChord chord = Chord(action);
        if (chord.IsBound)
            item.InputGesture = new KeyGesture(chord.Key, chord.Modifiers);
        return item;
    }

    private static MenuItem MenuAction(string title, Func<Task> action, bool enabled = true)
    {
        var item = new MenuItem { Header = title, IsEnabled = enabled };
        item.Click += async (_, _) => await action();
        return item;
    }
}
