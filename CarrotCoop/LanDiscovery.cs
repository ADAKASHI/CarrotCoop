using System;
using System.Text;

namespace CarrotCoop;

internal static class LanDiscovery
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static byte[] Encode(string name)
    {
        name = string.IsNullOrWhiteSpace(name) ? Environment.UserName : name.Trim();
        if (name.Length == 0) name = "CarrotCoop host";
        var bytes = Utf8.GetBytes(name);
        while (bytes.Length > 64) bytes = Utf8.GetBytes(name = name[..^1]);
        var packet = new byte[5 + bytes.Length];
        packet[0] = (byte)'Q'; packet[1] = (byte)'C'; packet[2] = (byte)'L'; packet[3] = 1;
        packet[4] = (byte)bytes.Length;
        bytes.CopyTo(packet, 5);
        return packet;
    }

    internal static bool TryDecode(ReadOnlySpan<byte> packet, out string name)
    {
        name = null;
        if (packet.Length < 6 || packet[0] != (byte)'Q' || packet[1] != (byte)'C' || packet[2] != (byte)'L' || packet[3] != 1)
            return false;
        int length = packet[4];
        if (length == 0 || packet.Length != 5 + length) return false;
        try { name = Utf8.GetString(packet[5..]); return true; }
        catch (DecoderFallbackException) { return false; }
    }
}
