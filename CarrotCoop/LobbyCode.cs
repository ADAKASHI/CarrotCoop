using System;
using System.Globalization;
using System.Text;

namespace CarrotCoop;

internal static class LobbyCode
{
    private const string Prefix = "QCS-";

    internal static string Encode(ulong steamId)
    {
        if (!JoinString.TryParseSteamId(steamId.ToString(), out _))
            throw new ArgumentOutOfRangeException(nameof(steamId));
        string hex = steamId.ToString("X16", CultureInfo.InvariantCulture);
        return $"{Prefix}{hex[..4]}-{hex.Substring(4, 4)}-{hex.Substring(8, 4)}-{hex.Substring(12, 4)}";
    }

    internal static bool TryDecode(string text, out ulong steamId)
    {
        steamId = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var code = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (c == '-' || char.IsWhiteSpace(c)) continue;
            code.Append(char.ToUpperInvariant(c));
        }
        if (code.ToString().StartsWith("QCS")) code.Remove(0, 3);
        if (code.Length != 16) return false;
        foreach (char c in code.ToString())
            if (!Uri.IsHexDigit(c)) return false;
        return ulong.TryParse(code.ToString(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out steamId) &&
               JoinString.TryParseSteamId(steamId.ToString(), out _);
    }
}
