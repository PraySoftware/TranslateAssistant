using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using ProEdit.Printing;
using ProEdit.Printing.Documents;

namespace TranslateAssistant.Desktop;

public sealed partial class WordPrintWindow : Window
{
    private readonly CancellationTokenSource lifetime = new();
    private readonly IPrintService service;
    private readonly DocumentPrintContext context;
    private Bitmap? bitmap;
    private int current, count;
    private bool sending;

    public WordPrintWindow() : this(Typesetting.WordPublishing.Context(new ProEdit.Documents.Document()), "", Typesetting.WordPublishing.Service()) { }

    internal WordPrintWindow(DocumentPrintContext context, string title, IPrintService service)
    {
        this.service = service;
        this.context = context;
        InitializeComponent();
        Title = Ui.Text("打印") + " · " + title;
        Scope.SelectionChanged += (_, _) => Interval.IsVisible = Scope.SelectedIndex == 2;
        Printer.SelectionChanged += (_, _) => Refresh();
        Closing += (_, e) => e.Cancel = sending;
        Closed += (_, _) =>
        {
            lifetime.Cancel();
            lifetime.Dispose();
            PageImage.Source = null;
            bitmap?.Dispose();
        };
        Opened += async (_, _) => await Task.WhenAll(Discover(), Preview(context.CurrentPageIndex ?? 0));
    }

    private async Task Discover()
    {
        try
        {
            var printers = await service.GetPrintersAsync(lifetime.Token);
            if (lifetime.IsCancellationRequested) return;
            var names = printers.OrderByDescending(p => p.IsDefault).Select(p => p.Name).ToArray();
            Printer.ItemsSource = names;
            Printer.IsEnabled = names.Length > 0;
            if (names.Length > 0) Printer.SelectedIndex = 0;
            Discovery.IsVisible = names.Length == 0;
            Discovery.Text = Ui.Text("未找到打印机，请检查系统打印设置。");
        }
        catch (Exception ex) { if (!lifetime.IsCancellationRequested) Discovery.Text = ex.Message; }
    }

    private void Refresh()
    {
        bool ready = !sending && !Rendering.IsVisible && bitmap != null;
        Previous.IsEnabled = ready && current > 1;
        Next.IsEnabled = ready && current < count;
        Submit.IsEnabled = ready && Printer.SelectedItem is string;
        Options.IsEnabled = CancelPrint.IsEnabled = !sending;
    }

    private async Task Preview(int index)
    {
        Rendering.IsVisible = true;
        Refresh();
        try
        {
            var result = await service.BuildPreviewAsync(new PrintPreviewRequest(context, new PrintSettings())
                { PageIndices = [index], Dpi = 100 }, lifetime.Token);
            if (lifetime.IsCancellationRequested) return;
            var page = result.Pages.First();
            using var stream = new MemoryStream(page.ImageBytes);
            var old = bitmap;
            PageImage.Source = bitmap = new Bitmap(stream);
            old?.Dispose();
            current = page.PageNumber;
            if (count == 0)
            {
                count = result.TotalPages;
                First.Maximum = Last.Maximum = count;
                Last.Value = count;
            }
            Counter.Text = $"{current} / {count}";
            Problem.Text = "";
        }
        catch (Exception ex) { if (!lifetime.IsCancellationRequested) Problem.Text = ex.Message; }
        finally
        {
            Rendering.IsVisible = false;
            Refresh();
        }
    }

    private async void Turn(object? sender, RoutedEventArgs args) => await Preview(sender == Next ? current : current - 2);
    private void Cancel(object? sender, RoutedEventArgs args) => Close();

    private async void Send(object? sender, RoutedEventArgs args)
    {
        if (!Submit.IsEnabled || Printer.SelectedItem is not string name) return;
        var settings = new PrintSettings { PrinterName = name, Copies = (int)(Copies.Value ?? 1) };
        if (Scope.SelectedIndex != 0)
        {
            int start = Scope.SelectedIndex == 1 ? current : (int)(First.Value ?? 0);
            int end = Scope.SelectedIndex == 1 ? current : (int)(Last.Value ?? 0);
            if (start < 1 || end < start || end > count)
            {
                Problem.Text = Ui.Text("请检查打印页码范围。");
                return;
            }
            settings.RangeKind = PrintRangeKind.CustomPages;
            settings.CustomRanges = [new PrintPageRange(start, end)];
        }
        sending = true;
        Rendering.IsVisible = true;
        Refresh();
        try
        {
            var result = await service.PrintAsync(context, settings);
            if (!result.Succeeded) Problem.Text = result.Message;
            else
            {
                sending = false;
                Close();
            }
        }
        catch (Exception ex) { Problem.Text = ex.Message; }
        finally
        {
            sending = Rendering.IsVisible = false;
            Refresh();
        }
    }
}
