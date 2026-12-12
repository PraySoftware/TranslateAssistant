using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ProEdit.Documents;
using ProEdit.Printing;
using ProEdit.Printing.Skia;
using TranslateAssistant.Core.Pdf;
using TranslateAssistant.Desktop;
using TranslateAssistant.Desktop.Typesetting;

namespace TranslateAssistant.Tests;

[Collection("Word UI")]
public sealed class WordPrintTests(WordUiFixture ui) : IClassFixture<WordUiFixture>
{
    private sealed class Queue : IPrinterDiscovery, IPrintTransport
    {
        public PrintSettings? Job { get; private set; }
        public int Pages { get; private set; }
        public ValueTask<IReadOnlyList<PrinterInfo>> GetPrintersAsync(CancellationToken token) =>
            ValueTask.FromResult<IReadOnlyList<PrinterInfo>>([new PrinterInfo("virtual", true)]);
        public ValueTask<PrinterInfo?> GetDefaultPrinterAsync(CancellationToken token) =>
            ValueTask.FromResult<PrinterInfo?>(new PrinterInfo("virtual", true));
        public ValueTask<PrintJobResult> SendToPrinterAsync(string path, PrintSettings settings, CancellationToken token)
        {
            using var pdf = PdfDocument.Open(path);
            Pages = pdf.PageCount;
            Job = settings;
            return ValueTask.FromResult(PrintJobResult.Success());
        }
    }

    [Fact]
    public async Task DialogOnlyPrintsConfirmedPageRangeAndCopies()
    {
        await ui.Session.Dispatch(() =>
        {
            var queue = new Queue();
            var book = new Document();
            book.Blocks.Clear();
            book.Blocks.Add(new ParagraphBlock("First"));
            book.Blocks.Add(new PageBreakBlock());
            book.Blocks.Add(new ParagraphBlock("Second"));
            var window = new WordPrintWindow(WordPublishing.Context(book), "Test", new SkiaPrintService(queue, queue));
            static void Until(Func<bool> done)
            {
                for (int i = 0; i < 500 && !done(); i++)
                {
                    Dispatcher.UIThread.RunJobs();
                    Thread.Sleep(10);
                }
                Assert.True(done());
            }
            try
            {
                window.Show();
                var submit = window.FindControl<Button>("Submit")!;
                Until(() => submit.IsEnabled);
                Assert.Equal("1 / 2", window.FindControl<TextBlock>("Counter")!.Text);
                window.FindControl<Button>("Next")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Until(() => submit.IsEnabled);
                Assert.Equal("2 / 2", window.FindControl<TextBlock>("Counter")!.Text);
                window.FindControl<ComboBox>("Scope")!.SelectedIndex = 2;
                window.FindControl<NumericUpDown>("Copies")!.Value = 3;
                window.FindControl<NumericUpDown>("First")!.Value = 2;
                window.FindControl<NumericUpDown>("Last")!.Value = 1;
                submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Null(queue.Job);
                Assert.False(string.IsNullOrWhiteSpace(window.FindControl<TextBlock>("Problem")!.Text));
                window.FindControl<NumericUpDown>("Last")!.Value = 2;
                submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Until(() => !window.IsVisible);
                Assert.Equal("virtual", queue.Job!.PrinterName);
                Assert.Equal(3, queue.Job.Copies);
                Assert.Equal(new PrintPageRange(2, 2), Assert.Single(queue.Job.CustomRanges));
                Assert.Equal(1, queue.Pages);
            }
            finally { if (window.IsVisible) window.Close(); }
        }, CancellationToken.None);
    }
}
