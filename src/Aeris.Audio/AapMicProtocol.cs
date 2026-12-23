using System.Buffers.Binary;

namespace Aeris.Audio;

public readonly record struct AapMicAccessUnit(uint Timestamp24kHz, int Offset, int Length);

public readonly record struct AapAudioStateReport(bool CallAudioBit, bool MicStreamingBit);

/// <summary>
/// AAP 0x58 stereo-mic packet builder/parser &amp; 0x0E audio-state parser (W11).
/// Packet layouts aligned with WPods MicPipeline (GPL-3.0).
/// </summary>
public static class AapMicProtocol
{
    public const int AudioHeaderLength = 22;
    public const int RecordHeaderLength = 5; // u32 LE timestamp + u8 AU length
    public const uint AuTicks24kHz = 180;    // 180 ticks @ 24 kHz = 7.5 ms = 360 samples @ 48 kHz
    public const int SamplesPerAu48kHz = 360;

    /// <summary>Starts the AirPods H2 studio-quality 0x58 mic stream while keeping A2DP stereo active.</summary>
    public static byte[] BuildStartMicrophone() =>
    [
        0x04, 0x00, 0x04, 0x00, 0x58, 0x00,
        0x00, 0x00, 0x09, 0x00, 0x00, 0x01,
        0x82, 0x00, 0x00, 0x00, 0x04, 0x96, 0x00
    ];

    /// <summary>AACP_STOP_AUDIO (0x58 STOP).</summary>
    public static byte[] BuildStopMicrophone() =>
    [
        0x04, 0x00, 0x04, 0x00, 0x58, 0x00,
        0x00, 0x00, 0x02, 0x00, 0x03, 0x01
    ];

    public static bool TryParseAudioState(ReadOnlySpan<byte> packet, out AapAudioStateReport report)
    {
        report = default;
        if (packet.Length < 13 || packet[0] != 0x04 || packet[2] != 0x04 || packet[4] != 0x0E || packet[5] != 0x00)
            return false;

        byte bits = packet[12];
        report = new AapAudioStateReport(
            CallAudioBit: (bits & 0x01) != 0,
            MicStreamingBit: (bits & 0x20) != 0);
        return true;
    }

    public static bool IsMicAudioFrame(ReadOnlySpan<byte> packet) =>
        packet.Length >= AudioHeaderLength &&
        packet[0] == 0x04 && packet[1] == 0x00 &&
        packet[2] == 0x04 && packet[3] == 0x00 &&
        packet[4] == 0x58 && packet[5] == 0x00 &&
        packet[6] == 0x01 && packet[7] == 0x00;

    /// <summary>
    /// Extracts zero-copy Access Unit slices from an inbound 0x58 AAP mic packet.
    /// </summary>
    public static int ParseAccessUnits(ReadOnlySpan<byte> packet, Span<AapMicAccessUnit> destination)
    {
        if (!IsMicAudioFrame(packet))
            return 0;

        int pos = AudioHeaderLength;
        int count = 0;
        while (pos + RecordHeaderLength <= packet.Length && count < destination.Length)
        {
            uint ts = BinaryPrimitives.ReadUInt32LittleEndian(packet.Slice(pos, 4));
            int len = packet[pos + 4];
            pos += RecordHeaderLength;
            if (len == 0 || pos + len > packet.Length)
                break;

            destination[count++] = new AapMicAccessUnit(ts, pos, len);
            pos += len;
        }
        return count;
    }

    /// <summary>
    /// Minimal G.711/CVSD-compatible linear upsampler (8 kHz -> 48 kHz mono) for W16 HD Voice CVSD fallback
    /// when AirPods negotiate HFP codec ID 1 (mandatory CVSD) and no native LC3/mSBC decoder is installed.
    /// </summary>
    public static int Upsample8kTo48k(ReadOnlySpan<short> pcm8k, Span<short> pcm48k)
    {
        int outCount = 0;
        for (int i = 0; i < pcm8k.Length && outCount + 6 <= pcm48k.Length; i++)
        {
            short cur = pcm8k[i];
            short next = i + 1 < pcm8k.Length ? pcm8k[i + 1] : cur;
            for (int k = 0; k < 6; k++)
            {
                pcm48k[outCount++] = (short)(cur + ((next - cur) * k) / 6);
            }
        }
        return outCount;
    }
}
