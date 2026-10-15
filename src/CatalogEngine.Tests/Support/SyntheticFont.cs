using System.Buffers.Binary;
using System.Text;

namespace CatalogEngine.Tests.Support;

/// <summary>
/// Builds a minimal TrueType font in memory whose glyphs are plain boxes.
/// </summary>
/// <remarks>
/// The standard 14 PDF fonts cannot encode Ş, Ğ, İ, ı or ₺, and committing a real font file would add a third-party
/// license to the repository. PdfPig embeds this font and writes a ToUnicode map, so text extracted from the PDF is
/// the exact Unicode that was written, which is all the reader tests need. Rendered, every letter is a box.
/// </remarks>
internal static class SyntheticFont
{
    /// <summary>Printable ASCII plus the Turkish letters and symbols the tests use.</summary>
    public const string Characters =
        " !\"#$%&'()*+,-./0123456789:;<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[\\]^_`abcdefghijklmnopqrstuvwxyz{|}~" +
        "ÇçĞğİıÖöŞşÜü₺€–";

    private const ushort UnitsPerEm = 1000;
    private const short CapHeight = 700;

    private static readonly Lazy<byte[]> Cached = new(() => Create(Characters));

    /// <summary>The font covering <see cref="Characters"/>.</summary>
    public static byte[] Bytes => Cached.Value;

    public static byte[] Create(string characters)
    {
        var chars = characters.Distinct().Order().ToList();
        var widths = new List<int> { 500 };  // glyph 0 is .notdef
        widths.AddRange(chars.Select(Width));

        var tables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["head"] = Head(),
            ["hhea"] = Hhea(widths),
            ["maxp"] = Maxp(widths.Count),
            ["hmtx"] = Hmtx(widths),
            ["cmap"] = Cmap(chars),
            ["name"] = Name(),
            ["post"] = Post(),
            ["OS/2"] = Os2(),
        };
        var (glyf, loca) = Glyphs(chars, widths);
        tables["glyf"] = glyf;
        tables["loca"] = loca;
        return Assemble(tables);
    }

    private static int Width(char c) => c switch
    {
        ' ' => 278,
        '.' or ',' or ':' or ';' or '\'' or '|' or '!' or 'i' or 'l' or 'ı' or 'j' or 'I' or 'İ' => 278,
        >= '0' and <= '9' => 556,
        _ when char.IsUpper(c) => 667,
        _ => 556,
    };

    private static (byte[] Glyf, byte[] Loca) Glyphs(List<char> chars, List<int> widths)
    {
        var glyf = new Writer();
        var offsets = new List<uint> { 0, 0 };  // .notdef is empty
        for (var i = 0; i < chars.Count; i++)
        {
            if (chars[i] != ' ')
            {
                // One rectangular contour: four on-curve points, coordinates as int16 deltas.
                short x0 = 50, y0 = 0, x1 = (short)(widths[i + 1] - 50), y1 = CapHeight;
                glyf.I16(1).I16(x0).I16(y0).I16(x1).I16(y1);
                glyf.U16(3).U16(0);
                glyf.U8(1).U8(1).U8(1).U8(1);
                glyf.I16(x0).I16((short)(x1 - x0)).I16(0).I16((short)(x0 - x1));
                glyf.I16(y0).I16(0).I16((short)(y1 - y0)).I16(0);
                glyf.Align();
            }

            offsets.Add((uint)glyf.Length);
        }

        var loca = new Writer();
        foreach (var offset in offsets)
        {
            loca.U32(offset);
        }

        return (glyf.ToArray(), loca.ToArray());
    }

    private static byte[] Head() => new Writer()
        .U32(0x00010000).U32(0x00010000).U32(0).U32(0x5F0F3CF5)
        .U16(0x000B).U16(UnitsPerEm).I64(0).I64(0)
        .I16(0).I16(-200).I16(1000).I16(800)
        .U16(0).U16(8).I16(2)
        .I16(1)  // long loca offsets
        .I16(0).ToArray();

    private static byte[] Hhea(List<int> widths) => new Writer()
        .U32(0x00010000).I16(800).I16(-200).I16(0)
        .U16((ushort)widths.Max()).I16(0).I16(0).I16(1000)
        .I16(1).I16(0).I16(0).I16(0).I16(0).I16(0).I16(0)
        .I16(0).U16((ushort)widths.Count).ToArray();

    private static byte[] Maxp(int glyphCount) => new Writer()
        .U32(0x00010000).U16((ushort)glyphCount).U16(4).U16(1).U16(0).U16(0)
        .U16(2).U16(0).U16(0).U16(0).U16(0).U16(0).U16(0).U16(0).U16(0).ToArray();

    private static byte[] Hmtx(List<int> widths)
    {
        var hmtx = new Writer();
        foreach (var width in widths)
        {
            hmtx.U16((ushort)width).I16(50);
        }

        return hmtx.ToArray();
    }

    /// <summary>Format 4 Unicode map with one segment per character (plus the required 0xFFFF terminator).</summary>
    private static byte[] Cmap(List<char> chars)
    {
        var segments = chars.Select((c, i) => (Code: (ushort)c, Delta: (short)(i + 1 - c))).ToList();
        segments.Add((0xFFFF, 1));
        var count = segments.Count;
        var log = (int)Math.Floor(Math.Log2(count));
        var searchRange = 2 * (1 << log);

        var table = new Writer().U16(4).U16((ushort)(16 + (count * 8))).U16(0)
            .U16((ushort)(count * 2)).U16((ushort)searchRange).U16((ushort)log).U16((ushort)((count * 2) - searchRange));
        segments.ForEach(s => table.U16(s.Code));
        table.U16(0);
        segments.ForEach(s => table.U16(s.Code));
        segments.ForEach(s => table.I16(s.Delta));
        segments.ForEach(_ => table.U16(0));

        return new Writer().U16(0).U16(1).U16(3).U16(1).U32(12).Bytes(table.ToArray()).ToArray();
    }

    private static byte[] Name()
    {
        (ushort Id, string Text)[] names = [(1, "Synthetic"), (2, "Regular"), (4, "Synthetic Regular"), (6, "Synthetic-Regular")];
        var header = new Writer().U16(0).U16((ushort)names.Length).U16((ushort)(6 + (12 * names.Length)));
        var strings = new Writer();
        foreach (var (id, text) in names)
        {
            var bytes = Encoding.BigEndianUnicode.GetBytes(text);
            header.U16(3).U16(1).U16(0x0409).U16(id).U16((ushort)bytes.Length).U16((ushort)strings.Length);
            strings.Bytes(bytes);
        }

        return header.Bytes(strings.ToArray()).ToArray();
    }

    private static byte[] Post() => new Writer()
        .U32(0x00030000).U32(0).I16(-100).I16(50).U32(0).U32(0).U32(0).U32(0).U32(0).ToArray();

    private static byte[] Os2()
    {
        var os2 = new Writer()
            .U16(4).I16(500).U16(400).U16(5).U16(0)
            .I16(650).I16(600).I16(0).I16(75).I16(650).I16(600).I16(0).I16(350)
            .I16(50).I16(250).I16(0);
        for (var i = 0; i < 10; i++)
        {
            os2.U8(0);  // PANOSE
        }

        return os2.U32(0).U32(0).U32(0).U32(0).Bytes("NONE"u8.ToArray())
            .U16(0x40).U16(0x20).U16(0xFFFF)
            .I16(800).I16(-200).I16(0).U16(800).U16(200)
            .U32(1).U32(0).I16(500).I16(CapHeight).U16(0).U16(0x20).U16(1).ToArray();
    }

    private static byte[] Assemble(SortedDictionary<string, byte[]> tables)
    {
        var count = tables.Count;
        var log = (int)Math.Floor(Math.Log2(count));
        var searchRange = (1 << log) * 16;
        var font = new Writer().U32(0x00010000).U16((ushort)count).U16((ushort)searchRange).U16((ushort)log).U16((ushort)((count * 16) - searchRange));

        var body = new Writer();
        var offset = 12 + (16 * count);
        foreach (var (tag, data) in tables)
        {
            font.Bytes(Encoding.ASCII.GetBytes(tag)).U32(Checksum(data)).U32((uint)(offset + body.Length)).U32((uint)data.Length);
            body.Bytes(data).Align();
        }

        return font.Bytes(body.ToArray()).ToArray();
    }

    private static uint Checksum(byte[] data)
    {
        uint sum = 0;
        for (var i = 0; i < data.Length; i += 4)
        {
            uint word = 0;
            for (var k = 0; k < 4; k++)
            {
                word = (word << 8) | (i + k < data.Length ? data[i + k] : 0u);
            }

            sum += word;
        }

        return sum;
    }

    /// <summary>Big-endian writer, as every TrueType table is big-endian.</summary>
    private sealed class Writer
    {
        private readonly MemoryStream _stream = new();

        public int Length => (int)_stream.Length;

        public Writer U8(byte value)
        {
            _stream.WriteByte(value);
            return this;
        }

        public Writer U16(ushort value)
        {
            Span<byte> buffer = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(buffer, value);
            _stream.Write(buffer);
            return this;
        }

        public Writer I16(short value)
        {
            Span<byte> buffer = stackalloc byte[2];
            BinaryPrimitives.WriteInt16BigEndian(buffer, value);
            _stream.Write(buffer);
            return this;
        }

        public Writer U32(uint value)
        {
            Span<byte> buffer = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(buffer, value);
            _stream.Write(buffer);
            return this;
        }

        public Writer I64(long value)
        {
            Span<byte> buffer = stackalloc byte[8];
            BinaryPrimitives.WriteInt64BigEndian(buffer, value);
            _stream.Write(buffer);
            return this;
        }

        public Writer Bytes(byte[] value)
        {
            _stream.Write(value);
            return this;
        }

        /// <summary>Pads to a four-byte boundary, which glyphs and tables must start on.</summary>
        public Writer Align()
        {
            while (_stream.Length % 4 != 0)
            {
                _stream.WriteByte(0);
            }

            return this;
        }

        public byte[] ToArray() => _stream.ToArray();
    }
}
