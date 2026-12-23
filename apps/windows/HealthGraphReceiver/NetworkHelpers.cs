#nullable enable

using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Klarbefund.Windows.HealthGraphReceiver;

public static class NetworkHelpers
{
    /// <summary>
    /// Address other devices on the Wi-Fi LAN reach this PC at (UDP TEST-NET socket trick matching Network.swift).
    /// </summary>
    public static string LanAddress()
    {
        try
        {
            using var sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            sock.Connect(IPAddress.Parse("192.0.2.1"), 9);
            if (sock.LocalEndPoint is IPEndPoint ep)
                return ep.Address.ToString();
        }
        catch
        {
            // Fall through to loopback when no network interface is active.
        }
        return "127.0.0.1";
    }

    public static string HostName()
    {
        var raw = Environment.MachineName;
        if (string.IsNullOrWhiteSpace(raw))
        {
            raw = Dns.GetHostName();
        }
        var shortName = raw.Split('.')[0];
        return string.IsNullOrWhiteSpace(shortName) ? "Windows" : shortName;
    }

    /// <summary>
    /// True strictly for RFC1918 private, loopback, or link-local addresses (never CGNAT 100.64.0.0/10 or public internet).
    /// Matches Network.isPrivate in swift/mac/Sources/HealthGraphReceiver/Network.swift.
    /// </summary>
    public static bool IsPrivate(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return false;

        var candidate = host.Trim();
        if (candidate.StartsWith('[') && candidate.EndsWith(']'))
            candidate = candidate[1..^1];
        var zoneIdx = candidate.IndexOf('%');
        if (zoneIdx >= 0)
            candidate = candidate[..zoneIdx];

        if (candidate.StartsWith("::ffff:", StringComparison.OrdinalIgnoreCase) && candidate.Contains('.'))
            candidate = candidate[7..];

        if (!IPAddress.TryParse(candidate, out var ip))
            return false;

        if (ip.IsIPv4MappedToIPv6)
            ip = ip.MapToIPv4();

        var bytes = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetwork && bytes.Length == 4)
        {
            return bytes[0] == 10
                || bytes[0] == 127
                || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
                || (bytes[0] == 192 && bytes[1] == 168)
                || (bytes[0] == 169 && bytes[1] == 254);
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6 && bytes.Length == 16)
        {
            if (IPAddress.IsLoopback(ip))
                return true;
            // fc00::/7 (unique local) or fe80::/10 (link-local)
            return (bytes[0] & 0xFE) == 0xFC || (bytes[0] == 0xFE && (bytes[1] & 0xC0) == 0x80);
        }

        return false;
    }

    public static bool ConstantTimeEqual(string a, string b)
    {
        var x = Encoding.UTF8.GetBytes(a);
        var y = Encoding.UTF8.GetBytes(b);
        var diff = x.Length == y.Length ? 0 : 1;
        var max = Math.Max(x.Length, y.Length);
        for (var i = 0; i < max; i++)
        {
            var bx = i < x.Length ? x[i] : (byte)0;
            var by = i < y.Length ? y[i] : (byte)0;
            diff |= bx ^ by;
        }
        return diff == 0;
    }

    /// <summary>
    /// The link in the QR code. <c>seal=1</c> says that this receiver takes sealed requests, so the phone
    /// never sends the token itself (<see cref="SealedExchange"/>). A phone app from before ignores it.
    /// </summary>
    public static string PairingLink(string url, string token, string fingerprint, string name, string store) =>
        $"klarbefund://relate?url={EscapeUnreserved(url)}&token={EscapeUnreserved(token)}&fp={fingerprint}&name={EscapeUnreserved(name)}&store={EscapeUnreserved(store)}&seal=1";

    /// <summary>Matches Python <c>quote(s, safe="")</c>: only ALPHA / DIGIT / '-' '.' '_' '~' remain unescaped.</summary>
    public static string EscapeUnreserved(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        var sb = new StringBuilder(bytes.Length);
        foreach (var b in bytes)
        {
            var isUnreserved = (b >= (byte)'A' && b <= (byte)'Z')
                || (b >= (byte)'a' && b <= (byte)'z')
                || (b >= (byte)'0' && b <= (byte)'9')
                || b == (byte)'-' || b == (byte)'.' || b == (byte)'_' || b == (byte)'~';
            if (isUnreserved)
                sb.Append((char)b);
            else
                sb.Append($"%{b:X2}");
        }
        return sb.ToString();
    }
}
