using System.Diagnostics;
using System.Globalization;
using ProEdit.Printing;

namespace TranslateAssistant.Desktop.Typesetting;

// The upstream Unix transport treats any output, including lp errors, as success.
internal sealed class CupsPrinter : IPrinterDiscovery, IPrintTransport
{
    public async ValueTask<IReadOnlyList<PrinterInfo>> GetPrintersAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists("/usr/bin/lpstat") || !File.Exists("/usr/bin/lp")) return [];
        var output = await Run("lpstat", ["-p", "-d"], cancellationToken);
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        const string prefix = "system default destination:";
        var selected = lines.FirstOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..].Trim();
        return lines.Where(l => l.StartsWith("printer ", StringComparison.Ordinal))
            .Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1])
            .Select(n => new PrinterInfo(n, n == selected)).ToArray();
    }

    public async ValueTask<PrinterInfo?> GetDefaultPrinterAsync(CancellationToken cancellationToken = default) =>
        (await GetPrintersAsync(cancellationToken)).FirstOrDefault(p => p.IsDefault);

    public async ValueTask<PrintJobResult> SendToPrinterAsync(string pdfPath, PrintSettings settings,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await Run("lp", ["-d", settings.PrinterName!, "-n", settings.Copies.ToString(CultureInfo.InvariantCulture), pdfPath], cancellationToken);
            return PrintJobResult.Success();
        }
        catch (Exception ex)
        {
            // SkiaPrintService only removes its temporary spool file on success.
            if (Path.GetFileName(pdfPath).StartsWith("proedit-print-", StringComparison.Ordinal) &&
                Path.GetDirectoryName(pdfPath) == Path.TrimEndingDirectorySeparator(Path.GetTempPath()))
                File.Delete(pdfPath);
            return PrintJobResult.Failed(ex.Message);
        }
    }

    private static async Task<string> Run(string command, string[] args, CancellationToken token)
    {
        var info = new ProcessStartInfo("/usr/bin/" + command)
            { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        info.Environment["LC_ALL"] = "C";
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new IOException(command);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var output = process.StandardOutput.ReadToEndAsync(deadline.Token);
        var error = process.StandardError.ReadToEndAsync(deadline.Token);
        try { await process.WaitForExitAsync(deadline.Token); }
        catch (OperationCanceledException) { if (!process.HasExited) process.Kill(); throw; }
        var message = await error;
        var result = await output;
        if (process.ExitCode != 0) throw new IOException(string.IsNullOrWhiteSpace(message) ? result : message);
        return result;
    }
}
