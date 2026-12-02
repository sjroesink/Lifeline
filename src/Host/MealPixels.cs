using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Hashing;

namespace Life;

// Only bounded RGB pixels cross the photo-input boundary. Originals and their metadata stay on the device.
sealed record MealPixels(int Width, int Height, byte[] Rgb)
{
    internal void Validate()
    {
        if (Width is < 1 or > 768 || Height is < 1 or > 768 || Rgb?.Length != Width * Height * 3)
            throw new ArgumentException("Choose a meal image of up to 768 by 768 RGB pixels.");
    }

    internal byte[] ToPng()
    {
        Validate();
        using var png = new MemoryStream();
        png.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        void WriteChunk(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
        {
            Span<byte> number = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
            png.Write(number);
            png.Write(type);
            png.Write(data);
            var crc = new Crc32();
            crc.Append(type);
            crc.Append(data);
            BinaryPrimitives.WriteUInt32BigEndian(number, crc.GetCurrentHashAsUInt32());
            png.Write(number);
        }
        Span<byte> header = stackalloc byte[13];
        header.Clear();
        BinaryPrimitives.WriteInt32BigEndian(header, Width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], Height);
        header[8] = 8;
        header[9] = 2;
        WriteChunk("IHDR"u8, header);
        using var data = new MemoryStream();
        using (var zlib = new ZLibStream(data, CompressionLevel.Fastest, true))
        {
            for (var y = 0; y < Height; y++)
            {
                zlib.WriteByte(0);
                zlib.Write(Rgb, y * Width * 3, Width * 3);
            }
        }
        WriteChunk("IDAT"u8, data.GetBuffer().AsSpan(0, (int)data.Length));
        WriteChunk("IEND"u8, []);
        return png.ToArray();
    }
}
