namespace TranslateAssistant.Core.Pdf;

public readonly record struct RasterArea(int PageWidth, int PageHeight, int X, int Y, int Width, int Height);

public sealed record PixelRaster(int Width, int Height, int Stride, byte[] Pixels)
{
    public PixelRaster PadWhite(int left, int top, int right, int bottom)
    {
        if (left <= 0 && top <= 0 && right <= 0 && bottom <= 0)
            return this;
        int paddedWidth = checked(Width + left + right);
        int paddedHeight = checked(Height + top + bottom);
        int paddedStride = checked(paddedWidth * 4);
        byte[] padded = new byte[checked(paddedHeight * paddedStride)];
        Array.Fill(padded, (byte)0xFF);
        int copyBytes = checked(Width * 4);
        int leftBytes = checked(left * 4);
        for (int row = 0; row < Height; row++)
            Buffer.BlockCopy(Pixels, row * Stride, padded, (row + top) * paddedStride + leftBytes, copyBytes);
        return new PixelRaster(paddedWidth, paddedHeight, paddedStride, padded);
    }

    public void WriteBmp(Stream destination)
    {
        const int headerSize = 54;
        int rowBytes = checked(Width * 4);
        int imageBytes = checked(rowBytes * Height);
        using var writer = new BinaryWriter(destination, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write((ushort)0x4D42);
        writer.Write(checked(headerSize + imageBytes));
        writer.Write(0);
        writer.Write(headerSize);
        writer.Write(40);
        writer.Write(Width);
        writer.Write(-Height);
        writer.Write((ushort)1);
        writer.Write((ushort)32);
        writer.Write(0);
        writer.Write(imageBytes);
        writer.Write(0);
        writer.Write(0);
        writer.Write(0);
        writer.Write(0);
        for (int row = 0; row < Height; row++)
            writer.Write(Pixels, row * Stride, rowBytes);
    }
}
