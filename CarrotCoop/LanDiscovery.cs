using System;
using System.Buffers.Binary;
using System.Net;
using System.Text;

namespace CarrotCoop;

internal sealed class LanHost
{
    internal string Version;
    internal int GamePort;
    internal string Name;
    internal int Players;
    internal int MaxPlayers;
    internal uint Nonce;
    internal IPEndPoint EndPoint;
    internal double LastSeen;
    internal int PingMs;
}

internal static class LanDiscovery
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static byte[] EncodeQuery(uint nonce)
    {
        var packet = new byte[8];
        packet[0] = (byte)'Q'; packet[1] = (byte)'C'; packet[2] = (byte)'Q'; packet[3] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), nonce);
        return packet;
    }

    internal static bool TryDecodeQuery(ReadOnlySpan<byte> packet, out uint nonce)
    {
        nonce = 0;
        if (packet.Length != 8 || packet[0] != (byte)'Q' || packet[1] != (byte)'C' || packet[2] != (byte)'Q' || packet[3] != 1)
            return false;
        nonce = BinaryPrimitives.ReadUInt32LittleEndian(packet[4..]);
        return true;
    }

    internal static byte[] EncodeResponse(LanHost host)
    {
        if (host.GamePort is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(host.GamePort));
        if (host.MaxPlayers is < 1 or > 8 || host.Players < 0 || host.Players > host.MaxPlayers)
            throw new ArgumentOutOfRangeException(nameof(host.Players));
        var version = TextBytes(host.Version, "0.0.0", 32);
        var name = TextBytes(host.Name, Environment.UserName, 64);
        var packet = new byte[14 + version.Length + name.Length];
        packet[0] = (byte)'Q'; packet[1] = (byte)'C'; packet[2] = (byte)'L'; packet[3] = 2;
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), host.Nonce);
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(8), (ushort)host.GamePort);
        packet[10] = (byte)host.Players;
        packet[11] = (byte)host.MaxPlayers;
        packet[12] = (byte)version.Length;
        packet[13] = (byte)name.Length;
        version.CopyTo(packet, 14);
        name.CopyTo(packet, 14 + version.Length);
        return packet;
    }

    internal static bool TryDecodeResponse(ReadOnlySpan<byte> packet, out LanHost host)
    {
        host = null;
        if (packet.Length < 15 || packet[0] != (byte)'Q' || packet[1] != (byte)'C' || packet[2] != (byte)'L' || packet[3] != 2)
            return false;
        int port = BinaryPrimitives.ReadUInt16LittleEndian(packet[8..]);
        int players = packet[10], maxPlayers = packet[11], versionLength = packet[12], nameLength = packet[13];
        if (port == 0 || maxPlayers is < 1 or > 8 || players < 0 || players > maxPlayers ||
            versionLength == 0 || versionLength > 32 || nameLength == 0 || nameLength > 64 ||
            packet.Length != 14 + versionLength + nameLength) return false;
        try
        {
            host = new LanHost
            {
                Nonce = BinaryPrimitives.ReadUInt32LittleEndian(packet[4..]),
                GamePort = port,
                Players = players,
                MaxPlayers = maxPlayers,
                Version = Utf8.GetString(packet.Slice(14, versionLength)),
                Name = Utf8.GetString(packet[(14 + versionLength)..]),
            };
            return true;
        }
        catch (DecoderFallbackException) { host = null; return false; }
    }

    private static byte[] TextBytes(string text, string fallback, int maxBytes)
    {
        text = string.IsNullOrWhiteSpace(text) ? fallback : text.Trim();
        if (text.Length == 0) text = "CarrotCoop host";
        var bytes = Utf8.GetBytes(text);
        while (bytes.Length > maxBytes) bytes = Utf8.GetBytes(text = text[..^1]);
        return bytes;
    }

    // Version 1 one-way advertisements remain readable for compatibility with 0.20.5.
    internal static byte[] Encode(string name)
    {
        var bytes = TextBytes(name, Environment.UserName, 64);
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
