using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Primitives;
using ProEdit.Ribbon;
using ProEdit.Ribbon.Avalonia;
using ProEdit.Word.Avalonia;

namespace TranslateAssistant.Desktop.Typesetting;

internal sealed partial class WordEditor
{
    internal Func<string, bool, Task<string?>>? AssistSelection { get; set; }
    internal Func<bool>? CanAssist { get; set; }

    private void InstallContextMenu(RibbonControl ribbon, Func<ShortcutAction, ReaderChord>? chord)
    {
        var menu = new ContextMenu { Classes = { "wordMenu" }, MinWidth = 228, VerticalOffset = 8, HorizontalOffset = 4 };
        view.ContextMenu = menu;
        // ProEdit handles secondary presses as text selection and captures the pointer.
        // Intercept the press only. Avalonia opens the menu on release or the menu key.
        view.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(view).Properties.PointerUpdateKind != PointerUpdateKind.RightButtonPressed) return;
            e.Handled = true;
            view.Focus();
            PositionForMenu(e.GetPosition(view));
        }, RoutingStrategies.Tunnel);
        menu.Opening += (_, _) =>
        {
            ribbon.RefreshState();
            PopulateMenu(menu, ribbon, chord);
        };
        menu.Opened += (_, _) => MaterialMotion.Reveal(menu);
    }

    private IEditorMutableSession? ActiveSession =>
        view.TryGetService<IEditorBatchEdit>(out var batch) ? batch as IEditorMutableSession : null;

    private void PositionForMenu(Point point)
    {
        var session = ActiveSession;
        // A body hit test would end an active header, footer or shape text session.
        if (view.IsHeaderFooterEditing || session is null || !ReferenceEquals(session.Document, view.Document)) return;

        var selection = view.Selection;
        var ranges = view.SelectionRanges.ToArray();
        view.SetCaretFromViewPoint(point);
        if (session.SelectedFloatingObjectId.HasValue || selection.IsEmpty || !view.IsTextHitAtViewPoint(point)) return;
        var hit = view.Caret;
        if (!ranges.Append(selection).Any(range => !range.IsEmpty &&
            (range.Contains(hit) || range.Normalize().End.Equals(hit)))) return;

        session.SetSelection(selection);
        foreach (var range in ranges)
            if (!range.Equals(selection)) session.SetSelection(range, SelectionUpdateMode.Add);
    }

    private void PopulateMenu(ContextMenu menu, RibbonControl ribbon, Func<ShortcutAction, ReaderChord>? chord)
    {
        menu.Items.Clear();
        var tabs = ribbon.Model!.Tabs;
        var groups = tabs.SelectMany(t => t.Groups).ToList();
        var commands = groups.SelectMany(g => g.Controls).ToList();
        foreach (var command in commands.ToArray())
        {
            var sub = command switch
            {
                RibbonSplitButton split => split.Menu,
                RibbonDropdownButton dropdown => dropdown.Menu,
                _ => null
            };
            if (sub != null) commands.AddRange(sub.Items.OfType<RibbonMenuItem>());
        }

        bool floating = ActiveSession?.SelectedFloatingObjectId.HasValue == true;
        bool selected = floating || !view.Selection.IsEmpty || ActiveSession is { Selection.IsEmpty: false };
        var modifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

        MenuItem Item(string id, string label, string? icon, bool enabled, Func<ValueTask> run, Key key = Key.None)
        {
            var gesture = ToolbarAction(id) is { } action && chord != null
                ? chord(action) : new ReaderChord(key, modifier);
            var item = new MenuItem
            {
                Header = label, Tag = id, IsEnabled = enabled,
                Icon = icon is null ? null : WordRibbonStyle.Glyph(icon, 18),
                InputGesture = gesture.IsBound ? new KeyGesture(gesture.Key, gesture.Modifiers) : null
            };
            item.Click += (_, _) =>
            {
                // Let the popup finish returning focus before opening a modal dialog.
                Dispatcher.UIThread.Post(async () =>
                {
                    if (TopLevel.GetTopLevel(view) is not Window owner) return;
                    try
                    {
                        view.Focus();
                        await run();
                        ribbon.RefreshState();
                    }
                    catch (Exception error)
                    {
                        if (owner.IsVisible) await MainWindow.WordError(owner, error);
                    }
                });
            };
            return item;
        }

        void Add(string id, Key key = Key.None, string? label = null, string? icon = null,
            bool enabled = true, MenuItem? parent = null)
        {
            var control = commands.FirstOrDefault(c => c.Id == id);
            Func<ValueTask>? run = control switch
            {
                RibbonButton button => button.ExecuteAsync,
                RibbonSplitButton split => split.ExecutePrimaryAsync,
                RibbonMenuItem entry => entry.ExecuteAsync,
                _ => null
            };
            if (control is not { IsVisible: true } || run is null) return;
            var item = Item(id, WordLanguage.Text(label ?? control.Label), icon ?? control.IconKey,
                enabled && control.IsEnabled, run, key);
            if (parent is null) menu.Items.Add(item);
            else parent.Items.Add(item);
        }

        void Dialog(string id, string icon)
        {
            var group = groups.FirstOrDefault(g => g.Launcher?.Id == id);
            if (group?.Launcher is not { } launcher) return;
            menu.Items.Add(Item(id, WordLanguage.Text(group.Header) + "…", icon, launcher.IsEnabled, launcher.ExecuteAsync));
        }

        Add("cut", Key.X, enabled: selected && !view.IsReadOnly);
        Add("copy", Key.C, enabled: selected);
        Add("paste", Key.V, enabled: !view.IsReadOnly);
        Add("paste-text-only", icon: "RibbonIcon.Text", enabled: !view.IsReadOnly);
        menu.Items.Add(new Separator());
        if (floating)
        {
            var wrap = new MenuItem { Header = WordLanguage.Text("Wrap Text"), Icon = WordRibbonStyle.Glyph("WordCommand.arrange-wrap", 18) };
            foreach (string kind in new[] { "square", "tight", "through", "top-bottom", "behind", "front" })
                Add("arrange-wrap-" + kind, parent: wrap);
            menu.Items.Add(wrap);
            Add("arrange-bring-forward-split", icon: "WordCommand.arrange-bring-forward-split");
            Add("arrange-send-backward-split", icon: "WordCommand.arrange-send-backward-split");
        }
        else
        {
            // ProEdit's contextual tabs may still reference the session before LoadDocument.
            // Resolve the table and its command router from the current document.
            if (view.TryGetService<ITableSelectionSnapshotProvider>(out var tables) &&
                tables.TryGetSnapshot(out var table) && view.TryGetService<IEditorCommandRouter>(out var router))
            {
                const string properties = EditorTableCommandIds.Layout.PropertiesApply;
                menu.Items.Add(Item("table-properties", WordLanguage.Text("Table Properties") + "…",
                    "RibbonIcon.Table", !view.IsReadOnly && router.CanExecute(properties),
                    () => TableProperties(table, router)));
                var insert = new MenuItem { Header = WordLanguage.Text("Insert"), Icon = WordRibbonStyle.Glyph("RibbonIcon.Table", 18) };
                void Insert(string label, string command)
                {
                    insert.Items.Add(Item(command, WordLanguage.Text(label), null,
                        !view.IsReadOnly && router.CanExecute(command), async () => { await router.ExecuteAsync(command); }));
                }
                Insert("Insert Above", EditorTableCommandIds.Rows.InsertAbove);
                Insert("Insert Below", EditorTableCommandIds.Rows.InsertBelow);
                Insert("Insert Left", EditorTableCommandIds.Columns.InsertLeft);
                Insert("Insert Right", EditorTableCommandIds.Columns.InsertRight);
                menu.Items.Add(insert);
                menu.Items.Add(new Separator());
            }
            Dialog("font-launcher", "RibbonIcon.FontFamily");
            Dialog("paragraph-launcher", "RibbonIcon.Invisibles");
            Dialog("styles-launcher", "RibbonIcon.Styles");
            Add("font-clear");
            menu.Items.Add(new Separator());
            Add("insert-hyperlink");
            Add("review-new-comment");
            if (selected && !view.IsReadOnly && CanAssist?.Invoke() == true && AssistSelection != null &&
                view.TryGetService<ISelectionTextService>(out var service) &&
                service.TryGetSelectionText(out var source) && !string.IsNullOrWhiteSpace(source) &&
                !source.Contains(DocumentConstants.ObjectReplacementChar) && view.SelectionRanges.Count <= 1)
            {
                menu.Items.Add(new Separator());
                menu.Items.Add(Item("assist-translate", Ui.Text("辅助翻译"), "RibbonIcon.Text", true, () => Assist(false)));
                menu.Items.Add(Item("assist-polish", WordLanguage.Text("Polish Writing"), "RibbonIcon.FormatPainter", true, () => Assist(true)));
                async ValueTask Assist(bool polish)
                {
                    var original = ActiveSession;
                    var range = original?.Selection;
                    var version = Version;
                    var result = await AssistSelection(source, polish);
                    if (result != null && Version == version && !view.IsReadOnly && original != null && ReferenceEquals(original, ActiveSession) &&
                        original.Selection.Equals(range) && service.TryGetSelectionText(out var current) && current == source)
                        InsertText(result);
                }
            }
        }
        menu.Items.Add(new Separator());
        Add("edit-select-all", Key.A, icon: "RibbonIcon.Select");
        Add("undo", Key.Z);
        Add("redo", Key.Y);
    }

    private async ValueTask TableProperties(EditorTableSelectionSnapshot table, IEditorCommandRouter router)
    {
        if (Control.OwnerWindow is not { } owner) return;
        var props = table.Table.Properties;
        var row = table.Table.Rows[table.RowIndex].Properties;
        var cell = view.Document.GetParagraphLocation(view.Caret.ParagraphIndex).Cell;
        const float points = 72f / 96f;
        static float? Measure(float? value, TableWidthUnit? unit) => unit switch
        {
            TableWidthUnit.Pct => value,
            TableWidthUnit.Auto => null,
            _ => value * points
        };
        var state = new TablePropertiesDialogState(
            props.Alignment, Measure(props.Width, props.WidthUnit), props.WidthUnit,
            Measure(props.Indent, props.IndentUnit), props.IndentUnit, props.LayoutMode,
            Measure(props.CellSpacing, props.CellSpacingUnit), props.CellSpacingUnit,
            props.CellPadding is { } m ? new DocThickness(m.Left * points, m.Top * points, m.Right * points, m.Bottom * points) : null,
            table.Layout?.RowHeights.ElementAtOrDefault(table.RowIndex) * points, row.HeightRule,
            !row.CantSplit, row.RepeatOnEachPage,
            table.Layout?.ColumnWidths.ElementAtOrDefault(table.ColumnIndex) * points, cell?.Properties.VerticalAlignment);
        var result = await new TablePropertiesDialog(state).ShowDialog<EditorTablePropertiesDialogOptions?>(owner);
        if (result.HasValue && view.TryGetService<IEditorCommandRouter>(out var current) && ReferenceEquals(current, router))
            await router.ExecuteAsync(EditorTableCommandIds.Layout.PropertiesApply, result.Value);
    }
}
