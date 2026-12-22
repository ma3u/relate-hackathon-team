#nullable enable

using Microsoft.Win32;

namespace Klarbefund.Windows.HealthGraphReceiver;

/// <summary>
/// Whether the receiver's key exchange includes ML-KEM, the new NIST standard (issue #75, after the
/// NSA/CISA warning of 2 December 2026 about weaknesses in some classical cryptography in use).
/// </summary>
/// <remarks>
/// The receiver serves TLS from Kestrel on Schannel, which inherits the system's TLS supported groups.
/// Windows 11 24H2 and later (with KB5089573, or KB5095091 on 26H1) and Windows Server 2025 (KB5099536)
/// support the hybrid group <c>x25519_mlkem768</c>, but ship it turned off. Microsoft's advice is to put
/// it first: <c>Enable-TlsEccCurve -Name x25519_mlkem768 -Position 0</c> (administrator), or the Group
/// Policy "ECC Curve Order", which overrides the cmdlet (see <see cref="SetByPolicy"/>). Schannel does not report the negotiated group,
/// so the app reads that setting; the receiver test checks the handshake with an OpenSSL client.
/// See https://learn.microsoft.com/windows/win32/secauthn/tls-supported-groups-in-windows-11-24h2-and-later
/// </remarks>
public static class TransportSecurity
{
    public const string HybridGroup = "x25519_mlkem768";

    /// <summary>What the person runs in an administrator PowerShell to turn it on.</summary>
    public const string EnableCommand = "Enable-TlsEccCurve -Name x25519_mlkem768 -Position 0";

    internal const string PolicyKey = @"SOFTWARE\Policies\Microsoft\Cryptography\Configuration\SSL\00010002";
    internal const string LocalKey = @"SYSTEM\CurrentControlSet\Control\Cryptography\Configuration\Local\SSL\00010002";
    internal const string ValueName = "EccCurves";

    /// <summary>True when Windows offers and prefers the hybrid group.</summary>
    public static bool ReceiverOffersMlKem => IsHybridFirst(ConfiguredGroups());

    /// <summary>
    /// True when a Group Policy sets the order: then <see cref="EnableCommand"/> has no effect, and only
    /// whoever manages the PC can change it.
    /// </summary>
    public static bool SetByPolicy => TryRead(PolicyKey) is not null;

    /// <summary>
    /// The configured group order, Group Policy first because it overrides the local setting; null when
    /// neither is set, which means Windows' classical defaults (curve25519, NistP256, NistP384).
    /// </summary>
    public static IReadOnlyList<string>? ConfiguredGroups() => TryRead(PolicyKey) ?? TryRead(LocalKey);

    private static IReadOnlyList<string>? TryRead(string key)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(key);
            return k?.GetValue(ValueName) is string[] { Length: > 0 } groups ? groups : null;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// Microsoft: "Always set the hybrid group at position 0, otherwise the machine might not negotiate it."
    /// </summary>
    public static bool IsHybridFirst(IReadOnlyList<string>? groups) =>
        groups is { Count: > 0 } && string.Equals(groups[0].Trim(), HybridGroup, StringComparison.OrdinalIgnoreCase);
}
