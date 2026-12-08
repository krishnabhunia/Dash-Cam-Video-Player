using System.Buffers.Binary;

namespace DashCamVideoPlayer.Core;

/// <summary>A stretch of a clip for which the camera recorded no video frame.</summary>
public sealed record FrameGap(double AtSeconds, double Seconds);

/// <summary>What the app reads from a clip's own index, without decoding any video.</summary>
public sealed record Mp4Info(double Seconds, int VideoFrames, IReadOnlyList<FrameGap> Gaps)
{
    /// <summary>True when the clip has a sound track.</summary>
    public bool HasSound { get; init; }

    public double MissingSeconds => Gaps.Sum(g => g.Seconds);
}

/// <summary>
/// Reads the length of a clip and the times of its video frames from the MP4 boxes
/// (moov › trak › mdia › mdhd / hdlr / minf › stbl › stts).
/// </summary>
public static class Mp4Reader
{
    /// <summary>A pause between two frames longer than this counts as a gap.</summary>
    public const double GapSeconds = 0.5;
    private const long LargestMoov = 64 * 1024 * 1024;

    public static Mp4Info? TryRead(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return Read(stream);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or EndOfStreamException)
        {
            return null;
        }
    }

    public static Mp4Info Read(Stream stream)
    {
        var moov = FindTopLevel(stream, "moov") ?? throw new InvalidDataException("The file has no moov box.");
        if (moov.Length > LargestMoov) throw new InvalidDataException("The moov box is too large.");
        var data = new byte[moov.Length];
        stream.Position = moov.Start;
        stream.ReadExactly(data);
        var span = data.AsSpan();

        double movieSeconds = 0;
        if (Find(span, "mvhd") is { } mvhd)
        {
            var (scale, duration) = ScaleAndDuration(span.Slice(mvhd.Start, mvhd.Length));
            if (scale > 0) movieSeconds = duration / (double)scale;
        }

        var hasSound = false;
        var each = 0;
        while (FindFrom(span, "trak", each) is { } track)
        {
            each = track.Start + track.Length;
            var inside = span.Slice(track.Start, track.Length);
            if (Find(inside, "mdia") is not { } box) continue;
            var body = inside.Slice(box.Start, box.Length);
            if (Find(body, "hdlr") is { Length: >= 12 } handler && body.Slice(handler.Start + 8, 4).SequenceEqual("soun"u8)) hasSound = true;
        }

        var frames = 0;
        var gaps = new List<FrameGap>();
        double videoSeconds = 0;
        var at = 0;
        while (FindFrom(span, "trak", at) is { } trak)
        {
            at = trak.Start + trak.Length;
            var body = span.Slice(trak.Start, trak.Length);
            if (Find(body, "mdia") is not { } mdia) continue;
            var media = body.Slice(mdia.Start, mdia.Length);
            if (Find(media, "hdlr") is not { } hdlr || hdlr.Length < 12) continue;
            if (!media.Slice(hdlr.Start + 8, 4).SequenceEqual("vide"u8)) continue;
            if (Find(media, "mdhd") is not { } mdhd) continue;
            var (scale, _) = ScaleAndDuration(media.Slice(mdhd.Start, mdhd.Length));
            if (scale <= 0) continue;
            if (Find(media, "minf") is not { } minf) continue;
            var info = media.Slice(minf.Start, minf.Length);
            if (Find(info, "stbl") is not { } stbl) continue;
            var table = info.Slice(stbl.Start, stbl.Length);
            if (Find(table, "stts") is not { } stts || stts.Length < 8) continue;
            var entries = table.Slice(stts.Start, stts.Length);
            var count = BinaryPrimitives.ReadUInt32BigEndian(entries.Slice(4, 4));
            long ticks = 0;
            for (var i = 0; i < count && 8 + i * 8 + 8 <= entries.Length; i++)
            {
                var samples = BinaryPrimitives.ReadUInt32BigEndian(entries.Slice(8 + i * 8, 4));
                var delta = BinaryPrimitives.ReadUInt32BigEndian(entries.Slice(12 + i * 8, 4));
                var seconds = delta / (double)scale;
                for (uint s = 0; s < samples; s++)
                {
                    // The last frame's delta is how long it is shown, not a pause before another frame.
                    var isLast = i == count - 1 && s == samples - 1;
                    if (seconds > GapSeconds && !isLast) gaps.Add(new FrameGap(ticks / (double)scale, seconds));
                    ticks += delta;
                    frames++;
                    if (seconds <= GapSeconds && samples - s > 1)
                    {
                        // A run of ordinary frames: skip the loop.
                        ticks += (long)delta * (samples - s - 1);
                        frames += (int)(samples - s - 1);
                        break;
                    }
                }
            }
            videoSeconds = ticks / (double)scale;
            break;
        }
        return new Mp4Info(Math.Max(movieSeconds, videoSeconds), frames, gaps) { HasSound = hasSound };
    }

    private readonly record struct Box(int Start, int Length);
    private readonly record struct FileBox(long Start, long Length);

    private static FileBox? FindTopLevel(Stream stream, string type)
    {
        Span<byte> header = stackalloc byte[16];
        long position = 0;
        var length = stream.Length;
        while (position + 8 <= length)
        {
            stream.Position = position;
            stream.ReadExactly(header[..8]);
            long size = BinaryPrimitives.ReadUInt32BigEndian(header[..4]);
            var headerSize = 8;
            if (size == 1)
            {
                stream.ReadExactly(header.Slice(8, 8));
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(header.Slice(8, 8));
                headerSize = 16;
            }
            else if (size == 0) size = length - position;
            // The camera sizes its files in advance; the unused end is zeros, not boxes.
            if (size < headerSize || position + size > length) return null;
            if (header.Slice(4, 4).SequenceEqual(System.Text.Encoding.ASCII.GetBytes(type)))
                return new FileBox(position + headerSize, size - headerSize);
            position += size;
        }
        return null;
    }

    private static Box? Find(ReadOnlySpan<byte> parent, string type) => FindFrom(parent, type, 0);

    /// <summary>Finds a box among the boxes that follow each other in <paramref name="parent"/>, from a position on.</summary>
    private static Box? FindFrom(ReadOnlySpan<byte> parent, string type, int from)
    {
        var position = from;
        while (position + 8 <= parent.Length)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(parent.Slice(position, 4));
            var headerSize = 8;
            if (size == 1 && position + 16 <= parent.Length)
            {
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(parent.Slice(position + 8, 8));
                headerSize = 16;
            }
            else if (size == 0) size = parent.Length - position;
            if (size < headerSize || position + size > parent.Length) return null;
            var name = parent.Slice(position + 4, 4);
            if (name[0] == type[0] && name[1] == type[1] && name[2] == type[2] && name[3] == type[3])
                return new Box(position + headerSize, (int)size - headerSize);
            position += (int)size;
        }
        return null;
    }

    /// <summary>mvhd and mdhd share a layout: version, flags, two dates, time scale, duration.</summary>
    private static (long Scale, long Duration) ScaleAndDuration(ReadOnlySpan<byte> box)
    {
        if (box.Length < 20) return (0, 0);
        if (box[0] == 1)
        {
            if (box.Length < 32) return (0, 0);
            return (BinaryPrimitives.ReadUInt32BigEndian(box.Slice(20, 4)), (long)BinaryPrimitives.ReadUInt64BigEndian(box.Slice(24, 8)));
        }
        return (BinaryPrimitives.ReadUInt32BigEndian(box.Slice(12, 4)), BinaryPrimitives.ReadUInt32BigEndian(box.Slice(16, 4)));
    }
}
