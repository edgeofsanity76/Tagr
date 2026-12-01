using System.Runtime.InteropServices;

namespace Tagr.Core.Audio;

/// <summary>Decoded audio, read in blocks of interleaved float samples.</summary>
public interface IPcmReader : IDisposable
{
    int SampleRate { get; }
    int Channels { get; }

    /// <summary>How far through the song reading is (0 to 1), for progress.</summary>
    double Fraction { get; }

    /// <summary>Fills <paramref name="buffer"/> with interleaved samples; returns how many were written (0 at the end).</summary>
    int Read(float[] buffer);
}

/// <summary>
/// Opens MP3s for analysis: with Windows' own decoder (Media Foundation, several times faster) where available,
/// otherwise with the managed NLayer decoder.
/// </summary>
public static class Mp3Decoder
{
    /// <summary>Use Windows' decoder when it is available (tests can turn it off to compare).</summary>
    public static bool UseMediaFoundation { get; set; } = true;

    public static IPcmReader Open(string path)
    {
        if (UseMediaFoundation && OperatingSystem.IsWindowsVersionAtLeast(6, 1))
        {
            try
            {
                return new MediaFoundationReader(path);
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
            {
                // Fall back to NLayer (for example on Windows N without the media features).
            }
        }
        return new NLayerReader(path);
    }

    private sealed class NLayerReader(string path) : IPcmReader
    {
        private readonly NLayer.MpegFile _mp3 = new(path);
        public int SampleRate => _mp3.SampleRate;
        public int Channels => Math.Max(1, _mp3.Channels);
        public double Fraction => Math.Clamp(_mp3.Position / (double)Math.Max(1L, _mp3.Length), 0, 1);
        public int Read(float[] buffer) => _mp3.ReadSamples(buffer, 0, buffer.Length);
        public void Dispose() => _mp3.Dispose();
    }
}

/// <summary>
/// Decodes with Media Foundation's source reader to 32-bit float at the file's own rate and channels. Uses the COM
/// interfaces directly by their vtable slots (no extra packages).
/// </summary>
internal sealed unsafe class MediaFoundationReader : IPcmReader
{
    private static readonly object StartLock = new();
    private static bool _started;

    private static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");    // MF_MT_MAJOR_TYPE
    private static readonly Guid SubType = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");      // MF_MT_SUBTYPE
    private static readonly Guid Audio = new("73647561-0000-0010-8000-00aa00389b71");        // MFMediaType_Audio
    private static readonly Guid Float = new("00000003-0000-0010-8000-00aa00389b71");        // MFAudioFormat_Float
    private static readonly Guid Channelsattr = new("37e48bf5-645e-4c5b-89de-ada9e29b696a"); // MF_MT_AUDIO_NUM_CHANNELS
    private static readonly Guid RateAttr = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba");     // MF_MT_AUDIO_SAMPLES_PER_SECOND
    private static readonly Guid Duration = new("6c990d33-bb8e-477a-8598-0d5d96fcd88a");     // MF_PD_DURATION

    private const uint FirstAudioStream = 0xFFFFFFFD;
    private const uint AllStreams = 0xFFFFFFFE;
    private const uint MediaSource = 0xFFFFFFFF;
    private const uint EndOfStream = 0x2;

    private IntPtr _reader;
    private float[] _pending = [];
    private int _pendingStart, _pendingCount;
    private readonly double _duration; // 100-ns units
    private long _time;
    private bool _ended;

    /// <summary>Samples still to drop from the start (positive) or silence still to add (negative).</summary>
    private int _skip;

    /// <summary>Samples (all channels) kept back from the end, so the output ends where NLayer's does.</summary>
    private int _hold;

    /// <summary>
    /// How many samples Media Foundation's output runs behind NLayer's for this file, so it can be lined up exactly
    /// (beat positions then stay where they were, matching rekordbox's grids as before). Measured on 80 songs across
    /// the library, the audio otherwise identical: 624 samples when the file starts with a Xing/Info header, plus the
    /// encoder delay a LAME tag gives (Media Foundation honours it, NLayer doesn't); 528 samples ahead without a header.
    /// </summary>
    internal static int LeadSamples(string path) => Alignment(path).Lead;

    /// <summary>
    /// <see cref="LeadSamples"/>, and how many samples at the end NLayer leaves out that Media Foundation doesn't
    /// (exactly the encoder padding a LAME tag gives; 0 otherwise).
    /// </summary>
    internal static (int Lead, int Tail) Alignment(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            var id3 = new byte[10];
            long start = 0;
            if (file.Read(id3, 0, 10) == 10 && id3[0] == 'I' && id3[1] == 'D' && id3[2] == '3')
                start = 10 + ((id3[6] & 0x7F) << 21 | (id3[7] & 0x7F) << 14 | (id3[8] & 0x7F) << 7 | (id3[9] & 0x7F));
            file.Position = start;
            var data = new byte[16384];
            var n = file.Read(data, 0, data.Length);
            for (var pos = 0; pos + 4 <= n; pos++)
            {
                if (data[pos] != 0xFF || (data[pos + 1] & 0xE0) != 0xE0) continue;
                var layer = (data[pos + 1] >> 1) & 3;
                var bitrateIndex = data[pos + 2] >> 4;
                var rateIndex = (data[pos + 2] >> 2) & 3;
                if (((data[pos + 1] >> 3) & 3) == 1 || layer != 1 || bitrateIndex is 0 or 15 || rateIndex == 3) continue;
                // The first frame: an information frame (Xing/Info, maybe with a LAME tag), or already audio.
                var frame = System.Text.Encoding.ASCII.GetString(data, pos, Math.Min(400, n - pos));
                if (!frame.Contains("Xing") && !frame.Contains("Info")) return (-528, 0);
                var lame = frame.IndexOf("LAME", StringComparison.Ordinal);
                if (lame < 0 || pos + lame + 23 >= n) return (624, 0);
                var delay = (data[pos + lame + 21] << 4) | (data[pos + lame + 22] >> 4);
                var padding = ((data[pos + lame + 22] & 0xF) << 8) | data[pos + lame + 23];
                return (624 + delay, padding);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return (624, 0);
    }

    public int SampleRate { get; }
    public int Channels { get; }
    public double Fraction => _duration <= 0 ? 0 : Math.Clamp(_time / _duration, 0, 1);

    public MediaFoundationReader(string path)
    {
        var (lead, tail) = Alignment(path);
        lock (StartLock)
        {
            if (!_started)
            {
                Check(MFStartup(0x20070, 0)); // MF_VERSION, full startup
                _started = true;
            }
        }
        CoInitializeEx(IntPtr.Zero, 0); // COINIT_MULTITHREADED; already initialised is fine
        Check(MFCreateSourceReaderFromURL(path, IntPtr.Zero, out _reader));
        try
        {
            // Only the audio stream, decoded to float.
            Call(_reader, 4, AllStreams, 0);       // SetStreamSelection(all, false)
            Call(_reader, 4, FirstAudioStream, 1); // SetStreamSelection(audio, true)
            Check(MFCreateMediaType(out var type));
            try
            {
                SetGuid(type, MajorType, Audio);
                SetGuid(type, SubType, Float);
                var vt = *(IntPtr**)_reader;
                Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, int>)vt[7])(_reader, FirstAudioStream, IntPtr.Zero, type));
            }
            finally { Release(type); }

            IntPtr current;
            var v = *(IntPtr**)_reader;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)v[6])(_reader, FirstAudioStream, &current));
            try
            {
                Channels = (int)GetUInt32(current, Channelsattr);
                SampleRate = (int)GetUInt32(current, RateAttr);
            }
            finally { Release(current); }
            if (Channels <= 0 || SampleRate <= 0) throw new InvalidOperationException("No audio format.");
            _skip = lead * Channels;
            _hold = tail * Channels;

            // Duration (PROPVARIANT holding a VT_UI8), for progress only.
            var prop = stackalloc byte[24];
            new Span<byte>(prop, 24).Clear();
            var g = Duration;
            if (((delegate* unmanaged[Stdcall]<IntPtr, uint, Guid*, byte*, int>)v[12])(_reader, MediaSource, &g, prop) >= 0)
            {
                _duration = *(ulong*)(prop + 8);
                PropVariantClear(prop);
            }
        }
        catch
        {
            Release(_reader);
            _reader = IntPtr.Zero;
            throw;
        }
    }

    public int Read(float[] buffer)
    {
        var written = 0;
        // Media Foundation is ahead of NLayer for this file: start with that much silence.
        while (_skip < 0 && written < buffer.Length) { buffer[written++] = 0; _skip++; }
        while (written < buffer.Length)
        {
            // Keep the last few samples back until the end is known; at the end they are dropped.
            while (_pendingCount <= _hold && NextSample()) { }
            var available = _pendingCount - _hold;
            if (available <= 0) break;
            var n = Math.Min(available, buffer.Length - written);
            Array.Copy(_pending, _pendingStart, buffer, written, n);
            _pendingStart += n;
            _pendingCount -= n;
            written += n;
        }
        // Whole frames only (all channels of the last sample).
        return written - written % Channels;
    }

    /// <summary>Reads the next decoded block into <see cref="_pending"/>; false at the end.</summary>
    private bool NextSample()
    {
        while (!_ended)
        {
            uint index, flags;
            long time;
            IntPtr sample;
            var vt = *(IntPtr**)_reader;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint*, uint*, long*, IntPtr*, int>)vt[9])(
                _reader, FirstAudioStream, 0, &index, &flags, &time, &sample));
            if ((flags & EndOfStream) != 0) _ended = true;
            if (sample == IntPtr.Zero) continue;
            try
            {
                _time = time;
                IntPtr buffer;
                var sv = *(IntPtr**)sample;
                Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)sv[41])(sample, &buffer)); // ConvertToContiguousBuffer
                try
                {
                    byte* data;
                    uint max, length;
                    var bv = *(IntPtr**)buffer;
                    Check(((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, int>)bv[3])(buffer, &data, &max, &length)); // Lock
                    try
                    {
                        var floats = (int)(length / 4);
                        var drop = Math.Clamp(_skip, 0, floats);
                        _skip -= drop;
                        // Append after what is still waiting (moved to the front).
                        if (_pendingStart > 0 && _pendingCount > 0) Array.Copy(_pending, _pendingStart, _pending, 0, _pendingCount);
                        _pendingStart = 0;
                        if (_pending.Length < _pendingCount + floats) Array.Resize(ref _pending, Math.Max(_pendingCount + floats, 16384));
                        new ReadOnlySpan<float>(data + drop * 4, floats - drop).CopyTo(_pending.AsSpan(_pendingCount));
                        _pendingCount += floats - drop;
                        if (floats - drop <= 0) continue;
                    }
                    finally { ((delegate* unmanaged[Stdcall]<IntPtr, int>)bv[4])(buffer); } // Unlock
                }
                finally { Release(buffer); }
            }
            finally { Release(sample); }
            return true;
        }
        return false;
    }

    public void Dispose()
    {
        if (_reader == IntPtr.Zero) return;
        Release(_reader);
        _reader = IntPtr.Zero;
    }

    private static void Call(IntPtr obj, int slot, uint a, int b)
    {
        var vt = *(IntPtr**)obj;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, int, int>)vt[slot])(obj, a, b));
    }

    private static void SetGuid(IntPtr attributes, Guid key, Guid value)
    {
        var vt = *(IntPtr**)attributes;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)vt[24])(attributes, &key, &value)); // SetGUID
    }

    private static uint GetUInt32(IntPtr attributes, Guid key)
    {
        uint value;
        var vt = *(IntPtr**)attributes;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint*, int>)vt[7])(attributes, &key, &value)); // GetUINT32
        return value;
    }

    private static void Release(IntPtr obj)
    {
        if (obj == IntPtr.Zero) return;
        var vt = *(IntPtr**)obj;
        ((delegate* unmanaged[Stdcall]<IntPtr, uint>)vt[2])(obj);
    }

    private static void Check(int hr)
    {
        if (hr < 0) throw new COMException("Media Foundation couldn't decode the file.", hr);
    }

    [DllImport("mfplat.dll")] private static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(out IntPtr type);
    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)] private static extern int MFCreateSourceReaderFromURL(string url, IntPtr attributes, out IntPtr reader);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(byte* prop);
    [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr reserved, uint flags);
}
