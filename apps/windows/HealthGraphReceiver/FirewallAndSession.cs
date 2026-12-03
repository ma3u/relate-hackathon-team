#nullable enable

using System.Diagnostics;
using Microsoft.Win32;

namespace Klarbefund.Windows.HealthGraphReceiver;

public static class FirewallHelper
{
    public const string RuleName = "Klarbefund Relate Receiver (Private)";

    /// <summary>
    /// Command arguments opening <paramref name="port"/> strictly on Windows' Private network
    /// profile (never Public or Domain).
    /// </summary>
    public static string[] BuildPrivateProfileRuleArguments(int port, string? executablePath = null)
    {
        var args = new List<string>
        {
            "advfirewall", "firewall", "add", "rule",
            $"name={RuleName}",
            "dir=in",
            "action=allow",
            "protocol=TCP",
            $"localport={port}",
            "profile=private"
        };
        if (!string.IsNullOrWhiteSpace(executablePath))
            args.Add($"program={Path.GetFullPath(executablePath)}");
        return [.. args];
    }

    public static (bool Succeeded, string Output) EnsurePrivateProfilePortRule(int port, string? executablePath = null)
    {
        try
        {
            DeleteRuleQuiet();
            var psi = new ProcessStartInfo("netsh")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var a in BuildPrivateProfileRuleArguments(port, executablePath))
                psi.ArgumentList.Add(a);

            using var proc = Process.Start(psi);
            if (proc is null)
                return (false, "netsh failed to start");

            var stdout = proc.StandardOutput.ReadToEnd();
            var stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit();
            var msg = string.IsNullOrWhiteSpace(stderr) ? stdout.Trim() : stderr.Trim();
            return (proc.ExitCode == 0, msg);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private static void DeleteRuleQuiet()
    {
        try
        {
            var psi = new ProcessStartInfo("netsh")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("advfirewall");
            psi.ArgumentList.Add("firewall");
            psi.ArgumentList.Add("delete");
            psi.ArgumentList.Add("rule");
            psi.ArgumentList.Add($"name={RuleName}");
            using var proc = Process.Start(psi);
            proc?.WaitForExit();
        }
        catch
        {
            // Best-effort cleanup when rule does not yet exist or elevation is absent.
        }
    }
}

public interface ISessionSealLifecycle
{
    void SealOnAway();
    void UnsealOnReturn();
}

/// <summary>
/// Hooks Windows session lock/unlock (<see cref="SystemEvents.SessionSwitch"/>) and sleep/resume
/// (<see cref="SystemEvents.PowerModeChanged"/>) so <c>health.rl</c> is sealed to ciphertext
/// immediately whenever the screen locks or the PC suspends.
/// </summary>
public sealed class SessionSealMonitor : IDisposable
{
    private readonly ISessionSealLifecycle _lifecycle;
    private readonly object _sync = new();
    private bool _sessionLocked;
    private bool _disposed;

    public SessionSealMonitor(ISessionSealLifecycle lifecycle, bool hookSystemEvents = true)
    {
        _lifecycle = lifecycle;
        if (hookSystemEvents)
        {
            SystemEvents.SessionSwitch += OnSessionSwitch;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
        }
    }

    public void HandleSessionSwitch(SessionSwitchReason reason)
    {
        lock (_sync)
        {
            if (reason == SessionSwitchReason.SessionLock)
            {
                _sessionLocked = true;
                _lifecycle.SealOnAway();
            }
            else if (reason == SessionSwitchReason.SessionUnlock)
            {
                _sessionLocked = false;
                _lifecycle.UnsealOnReturn();
            }
        }
    }

    public void HandlePowerModeChanged(PowerModes mode)
    {
        lock (_sync)
        {
            if (mode == PowerModes.Suspend)
            {
                _lifecycle.SealOnAway();
            }
            else if (mode == PowerModes.Resume && !_sessionLocked)
            {
                _lifecycle.UnsealOnReturn();
            }
        }
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e) => HandleSessionSwitch(e.Reason);
    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e) => HandlePowerModeChanged(e.Mode);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
    }
}
