using System.Text;

namespace Tagr.Core.Rekordbox;

/// <summary>
/// The string encoding used inside rekordbox's export.pdb ("DeviceSQL"), as documented by Deep Symmetry's crate-digger
/// and the rekordcrate project:
/// short ASCII (up to 126 bytes): one byte ((len + 1) &lt;&lt; 1) | 1, then the bytes;
/// long ASCII: 0x40, u16 length (content + 4), 0x00, then the bytes;
/// anything else: 0x90, u16 length (UTF-16 bytes + 4), 0x00, then UTF-16LE.
/// </summary>
public static class DeviceSqlString
{
    public const int MaxShortLength = 126;

    public static byte[] Encode(string? value)
    {
        value ??= "";
        var ascii = value.All(c => c < 0x80);
        if (ascii && value.Length <= MaxShortLength)
        {
            var bytes = new byte[value.Length + 1];
            bytes[0] = (byte)(((value.Length + 1) << 1) | 1);
            Encoding.ASCII.GetBytes(value, 0, value.Length, bytes, 1);
            return bytes;
        }

        var content = ascii ? Encoding.ASCII.GetBytes(value) : Encoding.Unicode.GetBytes(value);
        if (content.Length + 4 > ushort.MaxValue) throw new ArgumentException("String is too long for the rekordbox database.", nameof(value));
        var result = new byte[content.Length + 4];
        result[0] = ascii ? (byte)0x40 : (byte)0x90;
        BitConverter.TryWriteBytes(result.AsSpan(1, 2), (ushort)(content.Length + 4));
        result[3] = 0;
        content.CopyTo(result, 4);
        return result;
    }

    /// <summary>True when the encoded form is UTF-16, which rekordbox aligns to 4 bytes within a row.</summary>
    public static bool IsWide(byte[] encoded) => encoded.Length > 0 && encoded[0] == 0x90;

    /// <summary>Decodes a string at <paramref name="offset"/> (used by tests to read back what was written).</summary>
    public static string Decode(ReadOnlySpan<byte> data, int offset)
    {
        var kind = data[offset];
        if (kind == 0x40 || kind == 0x90)
        {
            var length = BitConverter.ToUInt16(data.Slice(offset + 1, 2));
            var content = data.Slice(offset + 4, length - 4);
            return kind == 0x40 ? Encoding.ASCII.GetString(content) : Encoding.Unicode.GetString(content);
        }
        var len = (kind >> 1) - 1;
        return Encoding.ASCII.GetString(data.Slice(offset + 1, len));
    }
}
