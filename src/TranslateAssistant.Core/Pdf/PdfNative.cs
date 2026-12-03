using System.Runtime.InteropServices;

namespace TranslateAssistant.Core.Pdf;

internal static partial class PdfNative
{
    private const string Library = "pdfium";
    internal const int RenderAnnotations = 0x01;

    [LibraryImport(Library, EntryPoint = "FPDF_InitLibrary")]
    internal static partial void Initialize();

    [LibraryImport(Library, EntryPoint = "FPDF_LoadMemDocument64")]
    internal static partial nint LoadDocument(nint data, nuint size, nint password);

    [LibraryImport(Library, EntryPoint = "FPDF_GetLastError")]
    internal static partial uint GetLastError();

    [LibraryImport(Library, EntryPoint = "FPDF_CloseDocument")]
    internal static partial void CloseDocument(nint document);

    [LibraryImport(Library, EntryPoint = "FPDF_GetPageCount")]
    internal static partial int GetPageCount(nint document);

    [LibraryImport(Library, EntryPoint = "FPDF_LoadPage")]
    internal static partial nint LoadPage(nint document, int pageIndex);

    [LibraryImport(Library, EntryPoint = "FPDF_ClosePage")]
    internal static partial void ClosePage(nint page);

    [LibraryImport(Library, EntryPoint = "FPDF_GetPageWidthF")]
    internal static partial float GetWidth(nint page);

    [LibraryImport(Library, EntryPoint = "FPDF_GetPageHeightF")]
    internal static partial float GetHeight(nint page);

    [LibraryImport(Library, EntryPoint = "FPDF_DeviceToPage")]
    internal static partial int DeviceToPage(nint page, int startX, int startY, int width, int height,
        int rotation, int deviceX, int deviceY, out double pageX, out double pageY);

    [LibraryImport(Library, EntryPoint = "FPDFText_LoadPage")]
    internal static partial nint LoadTextPage(nint page);

    [LibraryImport(Library, EntryPoint = "FPDFText_ClosePage")]
    internal static partial void CloseTextPage(nint textPage);

    [LibraryImport(Library, EntryPoint = "FPDFText_CountChars")]
    internal static partial int CountCharacters(nint textPage);

    [LibraryImport(Library, EntryPoint = "FPDFText_GetUnicode")]
    internal static partial uint GetUnicode(nint textPage, int index);

    [LibraryImport(Library, EntryPoint = "FPDFText_GetCharBox")]
    internal static partial int GetCharacterBox(nint textPage, int index, out double left, out double right,
        out double bottom, out double top);

    [LibraryImport(Library, EntryPoint = "FPDFBitmap_Create")]
    internal static partial nint CreateBitmap(int width, int height, int alpha);

    [LibraryImport(Library, EntryPoint = "FPDFBitmap_FillRect")]
    internal static partial int FillBitmap(nint bitmap, int x, int y, int width, int height, uint color);

    [LibraryImport(Library, EntryPoint = "FPDF_RenderPageBitmap")]
    internal static partial void RenderBitmap(nint bitmap, nint page, int x, int y, int width, int height, int rotation, int flags);

    [LibraryImport(Library, EntryPoint = "FPDFBitmap_GetBuffer")]
    internal static partial nint GetBitmapBuffer(nint bitmap);

    [LibraryImport(Library, EntryPoint = "FPDFBitmap_GetStride")]
    internal static partial int GetBitmapStride(nint bitmap);

    [LibraryImport(Library, EntryPoint = "FPDFBitmap_Destroy")]
    internal static partial void DestroyBitmap(nint bitmap);
}
