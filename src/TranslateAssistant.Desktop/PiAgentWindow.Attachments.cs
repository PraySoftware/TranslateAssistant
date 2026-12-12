using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using TranslateAssistant.Core;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Pdf;

namespace TranslateAssistant.Desktop;

public sealed partial class PiAgentWindow
{
    private const int AttachmentLimit = 6;
    private const int ImageByteLimit = 4_000_000;
    private readonly List<AgentAttachment> attachments = [];
    private bool addingAttachments;
    private string? attachmentNotice;

    private void InitializeRunControls()
    {
        AccessPicker.ItemsSource = new[] { Ui.Text("仅对话"), Ui.Text("只读工程"), Ui.Text("审核后修改") };
        AccessPicker.SelectedIndex = (int)AgentAccess.ProposeEdits;
        ScopePicker.ItemsSource = new[] { Ui.Text("当前页"), Ui.Text("整份工程") };
        ScopePicker.SelectedIndex = (int)AgentScope.CurrentPage;
        RefreshModels();
        UpdateEfforts("off");
        ModelPicker.SelectionChanged += (_, _) => UpdateEfforts((EffortPicker.SelectedItem as Effort)?.Value);
        AccessPicker.SelectionChanged += (_, _) => UpdateComposer();
        ToolTip.SetTip(AccessPicker, Ui.Text("仅对话：只发送对话和附件。只读：允许查询选定范围。审核后修改：可提出修改，由你勾选应用。"));
        ToolTip.SetTip(ScopePicker, Ui.Text("限定本轮可查询的工程范围。切换权限或页范围后，该轮只继续使用相同权限和范围的历史。"));
        ToolTip.SetTip(EffortPicker, Ui.Text("选择思考强度。更高强度会增加等待时间。"));
        ToolTip.SetTip(AttachButton, Ui.Text("图片、PDF 首页或 UTF-8 文本。发送时会把附件内容提交给 AI 服务。"));
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragEnterEvent, AttachmentDragOver, handledEventsToo: true);
        AddHandler(DragDrop.DragOverEvent, AttachmentDragOver, handledEventsToo: true);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => Composer.Classes.Set("dragging", false), handledEventsToo: true);
        AddHandler(DragDrop.DropEvent, AttachmentDrop, handledEventsToo: true);
    }

    private void UpdateEfforts(string? selected)
    {
        var efforts = new List<Effort> { new(Ui.Text("即时"), "off") };
        if (OrderedProviders().FirstOrDefault()?.Model != "deepseek-v4-pro")
            efforts.Add(new(Ui.Text("低 · 思考"), "low"));
        efforts.AddRange([new(Ui.Text("高 · 思考"), "high"), new(Ui.Text("最高 · 思考"), "max")]);
        EffortPicker.ItemsSource = efforts;
        EffortPicker.SelectedItem = efforts.Find(item => item.Value == selected) ??
            efforts.Find(item => item.Value == "high");
        UpdateComposer();
    }

    private sealed record ModelChoice(int Index, string Model, string Label)
    {
        public override string ToString() => Label;
    }

    private void RefreshModels()
    {
        var available = providers();
        var list = new List<ModelChoice> { new(-1, "", Ui.Text("按优先级")) };
        for (int i = 0; i < available.Length; i++)
        {
            var p = available[i];
            list.Add(new(i, p.Model, p.ToString()));
            if (p.Kind != ProviderKind.DeepSeek) continue;
            foreach (string id in new[] { "deepseek-flash", "deepseek-v4-pro" })
                if (id != p.Model) list.Add(new(i, id, p.Name + " · " + id));
        }
        if (ModelPicker.ItemsSource is List<ModelChoice> old && list.SequenceEqual(old)) return;
        ModelPicker.ItemsSource = list;
        ModelPicker.SelectedIndex = 0;
        ToolTip.SetTip(ModelPicker, string.Join(" → ", available.Select(p => p.Name)));
    }

    private AiProvider[] OrderedProviders()
    {
        var items = providers();
        if (ModelPicker.SelectedItem is not ModelChoice { Index: >= 0 } choice || choice.Index >= items.Length) return items;
        var chosen = items[choice.Index] with { Model = choice.Model };
        return [chosen, .. items.Where((_, i) => i != choice.Index)];
    }

    private AgentRunOptions ReadRunOptions(string model) => new(model,
        ((Effort?)EffortPicker.SelectedItem)?.Value ?? "off", (AgentAccess)AccessPicker.SelectedIndex,
        (AgentScope)ScopePicker.SelectedIndex);

    private async void AttachClicked(object? sender, RoutedEventArgs e)
    {
        try
        {
            await AddFiles(await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Ui.Text("添加 Pi Agent 附件"), AllowMultiple = true,
                FileTypeFilter = [new(Ui.Text("图片、PDF 和文本")) { Patterns =
                    ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.gif", "*.pdf", "*.txt", "*.md", "*.csv", "*.tsv", "*.json"] }]
            }));
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            attachmentNotice = error.Message;
            UpdateComposer();
        }
    }

    private void AttachmentDragOver(object? sender, DragEventArgs e)
    {
        if (!e.DataTransfer.Contains(DataFormat.File))
            return;
        bool canAttach = !closed && request is null && !addingAttachments && attachments.Count < AttachmentLimit;
        e.DragEffects = canAttach ? DragDropEffects.Copy : DragDropEffects.None;
        Composer.Classes.Set("dragging", canAttach);
        e.Handled = true;
    }

    private async void AttachmentDrop(object? sender, DragEventArgs e)
    {
        Composer.Classes.Set("dragging", false);
        if (!e.DataTransfer.Contains(DataFormat.File))
            return;
        e.Handled = true;
        e.DragEffects = DragDropEffects.None;
        if (closed || request is not null || addingAttachments || attachments.Count >= AttachmentLimit ||
            e.DataTransfer.TryGetFiles() is not { Length: > 0 } items)
            return;
        IStorageFile[] files = items.OfType<IStorageFile>().ToArray();
        if (files.Length != 0)
        {
            e.DragEffects = DragDropEffects.Copy;
            await AddFiles(files);
        }
    }

    private async Task AddFiles(IReadOnlyList<IStorageFile> files)
    {
        if (closed || addingAttachments || request is not null || files.Count == 0)
            return;
        addingAttachments = true;
        UpdateComposer();
        var errors = new List<string>();
        try
        {
            int free = AttachmentLimit - attachments.Count;
            foreach (IStorageFile file in files.Take(free))
            {
                try { attachments.Add(await ReadAttachment(file, owner.Lifetime)); }
                catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
                { errors.Add($"{file.Name}：{error.Message}"); }
            }
            if (files.Count > free)
                errors.Add(Ui.Text("每轮最多添加 6 份附件。"));
            attachmentNotice = errors.Count == 0 ? null : string.Join("  ", errors);
        }
        catch (OperationCanceledException) when (owner.Lifetime.IsCancellationRequested) { }
        finally
        {
            foreach (IStorageFile file in files)
                file.Dispose();
            addingAttachments = false;
            RenderAttachments();
            UpdateComposer();
        }
    }

    internal async Task AttachPageRegionsAsync(string name, IReadOnlyList<SentenceLocation> regions)
    {
        if (addingAttachments || closed || request is not null)
            return;
        addingAttachments = true;
        UpdateComposer();
        try
        {
            int free = AttachmentLimit - attachments.Count;
            var selected = regions.SelectMany(item => item.Regions.Select(region =>
                new SentenceLocation(item.Page, [region]))).Take(free + 1).ToArray();
            var images = await MainWindow.CaptureAssistantImages(owner.Document, selected.Take(free).ToArray(), owner.Lifetime);
            attachments.AddRange(images.Where(item => item.Png.Length <= ImageByteLimit)
                .Select((item, index) => new AgentAttachment(Ui.Format($"{name} · 图 {index + 1}"), MimeType: "image/png", Data: item.Png)));
            attachmentNotice = selected.Length > free || images.Any(item => item.Png.Length > ImageByteLimit)
                ? Ui.Text("仅接收最多 6 张、每张不超过 4 MB 的图片。") : images.Length == 0 ? Ui.Text("没有可以加入的选区图像。") : null;
        }
        catch (OperationCanceledException) when (owner.Lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidOperationException or ArgumentException)
        { attachmentNotice = error.Message; }
        finally
        {
            addingAttachments = false;
            RenderAttachments();
            UpdateComposer();
        }
    }

    internal void AttachContextText(string name, string text)
    {
        if (attachments.Count >= AttachmentLimit || string.IsNullOrWhiteSpace(text))
            return;
        attachments.Add(new(name, Text: text[..Math.Min(40000, text.Length)]));
        RenderAttachments();
        UpdateComposer();
    }

    private static async Task<AgentAttachment> ReadAttachment(IStorageFile file, CancellationToken token)
    {
        string name = file.Name.Length > 235 ? file.Name[..235] : file.Name;
        string extension = Path.GetExtension(file.Name).ToLowerInvariant();
        if (extension == ".pdf")
        {
            string location = file.TryGetLocalPath() ?? throw new IOException(Ui.Text("请从本机磁盘添加 PDF。"));
            using PdfDocument pdf = await Task.Run(() => PdfDocument.Open(location), token);
            AssistantImage[] firstPage = await MainWindow.CaptureAssistantImages(pdf,
                [new SentenceLocation(0, [PageQuad.FromRect(PageRect.FullPage)])], token);
            if (firstPage.FirstOrDefault() is not { Png.Length: > 0 and <= ImageByteLimit } image)
                throw new IOException(Ui.Text("无法生成 4 MB 以内的 PDF 首页图像。"));
            return new(name + Ui.Text(" · 首页"), MimeType: "image/png", Data: image.Png);
        }

        string? mime = extension switch
        {
            ".jpg" or ".jpeg" => "image/jpeg", ".png" => "image/png",
            ".gif" => "image/gif", ".webp" => "image/webp", _ => null
        };
        if (mime is null && extension is not (".txt" or ".md" or ".csv" or ".tsv" or ".json"))
            throw new IOException(Ui.Text("请选择图片、PDF 或 UTF-8 文本。"));
        int limit = mime is null ? 160_003 : ImageByteLimit;
        byte[] data = new byte[limit + 1];
        await using Stream stream = await file.OpenReadAsync();
        int length = await stream.ReadAtLeastAsync(data, data.Length, false, token);
        if (length == 0 || length > limit)
            throw new IOException(mime is null ? Ui.Text("文本为空或过长。") : Ui.Text("图片为空或超过 4 MB。"));
        if (mime is not null)
        {
            bool valid = mime switch
            {
                "image/png" => data.AsSpan(0, length).StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }),
                "image/jpeg" => data.AsSpan(0, length).StartsWith(new byte[] { 255, 216, 255 }),
                "image/gif" => data.AsSpan(0, length).StartsWith("GIF8"u8),
                _ => length >= 12 && data.AsSpan(0, 4).SequenceEqual("RIFF"u8) &&
                    data.AsSpan(8, 4).SequenceEqual("WEBP"u8)
            };
            if (!valid)
                throw new IOException(Ui.Text("图片内容与文件类型不符。"));
            return new(name, MimeType: mime, Data: data[..length]);
        }
        string text = new UTF8Encoding(false, true).GetString(data, 0, length).TrimStart('\uFEFF');
        if (string.IsNullOrWhiteSpace(text) || text.Length > 40000 || text.Contains('\0'))
            throw new IOException(Ui.Text("文本须为非空 UTF-8，且不超过 4 万字符。"));
        return new(name, Text: text);
    }

    private void RenderAttachments()
    {
        if (closed)
            return;
        AttachmentChips.Children.Clear();
        AttachmentChips.IsVisible = attachments.Count > 0;
        foreach (AgentAttachment attachment in attachments)
        {
            var chip = new Button { Content = attachment.Name + "  ×", Classes = { "secondary" },
                MaxWidth = 255, Margin = new Thickness(0, 0, 5, 5) };
            ToolTip.SetTip(chip, Ui.Text("移除 ") + attachment.Name);
            chip.Click += (_, _) =>
            {
                attachments.Remove(attachment);
                attachmentNotice = null;
                RenderAttachments();
                UpdateComposer();
            };
            AttachmentChips.Children.Add(chip);
        }
    }

    private sealed record Effort(string Label, string Value)
    {
        public override string ToString() => Label;
    }
}
