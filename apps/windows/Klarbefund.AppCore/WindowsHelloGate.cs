#nullable enable

using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using Windows.Security.Credentials;
using Windows.Security.Cryptography;

namespace Klarbefund.Windows.AppCore;

public sealed record UnlockAttemptResult(
    bool Succeeded,
    bool HardwareBacked,
    string StatusText);

public interface IUserUnlockGate
{
    Task<bool> IsHardwareSupportedAsync(CancellationToken ct = default);
    Task<UnlockAttemptResult> VerifyUnlockAsync(string reason, CancellationToken ct = default);
}

/// <summary>
/// Gates graph unsealing behind Windows Hello (<see cref="KeyCredentialManager"/>) when configured
/// on the device, verifying user presence by signing a fresh 32-byte challenge with a TPM-backed
/// key credential. Transparently reports when Windows Hello is unconfigured in the Windows session.
/// </summary>
public sealed class WindowsHelloUnlockGate : IUserUnlockGate
{
    private const string CredentialName = "Klarbefund-HealthGraph-Unlock-v1";

    public async Task<bool> IsHardwareSupportedAsync(CancellationToken ct = default)
    {
        try
        {
            return await KeyCredentialManager.IsSupportedAsync().AsTask(ct).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
    }

    public async Task<UnlockAttemptResult> VerifyUnlockAsync(string reason, CancellationToken ct = default)
    {
        if (!await IsHardwareSupportedAsync(ct).ConfigureAwait(false))
        {
            return new UnlockAttemptResult(
                Succeeded: true,
                HardwareBacked: false,
                StatusText: "Windows Hello not configured on this account; guarded by Windows session + TPM/DPAPI");
        }

        try
        {
            var open = await KeyCredentialManager.OpenAsync(CredentialName).AsTask(ct).ConfigureAwait(false);
            KeyCredential? credential = open.Status == KeyCredentialStatus.Success ? open.Credential : null;

            if (credential is null)
            {
                var created = await KeyCredentialManager.RequestCreateAsync(
                    CredentialName,
                    KeyCredentialCreationOption.ReplaceExisting).AsTask(ct).ConfigureAwait(false);
                if (created.Status != KeyCredentialStatus.Success || created.Credential is null)
                {
                    return new UnlockAttemptResult(
                        Succeeded: false,
                        HardwareBacked: true,
                        StatusText: $"Windows Hello verification declined ({created.Status})");
                }
                credential = created.Credential;
            }

            var challenge = RandomNumberGenerator.GetBytes(32);
            var buffer = CryptographicBuffer.CreateFromByteArray(challenge);
            var signed = await credential.RequestSignAsync(buffer).AsTask(ct).ConfigureAwait(false);
            if (signed.Status != KeyCredentialStatus.Success || signed.Result is null || signed.Result.Length == 0)
            {
                return new UnlockAttemptResult(
                    Succeeded: false,
                    HardwareBacked: true,
                    StatusText: $"Windows Hello challenge failed ({signed.Status})");
            }

            return new UnlockAttemptResult(
                Succeeded: true,
                HardwareBacked: true,
                StatusText: $"Unlocked via Windows Hello ({reason})");
        }
        catch (OperationCanceledException)
        {
            return new UnlockAttemptResult(false, true, "Windows Hello verification cancelled");
        }
        catch (Exception ex)
        {
            return new UnlockAttemptResult(false, true, $"Windows Hello error: {ex.Message}");
        }
    }
}
