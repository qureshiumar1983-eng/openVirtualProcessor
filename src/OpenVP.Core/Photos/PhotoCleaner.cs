using System.Buffers.Binary;

namespace OpenVP.Core.Photos;

/// <summary>A picture that can't be kept. The message is for the person who sent it.</summary>
public sealed class PhotoException(string message) : Exception(message);

/// <param name="Type"><c>image/jpeg</c>, <c>image/png</c> or <c>image/webp</c>, from the content.</param>
/// <param name="Width">As it is shown: a photo that was taken sideways is already turned.</param>
public sealed record CleanPhoto(byte[] Data, string Type, int Width, int Height);

/// <summary>
/// Takes a JPEG, PNG or WebP apart and writes it again with only the parts that draw the picture. Everything else is left out: the place and time it was taken, the
/// camera, previews, comments, colour profiles, the film of a "live" photo and whatever was put behind the end. The one thing kept from EXIF is which way up a JPEG
/// goes. The picture itself isn't decoded, so nothing is lost; a file that isn't whole, isn't one of the three or is too large is refused.
/// Cleaning a clean picture gives the same bytes.
/// </summary>
public static class PhotoCleaner
{
    public const int MaxBytes = 5 * 1024 * 1024, MaxSide = 8000;
    public const long MaxPixels = 24_000_000;
    private const int MaxScans = 64;

    private static readonly byte[] PngStart = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static CleanPhoto Clean(ReadOnlySpan<byte> d)
    {
        if (d.Length > MaxBytes) throw new PhotoException($"The picture is too large ({MaxBytes / 1024 / 1024} MB at most).");
        if (d.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])) return Jpeg(d);
        if (d.StartsWith(PngStart)) return Png(d);
        if (d.Length > 12 && d.StartsWith("RIFF"u8) && d[8..].StartsWith("WEBP"u8)) return WebP(d);
        throw new PhotoException("That isn't a JPEG, PNG or WebP picture.");
    }

    private static PhotoException Broken() => new("The picture is damaged or not complete.");
    private static PhotoException Unusual() => new("This kind of picture can't be used. Save it as an ordinary JPEG or PNG first.");

    private static void Size(int w, int h)
    {
        if (w < 1 || h < 1) throw Broken();
        if (w > MaxSide || h > MaxSide || (long)w * h > MaxPixels) throw new PhotoException($"The picture has too many pixels ({w} × {h}). Make it smaller first: at most {MaxPixels / 1_000_000} million, and {MaxSide} on a side.");
    }

    // ------------------------------------------------------------------ JPEG

    private static CleanPhoto Jpeg(ReadOnlySpan<byte> d)
    {
        using var body = new MemoryStream(d.Length);
        int at = 2, w = 0, h = 0, turned = 0, scans = 0;
        while (true)
        {
            if (at + 1 >= d.Length || d[at] != 0xFF) throw Broken();
            while (at < d.Length && d[at] == 0xFF) at++;
            if (at >= d.Length) throw Broken();
            int marker = d[at++];
            if (marker == 0xD9) { if (scans == 0) throw Broken(); break; }
            if (at + 2 > d.Length) throw Broken();
            var len = BinaryPrimitives.ReadUInt16BigEndian(d[at..]);
            if (len < 2 || at + len > d.Length) throw Broken();
            var seg = d.Slice(at + 2, len - 2);
            var keep = false;
            switch (marker)
            {
                case 0xC0 or 0xC1 or 0xC2:
                    if (w != 0 || seg.Length < 6) throw Broken();
                    if (seg[0] != 8 || seg[5] is not (1 or 3 or 4)) throw Unusual();
                    (h, w) = (BinaryPrimitives.ReadUInt16BigEndian(seg[1..]), BinaryPrimitives.ReadUInt16BigEndian(seg[3..]));
                    Size(w, h);
                    keep = true;
                    break;
                case 0xC4 or 0xDB or 0xDD: keep = true; break;
                case 0xDA:
                    if (w == 0 || ++scans > MaxScans) throw Broken();
                    keep = true;
                    break;
                case 0xEE: keep = seg.Length == 12 && seg.StartsWith("Adobe"u8); break; // how the colours are stored
                case 0xE1: if (turned == 0) turned = Orientation(seg); break;
                case (>= 0xE0 and <= 0xEF) or 0xFE: break;
                default: throw Unusual();
            }
            if (keep) { body.WriteByte(0xFF); body.WriteByte((byte)marker); body.Write(d.Slice(at, len)); }
            at += len;
            if (marker != 0xDA) continue;
            // The picture's data goes on to the next real marker.
            var from = at;
            while (true)
            {
                var next = d[at..].IndexOf((byte)0xFF);
                if (next < 0 || at + next + 1 >= d.Length) throw Broken();
                at += next;
                if (d[at + 1] is 0 or (>= 0xD0 and <= 0xD7)) { at += 2; continue; }
                if (d[at + 1] == 0xFF) { at++; continue; }
                break;
            }
            body.Write(d[from..at]);
        }
        using var o = new MemoryStream((int)body.Length + 64);
        o.Write([0xFF, 0xD8]);
        if (turned > 1) o.Write([0xFF, 0xE1, 0, 34, .. "Exif\0\0MM\0*"u8, 0, 0, 0, 8, 0, 1, 1, 0x12, 0, 3, 0, 0, 0, 1, 0, (byte)turned, 0, 0, 0, 0, 0, 0]);
        body.WriteTo(o);
        o.Write([0xFF, 0xD9]);
        return new(o.ToArray(), "image/jpeg", turned >= 5 ? h : w, turned >= 5 ? w : h);
    }

    /// <summary>Which way up, 1 to 8, or 0 when it doesn't say.</summary>
    private static int Orientation(ReadOnlySpan<byte> seg)
    {
        if (!seg.StartsWith("Exif\0\0"u8) || seg.Length < 14) return 0;
        var t = seg[6..];
        var little = t.StartsWith("II"u8);
        if (!little && !t.StartsWith("MM"u8)) return 0;
        var ifd = little ? BinaryPrimitives.ReadUInt32LittleEndian(t[4..]) : BinaryPrimitives.ReadUInt32BigEndian(t[4..]);
        if (ifd > t.Length - 2) return 0;
        int Short(ReadOnlySpan<byte> s) => little ? BinaryPrimitives.ReadUInt16LittleEndian(s) : BinaryPrimitives.ReadUInt16BigEndian(s);
        var at = (int)ifd;
        var n = Short(t[at..]);
        for (at += 2; n > 0 && at + 12 <= t.Length; n--, at += 12)
            if (Short(t[at..]) == 0x112) return Short(t[(at + 2)..]) == 3 && Short(t[(at + 8)..]) is >= 1 and <= 8 and var o ? o : 0;
        return 0;
    }

    // ------------------------------------------------------------------ PNG

    private static CleanPhoto Png(ReadOnlySpan<byte> d)
    {
        using var o = new MemoryStream(d.Length);
        o.Write(PngStart);
        int at = 8, w = 0, h = 0;
        var data = false;
        while (true)
        {
            if (at + 12 > d.Length) throw Broken();
            var len = BinaryPrimitives.ReadUInt32BigEndian(d[at..]);
            if (len > d.Length - at - 12) throw Broken();
            var whole = d.Slice(at, (int)len + 12);
            var type = whole.Slice(4, 4);
            var first = at == 8;
            at += whole.Length;
            if (first != type.SequenceEqual("IHDR"u8)) throw Broken();
            if (first)
            {
                if (len != 13) throw Broken();
                var (ww, hh) = (BinaryPrimitives.ReadUInt32BigEndian(whole[8..]), BinaryPrimitives.ReadUInt32BigEndian(whole[12..]));
                (w, h) = ((int)Math.Min(ww, int.MaxValue), (int)Math.Min(hh, int.MaxValue));
                Size(w, h);
            }
            var end = type.SequenceEqual("IEND"u8);
            var pixels = type.SequenceEqual("IDAT"u8);
            data |= pixels;
            if (first || end || pixels || type.SequenceEqual("PLTE"u8) || type.SequenceEqual("tRNS"u8) || type.SequenceEqual("gAMA"u8) || type.SequenceEqual("cHRM"u8) || type.SequenceEqual("sRGB"u8))
            {
                if (Crc(whole[4..^4]) != BinaryPrimitives.ReadUInt32BigEndian(whole[^4..]) || (end && len != 0)) throw Broken();
                o.Write(whole);
            }
            else if ((type[0] & 0x20) == 0) throw Unusual(); // a part that a viewer has to understand
            if (!end) continue;
            return data ? new(o.ToArray(), "image/png", w, h) : throw Broken();
        }
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n => { var c = (uint)n; for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1; return c; }).ToArray();

    private static uint Crc(ReadOnlySpan<byte> d)
    {
        var c = uint.MaxValue;
        foreach (var b in d) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return ~c;
    }

    // ------------------------------------------------------------------ WebP

    private static CleanPhoto WebP(ReadOnlySpan<byte> d)
    {
        var size = BinaryPrimitives.ReadUInt32LittleEndian(d[4..]);
        if (size < 4 || size > d.Length - 8) throw Broken();
        d = d[..((int)size + 8)];
        ReadOnlySpan<byte> alpha = default, picture = default;
        int w = 0, h = 0, cw = 0, ch = 0;
        for (var at = 12; at < d.Length;)
        {
            if (at + 8 > d.Length) throw Broken();
            var len = BinaryPrimitives.ReadUInt32LittleEndian(d[(at + 4)..]);
            if (len > d.Length - at - 8) throw Broken();
            var type = d.Slice(at, 4);
            var seg = d.Slice(at + 8, (int)len);
            var whole = d.Slice(at, (int)len + 8);
            at += (int)len + 8 + (int)(len & 1);
            if (type.SequenceEqual("VP8X"u8))
            {
                if (seg.Length < 10 || cw != 0 || !picture.IsEmpty) throw Broken();
                if ((seg[0] & 2) != 0) throw new PhotoException("Moving pictures can't be used.");
                (cw, ch) = ((seg[4] | seg[5] << 8 | seg[6] << 16) + 1, (seg[7] | seg[8] << 8 | seg[9] << 16) + 1);
            }
            else if (type.SequenceEqual("ALPH"u8)) alpha = whole;
            else if (type.SequenceEqual("VP8 "u8))
            {
                if (!picture.IsEmpty || seg.Length < 10 || (seg[0] & 1) != 0 || seg[3] != 0x9D || seg[4] != 1 || seg[5] != 0x2A) throw Broken();
                (w, h) = ((seg[6] | seg[7] << 8) & 0x3FFF, (seg[8] | seg[9] << 8) & 0x3FFF);
                picture = whole;
            }
            else if (type.SequenceEqual("VP8L"u8))
            {
                if (!picture.IsEmpty || seg.Length < 5 || seg[0] != 0x2F) throw Broken();
                var bits = BinaryPrimitives.ReadUInt32LittleEndian(seg[1..]);
                (w, h) = ((int)(bits & 0x3FFF) + 1, (int)(bits >> 14 & 0x3FFF) + 1);
                picture = whole;
                alpha = default; // it has its own
            }
        }
        if (picture.IsEmpty || (cw != 0 && (cw != w || ch != h))) throw Broken();
        Size(w, h);
        if (cw == 0) alpha = default;
        using var o = new MemoryStream(d.Length);
        o.Write("RIFF\0\0\0\0WEBP"u8);
        void Put(ReadOnlySpan<byte> chunk) { o.Write(chunk); if ((chunk.Length & 1) != 0) o.WriteByte(0); }
        if (!alpha.IsEmpty)
        {
            Put([.. "VP8X"u8, 10, 0, 0, 0, 0x10, 0, 0, 0, (byte)(w - 1), (byte)(w - 1 >> 8), 0, (byte)(h - 1), (byte)(h - 1 >> 8), 0]);
            Put(alpha);
        }
        Put(picture);
        var all = o.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(all.AsSpan(4), (uint)all.Length - 8);
        return new(all, "image/webp", w, h);
    }
}
