using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using Dapper;
using Npgsql;

namespace Life;

static class MealPhotos
{
    const int HeaderSize = 54;
    internal const int MaximumSize = HeaderSize + 768 * 768 * 3;

    internal sealed record Attachment(Guid Id, Guid EntryId, string Checksum);

    // A fixed 24-bit top-down bitmap contains only the chosen pixels. ZIP can compress these files.
    static int Stride(int width) => (width * 3 + 3) & ~3;

    static byte[] Header(int width, int height)
    {
        var header = new byte[HeaderSize];
        "BM"u8.CopyTo(header);
        void Write(int offset, int value) =>
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(offset), value);
        Write(2, HeaderSize + Stride(width) * height);
        Write(10, HeaderSize);
        Write(14, 40);
        Write(18, width);
        Write(22, -height);
        header[26] = 1;
        header[28] = 24;
        return header;
    }

    internal static byte[] Encode(MealPixels photo)
    {
        photo.Validate();
        int stride = Stride(photo.Width);
        var image = new byte[HeaderSize + stride * photo.Height];
        Header(photo.Width, photo.Height).CopyTo(image, 0);
        for (int y = 0; y < photo.Height; y++)
        for (int x = 0; x < photo.Width; x++)
        {
            var source = (y * photo.Width + x) * 3;
            var target = HeaderSize + y * stride + x * 3;
            image[target] = photo.Rgb[source + 2];
            image[target + 1] = photo.Rgb[source + 1];
            image[target + 2] = photo.Rgb[source];
        }
        return image;
    }

    static bool ValidImage(byte[] image)
    {
        if (image.Length < HeaderSize || image.Length > MaximumSize)
            return false;
        var width = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(18));
        var negativeHeight = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(22));
        if (width is < 1 or > 768 || negativeHeight is < -768 or > -1)
            return false;
        int height = -negativeHeight,
            stride = Stride(width);
        if (
            image.Length != HeaderSize + height * stride
            || !image.AsSpan(0, HeaderSize).SequenceEqual(Header(width, height))
        )
            return false;
        for (int y = 0; y < height; y++)
            if (
                image
                    .AsSpan(HeaderSize + y * stride + width * 3, stride - width * 3)
                    .ContainsAnyExcept((byte)0)
            )
                return false;
        return true;
    }

    internal static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/entries/{entry:guid}/photo", async (Guid entry, NpgsqlDataSource db) =>
        {
            await using var c = await db.OpenConnectionAsync();
            var image = await c.QuerySingleOrDefaultAsync<byte[]>(
                "SELECT image FROM meal_photos WHERE entry_id=@entry",
                new { entry }
            );
            return image == null ? Results.NotFound() : Results.File(image, "image/bmp");
        }).WithBinaryDownload("image/bmp").Produces(404);
    }

    internal static async Task Change(
        NpgsqlConnection c,
        NpgsqlTransaction tx,
        Guid entry,
        byte[]? image,
        Privacy privacy
    )
    {
        var existing = await c.QuerySingleOrDefaultAsync<Guid?>(
            "SELECT id FROM meal_photos WHERE entry_id=@entry",
            new { entry },
            tx
        );
        if (existing is Guid id)
        {
            var erasure = new Erasure(id, null, "photo");
            await privacy.Record(erasure);
            await Privacy.Apply(c, tx, erasure);
        }
        if (image != null)
            await c.ExecuteAsync(
                "INSERT INTO meal_photos(id,entry_id,image) VALUES(@id,@entry,@image)",
                new
                {
                    id = Guid.NewGuid(),
                    entry,
                    image,
                },
                tx
            );
    }

    internal static string PathFor(Guid id) => $"photos/{id:D}.bmp";

    internal static async Task Restore(
        ZipArchive zip,
        Attachment photo,
        NpgsqlConnection c,
        NpgsqlTransaction tx,
        CancellationToken ct
    )
    {
        var file = zip.GetEntry(PathFor(photo.Id));
        if (file == null || file.Length is < 58 or > MaximumSize)
            throw new InvalidDataException("Invalid attachment size.");
        var image = new byte[(int)file.Length];
        using (var stream = file.Open())
        {
            await stream.ReadExactlyAsync(image, ct);
            if (stream.ReadByte() != -1)
                throw new InvalidDataException("Invalid attachment length.");
        }
        if (
            !ValidImage(image)
            || Convert.ToHexStringLower(SHA256.HashData(image)) != photo.Checksum
        )
            throw new InvalidDataException("Invalid attachment or checksum.");
        if (
            await c.ExecuteScalarAsync<bool>(
                "SELECT EXISTS(SELECT FROM erased_photos WHERE id=@Id) OR EXISTS(SELECT FROM erased_entries WHERE id=@EntryId)",
                photo,
                tx
            )
        )
            return;
        if (
            await c.ExecuteAsync(
                """
                INSERT INTO meal_photos(id,entry_id,image)
                SELECT @Id,id,@image FROM entries WHERE id=@EntryId AND type='meal' AND NOT deleted
                """,
                new
                {
                    photo.Id,
                    photo.EntryId,
                    image,
                },
                tx
            ) != 1
        )
            throw new InvalidDataException("Missing meal for attachment.");
    }
}
