using System.Buffers.Binary;

namespace Meety.Nexus.Server.Accounts;

/// <summary>Finds out from the content whether a file is a picture that browsers show without danger. Nothing is
/// decoded here: the clients cut and encode, the server only looks at the beginning.</summary>
public static class PictureFormat
{
    public const string Png = "image/png";
    public const string Jpeg = "image/jpeg";

    /// <summary>A small file can contain a picture that needs gigabytes of memory when it is shown.</summary>
    public const int MaxSide = 512;

    private static ReadOnlySpan<byte> PngStart => [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R'];

    /// <returns>The type, or <c>null</c> if it is nothing that is accepted.</returns>
    public static string? Of(ReadOnlySpan<byte> file)
    {
        (string Type, int Width, int Height)? found = file.StartsWith(PngStart) ? ReadPng(file) : file is [0xFF, 0xD8, 0xFF, ..] ? ReadJpeg(file) : null;
        return found is (var type, >= 1 and <= MaxSide, >= 1 and <= MaxSide) ? type : null;
    }

    private static (string, int, int)? ReadPng(ReadOnlySpan<byte> file)
    {
        ReadOnlySpan<byte> size = file[PngStart.Length..];
        return size.Length < 8 ? null
            : (Png, (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(size), int.MaxValue), (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(size[4..]), int.MaxValue));
    }

    /// <summary>Goes from one part to the next until the one that says the size.</summary>
    private static (string, int, int)? ReadJpeg(ReadOnlySpan<byte> file)
    {
        ReadOnlySpan<byte> rest = file[2..];
        while (rest.Length >= 4 && rest[0] == 0xFF)
        {
            byte part = rest[1];
            if (part == 0xFF)
            {
                rest = rest[1..]; // Padding.
                continue;
            }

            int length = BinaryPrimitives.ReadUInt16BigEndian(rest[2..]);

            // The frame, in all its kinds; C4, C8 and CC are something else.
            if (part is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
            {
                return rest.Length < 9 ? null : (Jpeg, BinaryPrimitives.ReadUInt16BigEndian(rest[7..]), BinaryPrimitives.ReadUInt16BigEndian(rest[5..]));
            }

            // The picture itself begins or ends without a size before it.
            if (part is 0xDA or 0xD9 || length < 2 || rest.Length < length + 2)
            {
                return null;
            }

            rest = rest[(length + 2)..];
        }

        return null;
    }
}
