using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private IReadOnlyList<ProjectSearchHit> searchHits = [];
    private int searchIndex = -1;
    private DocumentSession? searchOwner;
    private ProjectSearchQuery SearchQuery => new(FindInput.Text ?? "", SearchScope.SelectedIndex switch
    {
        1 => SearchField.Original, 2 => SearchField.Translation, _ => SearchField.Both
    }, SearchCase.IsChecked == true, SearchRegex.IsChecked == true);

    private void QuickFindClicked(object? sender, RoutedEventArgs e) => OpenFindReplace();

    private void OpenFindReplace()
    {
        if (!FindReplaceBar.IsVisible)
        {
            FindReplaceBar.IsVisible = true;
            MaterialMotion.SlideReveal(FindReplaceBar, dx: 0, dy: -10, durationMs: 155);
        }
        RefreshSearch();
        FindInput.Focus();
        FindInput.SelectAll();
    }

    private void CloseSearchClicked(object? sender, RoutedEventArgs e)
    {
        FindReplaceBar.IsVisible = false;
        PageCanvas.Focus();
    }

    private void SearchChanged(object? sender, TextChangedEventArgs e) => RefreshSearch();
    private void SearchOptionsChanged(object? sender, RoutedEventArgs e) => RefreshSearch();

    private void RefreshSearch()
    {
        if (FindReplaceBar?.IsVisible != true) return;
        searchOwner = session;
        searchIndex = -1;
        searchHits = [];
        try
        {
            if (session is not null && !string.IsNullOrEmpty(FindInput.Text)) searchHits = session.SearchSentences(SearchQuery);
            SearchCount.Text = searchHits.Count == 0 ? Ui.Text("无匹配") : $"0 / {searchHits.Count}";
        }
        catch (ArgumentException) { SearchCount.Text = Ui.Text("查找表达式无效或匹配超时。"); }
        catch (RegexMatchTimeoutException) { SearchCount.Text = Ui.Text("查找表达式无效或匹配超时。"); }
    }

    private async Task MoveSearch(int direction)
    {
        if (busyWithFile || closing) return;
        ProjectSearchHit? previous = ReferenceEquals(searchOwner, session) && searchIndex >= 0
            ? searchHits[searchIndex] : null;
        RefreshSearch();
        if (previous is not null)
            searchIndex = searchHits.ToList().FindIndex(hit => hit.SentenceId == previous.SentenceId &&
                hit.Page == previous.Page && hit.Field == previous.Field);
        if (searchHits.Count == 0) return;
        searchIndex = searchIndex < 0 ? (direction > 0 ? 0 : searchHits.Count - 1) :
            (searchIndex + direction + searchHits.Count) % searchHits.Count;
        var hit = searchHits[searchIndex];
        SearchCount.Text = $"{searchIndex + 1} / {searchHits.Count}";
        await NavigateSentence(hit.Entry, hit.Page, expand: true);
    }

    private async void PreviousHitClicked(object? sender, RoutedEventArgs e) => await MoveSearch(-1);
    private async void NextHitClicked(object? sender, RoutedEventArgs e) => await MoveSearch(1);
    private async void FindBarKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; CloseSearchClicked(sender, e); }
        else if (e.Key == Key.Enter) { e.Handled = true; await MoveSearch(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1); }
    }

    private void ReplaceHitClicked(object? sender, RoutedEventArgs e)
    {
        if (session is null || busyWithFile || closing) return;
        if (!ReferenceEquals(searchOwner, session)) { RefreshSearch(); return; }
        if (searchIndex < 0 || searchIndex >= searchHits.Count) return;
        var hit = searchHits[searchIndex];
        ReplaceSearch(() => session.ReplaceInSentence(hit.Entry, hit.Field, SearchQuery, ReplaceInput.Text ?? ""));
    }

    private void ReplaceAllClicked(object? sender, RoutedEventArgs e)
    {
        if (session is null || busyWithFile || closing || searchHits.Count == 0) return;
        if (!ReferenceEquals(searchOwner, session)) { RefreshSearch(); return; }
        ReplaceSearch(() => session.ReplaceAll(SearchQuery, ReplaceInput.Text ?? ""));
    }

    private void ReplaceSearch(Func<ProjectReplaceResult> replace)
    {
        try { FinishReplace(replace()); }
        catch (ArgumentException) { SearchCount.Text = Ui.Text("查找或替换表达式无效，或匹配超时。"); }
    }

    private void FinishReplace(ProjectReplaceResult result)
    {
        outlineDirty = true;
        InvalidatePageNavigator();
        RefreshSentenceOutline();
        SetControls();
        RefreshSearch();
        StatusText.Text = Ui.Format($"已替换 {result.ReplacedSentences} 句中的 {result.ReplacedOccurrences} 处匹配。");
    }
}
