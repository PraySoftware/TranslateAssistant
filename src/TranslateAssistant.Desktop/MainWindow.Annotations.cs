using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using TranslateAssistant.Core;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private static IBrush MutedText => App.Brush("ReaderMuted");
    private static IBrush AnnotationBackground => App.Brush("ReaderInset");
    private static IBrush AnnotationIconBackground => App.Brush("ReaderSelected");
    private static IBrush AnnotationIconForeground => App.Brush("ReaderAccent");

    private async void AddOrEditText(PagePoint point) => await EditText(point, PageCanvas.FindText(point));

    private async Task EditText(PagePoint point, TextAnnotation? existing)
    {
        if (session is not { } owner || busyWithFile)
            return;
        int page = CurrentPage;
        var input = new TextBox
        {
            Text = existing?.Text,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 136,
            VerticalContentAlignment = VerticalAlignment.Top,
            PlaceholderText = Ui.Text("输入批注内容")
        };
        var cancel = new Button { Content = Ui.Text("取消") };
        var save = new Button { Content = Ui.Text("完成"), Classes = { "primary" } };
        Window dialog = MakeDialog(existing is null ? Ui.Text("添加文本批注") : Ui.Text("编辑文本批注"), input, cancel, save);
        cancel.Click += (_, _) => dialog.Close();
        save.Click += (_, _) => dialog.Close(input.Text?.Trim());
        dialog.Opened += (_, _) => input.Focus();
        string? result = await dialog.ShowDialog<string?>(this);
        if (string.IsNullOrWhiteSpace(result) || !ReferenceEquals(owner, session))
            return;

        PageAnnotations annotations = owner.State.Annotations.GetValueOrDefault(page, PageAnnotations.Empty);
        TextAnnotation[] text = existing is null ?
            [.. annotations.Text, new TextAnnotation(Guid.NewGuid(), point, result)] :
            [.. annotations.Text.Select(item => item.Id == existing.Id ? item with { Text = result } : item)];
        owner.SetAnnotations(page, annotations with { Text = text });
        RefreshAnnotations();
    }

    private void AddInk(PagePoint[] points)
    {
        if (session is not { } owner || busyWithFile)
            return;
        var annotations = CurrentAnnotations;
        owner.SetAnnotations(CurrentPage, annotations with { Ink = [.. annotations.Ink, new InkAnnotation(Guid.NewGuid(), points)] });
        RefreshAnnotations();
    }

    private void RemoveAnnotation(Guid id)
    {
        if (session is not { } owner || busyWithFile)
            return;
        var current = CurrentAnnotations;
        owner.SetAnnotations(CurrentPage, new PageAnnotations(
            [.. current.Text.Where(item => item.Id != id)], [.. current.Ink.Where(item => item.Id != id)]));
        RefreshAnnotations();
    }

    private void RefreshAnnotations()
    {
        InvalidatePageNavigator();
        var annotations = CurrentAnnotations;
        PageCanvas.ShowOverlays(annotations, highlight);
        ListAnnotations(annotations);
        SetControls();
    }

    private void ListAnnotations(PageAnnotations annotations)
    {
        AnnotationList.Children.Clear();
        int count = annotations.Text.Length + annotations.Ink.Length;
        AnnotationCount.Text = count > 0 ? count.ToString() : null;
        if (count == 0)
        {
            AnnotationList.Children.Add(new TextBlock { Text = Ui.Text("本页暂无批注"), Foreground = MutedText, Margin = new Thickness(0, 5) });
            return;
        }

        foreach (TextAnnotation text in annotations.Text)
        {
            var edit = new Button { Content = Ui.Text("编辑"), Classes = { "quiet" }, Padding = new Thickness(6, 4) };
            edit.Click += async (_, _) => await EditText(text.Anchor, text);
            AddRow(text.Text, text.Id, text.Anchor, edit);
        }
        for (int index = 0; index < annotations.Ink.Length; index++)
        {
            InkAnnotation ink = annotations.Ink[index];
            AddRow(Ui.Format($"笔迹 {index + 1}"), ink.Id, ink.Points[0], null);
        }
    }

    private void AddRow(string label, Guid id, PagePoint location, Button? edit)
    {
        var description = new TextBlock
        {
            Text = label.ReplaceLineEndings(" "), TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        var locate = new Button
        {
            Content = description, Classes = { "quiet" }, Padding = new Thickness(3, 4),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        locate.Click += (_, _) => RevealPagePoint(location);
        ToolTip.SetTip(locate, Ui.Format($"在页面中定位\n{label}"));
        var remove = new Button { Content = Ui.Text("删除"), Classes = { "quiet" }, Padding = new Thickness(6, 4) };
        remove.Click += (_, _) => RemoveAnnotation(id);
        var icon = new PathIcon { Data = this.FindResource(edit is null ? "PenIcon" : "TextIcon") as Geometry,
            Foreground = AnnotationIconForeground, Width = 13, Height = 13, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center };
        var marker = new Border { CornerRadius = new CornerRadius(7), Background = AnnotationIconBackground,
            Width = 27, Height = 27, VerticalAlignment = VerticalAlignment.Center, Child = icon };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), ColumnSpacing = 5 };
        row.Children.Add(marker);
        Grid.SetColumn(locate, 1);
        row.Children.Add(locate);
        if (edit is not null)
        {
            Grid.SetColumn(edit, 2);
            row.Children.Add(edit);
        }
        Grid.SetColumn(remove, 3);
        row.Children.Add(remove);
        AnnotationList.Children.Add(new Border { Background = AnnotationBackground, CornerRadius = new CornerRadius(9),
            Padding = new Thickness(8, 5), Child = row });
    }

    private void RevealPagePoint(PagePoint location)
    {
        var page = new Point(location.X * PageCanvas.Bounds.Width, location.Y * PageCanvas.Bounds.Height);
        Point? point = PageCanvas.TranslatePoint(page, PageScroll);
        if (point is { } target)
            PageScroll.Offset += target - new Point(PageScroll.Viewport.Width / 2, PageScroll.Viewport.Height / 2);
    }

    private async Task<bool> ConfirmLeave(Window? dialogOwner = null)
    {
        if (session?.IsDirty != true)
        {
            runningBatchTranslation?.Cancel();
            return true;
        }
        var cancel = new Button { Content = Ui.Text("取消") };
        var discard = new Button { Content = Ui.Text("放弃更改") };
        var save = new Button { Content = Ui.Text("保存工程"), Classes = { "primary" } };
        var explanation = new TextBlock { Text = Ui.Text("当前工程有未保存的更改。"), TextWrapping = TextWrapping.Wrap };
        Window dialog = MakeDialog(Ui.Text("保存更改"), explanation, cancel, discard, save);
        cancel.Click += (_, _) => dialog.Close(LeaveChoice.Cancel);
        discard.Click += (_, _) => dialog.Close(LeaveChoice.Discard);
        save.Click += (_, _) => dialog.Close(LeaveChoice.Save);
        LeaveChoice choice = await dialog.ShowDialog<LeaveChoice>(dialogOwner ?? this);
        if (choice == LeaveChoice.Cancel)
            return false;
        runningOcr?.Cancel();
        runningBatchTranslation?.Cancel();
        return choice == LeaveChoice.Discard || (choice == LeaveChoice.Save && await SaveProject(saveAs: false, dialogOwner));
    }

    internal static Window MakeDialog(string title, Control body, params Button[] buttons)
    {
        var buttonRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        foreach (Button button in buttons)
        {
            if (!button.Classes.Contains("primary"))
                button.Classes.Add("secondary");
            buttonRow.Children.Add(button);
        }
        var dialog = new Window
        {
            Classes = { "material" },
            Title = title,
            Width = 430,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Margin = new Thickness(18), Spacing = 16, Children = { body, buttonRow } }
        };
        dialog.KeyDown += (_, key) => { if (key.Key == Key.Escape) dialog.Close(); };
        return dialog;
    }

    private enum LeaveChoice { Cancel, Discard, Save }
}
