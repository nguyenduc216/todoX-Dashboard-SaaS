using System.Buffers.Binary;

namespace TodoX.AutoPost;

/// <summary>Length and shown size of an mp4/mov, read from its header (decides Reels or normal video).</summary>
public sealed record Mp4Info(double Seconds, int Width, int Height)
{
    /// <summary>Facebook Reels: 3–90 seconds, upright, at least 540×960.</summary>
    public bool FitsReels => Seconds is >= 3 and <= 90 && Height > Width && Width >= 540 && Height >= 960;

    /// <summary>null when the file is not a readable mp4/mov.</summary>
    public static Mp4Info? Read(string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            foreach (var (type, start, end) in Boxes(stream, 0, stream.Length))
            {
                if (type == "moov")
                {
                    return ReadMoov(stream, start, end);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // unreadable now; the caller treats the size as unknown
        }

        return null;
    }

    private static Mp4Info? ReadMoov(Stream s, long start, long end)
    {
        double seconds = 0;
        int width = 0, height = 0;
        foreach (var (type, boxStart, boxEnd) in Boxes(s, start, end))
        {
            if (type == "mvhd")
            {
                var b = Bytes(s, boxStart, 32);
                var (scale, duration) = b[0] == 1
                    ? (BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(20)), BinaryPrimitives.ReadUInt64BigEndian(b.AsSpan(24)))
                    : (BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(12)), BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(16)));
                seconds = scale == 0 ? 0 : (double)duration / scale;
            }
            else if (type == "trak")
            {
                foreach (var (inner, tkStart, _) in Boxes(s, boxStart, boxEnd))
                {
                    if (inner != "tkhd")
                    {
                        continue;
                    }

                    var version = Bytes(s, tkStart, 1)[0];
                    // matrix (36 bytes) + width + height close the box
                    var m = Bytes(s, tkStart + (version == 1 ? 52 : 40), 44);
                    int At(int offset) => BinaryPrimitives.ReadInt32BigEndian(m.AsSpan(offset));
                    int w = At(36) >> 16, h = At(40) >> 16;
                    if (w > 0 && h > 0 && w * (long)h > width * (long)height)
                    {
                        // Phones store upright clips sideways with a 90° matrix.
                        var turned = At(0) == 0 && At(4) != 0;
                        (width, height) = turned ? (h, w) : (w, h);
                    }
                }
            }
        }

        return seconds > 0 && width > 0 ? new Mp4Info(seconds, width, height) : null;
    }

    private static IEnumerable<(string Type, long Start, long End)> Boxes(Stream s, long from, long to)
    {
        while (from + 8 <= to)
        {
            var head = Bytes(s, from, 8);
            long size = BinaryPrimitives.ReadUInt32BigEndian(head);
            var type = System.Text.Encoding.ASCII.GetString(head, 4, 4);
            var header = 8;
            if (size == 1)
            {
                size = BinaryPrimitives.ReadInt64BigEndian(Bytes(s, from + 8, 8));
                header = 16;
            }
            else if (size == 0)
            {
                size = to - from;
            }

            if (size < header || size > to - from)
            {
                yield break;
            }

            yield return (type, from + header, from + size);
            from += size;
        }
    }

    private static byte[] Bytes(Stream s, long at, int count)
    {
        var buffer = new byte[count];
        s.Position = at;
        s.ReadExactly(buffer);
        return buffer;
    }
}
