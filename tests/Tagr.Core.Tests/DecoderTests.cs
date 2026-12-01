using Tagr.Core.Audio;

namespace Tagr.Core.Tests;

public class DecoderTests
{
    /// <summary>An MPEG-1 Layer III 128 kbps 44.1 kHz frame header, then the given text inside the frame.</summary>
    private static string FileWithFirstFrame(string inside, byte[]? afterLame = null, bool id3 = true)
    {
        var bytes = new List<byte>();
        if (id3) bytes.AddRange([(byte)'I', (byte)'D', (byte)'3', 3, 0, 0, 0, 0, 0, 20, .. new byte[20]]);
        var frame = new byte[417];
        frame[0] = 0xFF; frame[1] = 0xFB; frame[2] = 0x90; frame[3] = 0x64;
        var text = System.Text.Encoding.ASCII.GetBytes(inside);
        text.CopyTo(frame, 36);
        if (afterLame is not null) afterLame.CopyTo(frame, 36 + text.Length);
        bytes.AddRange(frame);
        var path = Path.Combine(Path.GetTempPath(), $"tagr-decoder-{Guid.NewGuid():N}.mp3");
        File.WriteAllBytes(path, [.. bytes]);
        return path;
    }

    [Fact]
    public void Windows_decoder_is_lined_up_with_the_encoder_delay_from_the_lame_tag()
    {
        // "Info" header, then a LAME tag whose delay field (12 bits at byte 21 of the tag) says 576.
        var tag = new byte[30];
        System.Text.Encoding.ASCII.GetBytes("LAME3.100").CopyTo(tag, 0);
        tag[21] = 576 >> 4; tag[22] = (576 & 0xF) << 4;
        var path = FileWithFirstFrame("Info", tag);
        try { Assert.Equal(624 + 576, MediaFoundationReader.LeadSamples(path)); }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Windows_decoder_lead_without_a_lame_tag_or_without_a_header()
    {
        var info = FileWithFirstFrame("Info");
        var audio = FileWithFirstFrame("", id3: false);
        try
        {
            Assert.Equal(624, MediaFoundationReader.LeadSamples(info));
            Assert.Equal(-528, MediaFoundationReader.LeadSamples(audio));
        }
        finally { File.Delete(info); File.Delete(audio); }
    }
}
