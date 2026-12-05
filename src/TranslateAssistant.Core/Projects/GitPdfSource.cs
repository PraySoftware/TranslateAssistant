using System.Net;

namespace TranslateAssistant.Core.Projects;

internal static class GitPdfSource
{
    // Stream to disk so a high-resolution PDF does not have to live in memory.
    private const long MaximumBytes = 4L * 1024 * 1024 * 1024;
    internal static HttpClient Client { get; } = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });

    internal static Uri ValidateUrl(string text)
    {
        if (text.Length > 4096 || !Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) ||
            uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 ||
            uri.Host.Length == 0)
            throw new ArgumentException("请输入不含账号密码或片段的 HTTPS PDF 下载地址。");
        return uri;
    }

    internal static async Task DownloadAsync(HttpClient client, string url, Stream target, CancellationToken token)
    {
        Uri address = ValidateUrl(url);
        for (int redirect = 0; redirect <= 5; redirect++)
        {
            using HttpResponseMessage response = await client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, token);
            if (response.StatusCode is HttpStatusCode.Moved or HttpStatusCode.Redirect or HttpStatusCode.RedirectMethod
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                Uri next = response.Headers.Location ?? throw new IOException("PDF 下载地址缺少重定向目标。");
                address = ValidateUrl((next.IsAbsoluteUri ? next : new Uri(address, next)).AbsoluteUri);
                continue;
            }
            if (!response.IsSuccessStatusCode)
                throw new IOException($"PDF 下载失败（HTTP {(int)response.StatusCode}）。");
            if (response.Content.Headers.ContentLength > MaximumBytes)
                throw new IOException("PDF 下载超过 4 GB，请选择本机的 PDF。");

            await using Stream source = await response.Content.ReadAsStreamAsync(token);
            byte[] buffer = new byte[128 * 1024];
            long total = 0;
            int count;
            while ((count = await source.ReadAsync(buffer, token)) != 0)
            {
                if ((total += count) > MaximumBytes)
                    throw new IOException("PDF 下载超过 4 GB，请选择本机的 PDF。");
                await target.WriteAsync(buffer.AsMemory(0, count), token);
            }
            return;
        }
        throw new IOException("PDF 下载重定向次数过多。");
    }
}
