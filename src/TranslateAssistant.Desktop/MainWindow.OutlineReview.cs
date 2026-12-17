using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using TranslateAssistant.Core;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private const string ReviewTag = "待复查";
    private static readonly OutlineFilter PageOutlineFilter = new(OutlineScope.Page, Ui.Text("本页"));
    private static readonly OutlineFilter TaggedOutlineFilter = new(OutlineScope.Tagged, Ui.Text("有标签"));
    private static readonly OutlineFilter DeletedOutlineFilter = new(OutlineScope.Deleted, Ui.Text("已删除"));
    private OutlineFilter outlineFilter = PageOutlineFilter;
    private OutlineFilter[] outlineFilters = [];
    private readonly HashSet<string> savedOutlineEntries = new(StringComparer.Ordinal);
    private bool updatingOutlineFilters;
    private TextBox? tagInput;
    private bool IsEditingTag => tagInput?.IsKeyboardFocusWithin == true;

    private void RefreshOutlineFilters()
    {
        var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ReviewTag };
        if (session?.State.SentenceEdits is { } edits)
            foreach (SentenceEdit edit in edits.Values)
                if (!edit.IsDeleted && edit.Tags is { } labels)
                    tags.UnionWith(labels);
        if (outlineFilter.Tag is { } selectedTag)
            tags.Add(selectedTag);
        OutlineFilter[] filters = [PageOutlineFilter, TaggedOutlineFilter,
            .. tags.OrderBy(tag => tag == ReviewTag ? 0 : 1).ThenBy(tag => tag, StringComparer.CurrentCulture)
                .Select(tag => new OutlineFilter(OutlineScope.Tag, DisplayTag(tag), tag)),
            DeletedOutlineFilter];
        updatingOutlineFilters = true;
        try
        {
            if (!outlineFilters.SequenceEqual(filters))
            {
                outlineFilters = filters;
                OutlineScopePicker.ItemsSource = filters;
            }
            OutlineScopePicker.SelectedItem = outlineFilters.FirstOrDefault(filter => filter.Scope == outlineFilter.Scope &&
                string.Equals(filter.Tag, outlineFilter.Tag, StringComparison.OrdinalIgnoreCase));
            OutlineScopePicker.IsEnabled = session is not null;
        }
        finally
        {
            updatingOutlineFilters = false;
        }
    }

    private void OutlineScopeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (updatingOutlineFilters || session is null || OutlineScopePicker.SelectedItem is not OutlineFilter filter ||
            outlineFilter == filter)
            return;
        outlineFilter = filter;
        ClearSelection();
        RefreshSentenceOutline();
        OutlineScroll.Offset = default;
    }

    private bool MatchesOutlineFilter(SentenceEdit? edit) => outlineFilter.Scope switch
    {
        OutlineScope.Tagged => edit is { IsDeleted: false, Tags.Count: > 0 },
        OutlineScope.Tag => edit is { IsDeleted: false, Tags: { } tags } &&
            tags.Contains(outlineFilter.Tag!, StringComparer.OrdinalIgnoreCase),
        OutlineScope.Deleted => edit?.IsDeleted == true,
        _ => true
    };

    private IReadOnlyList<SentenceOutlineEntry> FilteredOutlineEntries(SentenceOutline? index)
    {
        savedOutlineEntries.Clear();
        if (session is not { } owner)
            return [];
        if (outlineFilter.Scope == OutlineScope.Deleted)
            index = unfilteredSentenceOutline ??= owner.CreateSentenceOutline(includeDeleted: true);
        if (index is null || owner.State.SentenceEdits is not { } edits)
            return [];
        int[] pages = edits.Values.Where(MatchesOutlineFilter).Select(edit => edit.Page).Distinct().Order().ToArray();
        if (pages.Length == 0)
            return [];
        SentenceOutlineEntry[] savedEntries = owner.GetOrphanedReviewEntries(index)
            .Where(entry => MatchesOutlineFilter(owner.GetSentenceEdit(entry))).ToArray();
        savedOutlineEntries.UnionWith(savedEntries.Select(entry => entry.Id));
        return pages.SelectMany(index.GetPage).Where(entry => MatchesOutlineFilter(owner.GetSentenceEdit(entry)))
            .Concat(savedEntries).OrderBy(entry => entry.Page).ToArray();
    }

    private Control MakeDeletedOutlineRow(DocumentSession owner, SentenceOutlineEntry entry)
    {
        var text = new TextBlock
        {
            Text = owner.GetSentenceEdit(entry)?.OriginalText ?? entry.Text,
            TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis,
            Classes = { "outlineSummary" }
        };
        var description = new StackPanel
        {
            Spacing = 3, Margin = new Thickness(9, 6, 3, 6),
            Children = { text, new TextBlock { Text = Ui.Format($"第 {entry.Page + 1} 页"), Classes = { "outlineMeta" } } }
        };
        var restore = ReviewButton(Ui.Text("恢复"));
        restore.Click += (_, _) => SetOutlineDeletion(owner, entry, deleted: false);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { description, restore } };
        Grid.SetColumn(restore, 1);
        return new Border { Classes = { "outlineRow" }, Child = row };
    }

    private Control MakeSavedOutlineRow(DocumentSession owner, SentenceOutlineEntry entry)
    {
        SentenceEdit? edit = owner.GetSentenceEdit(entry);
        var title = new StackPanel
        {
            Spacing = 3,
            Children =
            {
                new TextBlock { Text = edit?.OriginalText ?? entry.Text, Classes = { "outlineSummary" },
                    TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = Ui.Format($"定位到第 {entry.Page + 1} 页 · 之前标记的位置"), Classes = { "outlineMeta" } }
            }
        };
        var locate = new Button
        {
            Content = title, Classes = { "quiet", "outlineLocate" }, Padding = new Thickness(9, 6),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(locate, Ui.Format($"定位到第 {entry.Page + 1} 页的已标记位置"));
        locate.Click += async (_, _) =>
        {
            if (CurrentPage != entry.Page)
                await GoTo(entry.Page);
            if (!ReferenceEquals(session, owner) || CurrentPage != entry.Page)
                return;
            ClearSentenceSelection();
            highlight = entry.Locations[0].Regions;
            PageCanvas.ShowOverlays(CurrentAnnotations, highlight);
            PageRect bounds = highlight[0].Bounds;
            RevealPagePoint(new PagePoint((bounds.X + bounds.Right) / 2, (bounds.Y + bounds.Bottom) / 2));
        };
        var row = new StackPanel { Children = { locate } };
        if (edit?.Tags is { Count: > 0 } tags)
            row.Children.Add(MakeTagRemovalButtons(tags, updated =>
            {
                if (!ReferenceEquals(session, owner) || busyWithFile || closing)
                    return;
                owner.SetSentenceTags(entry, updated);
                SetControls();
                RefreshSentenceOutline();
            }));
        return new Border { Classes = { "outlineRow" }, Child = row };
    }

    private Control MakeOutlineReviewActions(DocumentSession owner, SentenceOutlineEntry entry, SentenceEdit? edit)
    {
        IReadOnlyList<string> tags = edit?.Tags ?? [];
        var input = tagInput = new TextBox
        {
            Classes = { "outlineInput" }, PlaceholderText = Ui.Text("新标签"), MaxLength = 32, MinHeight = 28,
            Padding = new Thickness(7, 4), FontSize = 12
        };
        AutomationProperties.SetName(input, Ui.Text("新标签"));
        input.LostFocus += (_, _) => RefreshAfterEditorLosesFocus();
        var add = ReviewButton(Ui.Text("添加"));
        add.IsEnabled = false;
        input.TextChanged += (_, _) => add.IsEnabled = !string.IsNullOrWhiteSpace(input.Text);
        add.Click += (_, _) => AddTag();
        input.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter)
                return;
            e.Handled = true;
            AddTag();
        };
        var inputRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 4, Children = { input, add } };
        Grid.SetColumn(add, 1);

        bool needsReview = tags.Contains(ReviewTag, StringComparer.OrdinalIgnoreCase);
        var quickTag = ReviewButton(needsReview ? Ui.Text("取消待复查") : Ui.Text("标为待复查"));
        quickTag.Click += (_, _) => ToggleReviewTag(owner, entry);
        var delete = ReviewButton(Ui.Text("删除条目"));
        delete.Foreground = OutlineDifference;
        delete.Click += (_, _) => SetOutlineDeletion(owner, entry, deleted: true);
        var actions = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { quickTag, delete } };
        Grid.SetColumn(delete, 1);

        var section = new StackPanel { Spacing = 5 };
        if (tags.Count > 0)
            section.Children.Add(MakeTagRemovalButtons(tags, ChangeTags));
        section.Children.Add(inputRow);
        section.Children.Add(actions);
        return section;

        void AddTag()
        {
            string? tag = input.Text?.Trim();
            if (string.IsNullOrEmpty(tag) || tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
                return;
            ChangeTags([.. tags, tag]);
        }

        void ChangeTags(IReadOnlyList<string> updated) => UpdateSentenceTags(owner, entry, updated);
    }

    private void ToggleReviewTag(DocumentSession owner, SentenceOutlineEntry entry)
    {
        IReadOnlyList<string> tags = owner.GetSentenceEdit(entry)?.Tags ?? [];
        UpdateSentenceTags(owner, entry, tags.Contains(ReviewTag, StringComparer.OrdinalIgnoreCase)
            ? tags.Where(tag => !tag.Equals(ReviewTag, StringComparison.OrdinalIgnoreCase)).ToArray()
            : [.. tags, ReviewTag]);
    }

    private void UpdateSentenceTags(DocumentSession owner, SentenceOutlineEntry entry, IReadOnlyList<string> updated)
    {
        if (!ReferenceEquals(session, owner) || busyWithFile || closing)
            return;
        owner.SetSentenceTags(entry, updated);
        if (!MatchesOutlineFilter(owner.GetSentenceEdit(entry)))
            ClearSelection();
        SetControls();
        RefreshSentenceOutline(entry.Id);
    }

    private static WrapPanel MakeTagRemovalButtons(IReadOnlyList<string> tags, Action<IReadOnlyList<string>> change)
    {
        var chips = new WrapPanel();
        foreach (string tag in tags)
        {
            string label = DisplayTag(tag);
            var remove = ReviewButton($"{label} ×");
            remove.MaxWidth = 240;
            remove.Margin = new Thickness(0, 0, 4, 4);
            AutomationProperties.SetName(remove, Ui.Format($"移除标签 {label}"));
            ToolTip.SetTip(remove, Ui.Format($"移除标签 {label}"));
            remove.Click += (_, _) => change(tags.Where(label => label != tag).ToArray());
            chips.Children.Add(remove);
        }
        return chips;
    }

    private static string DisplayTag(string tag) => tag == ReviewTag ? Ui.Text(ReviewTag) : tag;

    private void SetOutlineDeletion(DocumentSession owner, SentenceOutlineEntry entry, bool deleted)
    {
        if (!ReferenceEquals(session, owner) || busyWithFile || closing)
            return;
        owner.SetSentenceDeleted(entry, deleted);
        FinishDeletion(deleted);
    }

    private void DeleteSelectedSentences()
    {
        if (!CanEditLayout || session is not { } owner || mergeSentenceIds.Count == 0 ||
            CurrentOutline() is not { } outline)
            return;
        var entries = outline.Entries.Where(e => mergeSentenceIds.Contains(e.Id)).ToArray();
        if (entries.Length == 0)
            return;
        owner.DeleteSentences(entries);
        FinishDeletion(true);
    }

    private void FinishDeletion(bool deleted)
    {
        ResetMergeSelection();
        outlineDirty = true;
        InvalidatePageNavigator();
        ClearSelection();
        StatusText.Text = deleted ? Ui.Text("条目已删除，可从「已删除」恢复") : Ui.Text("条目已恢复");
        SetControls();
        RefreshSentenceOutline();
    }

    private static WrapPanel ShowOutlineTags(IEnumerable<string> tags)
    {
        var chips = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
        foreach (string tag in tags)
            chips.Children.Add(new Border
            {
                Background = AnnotationIconBackground, CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 2), Margin = new Thickness(0, 0, 4, 3),
                Child = new TextBlock { Text = tag, FontSize = 10, Foreground = AnnotationIconForeground,
                    MaxWidth = 222, TextTrimming = TextTrimming.CharacterEllipsis }
            });
        return chips;
    }

    private static Button ReviewButton(string label) => new()
    {
        Classes = { "secondary" }, Content = label, FontSize = 11, Padding = new Thickness(7, 4),
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center
    };

    private enum OutlineScope { Page, Tagged, Tag, Deleted }

    private sealed record OutlineFilter(OutlineScope Scope, string Label, string? Tag = null)
    {
        public override string ToString() => Label;
    }
}
