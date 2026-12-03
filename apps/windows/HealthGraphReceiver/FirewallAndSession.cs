#nullable enable

using System.ComponentModel;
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

    /// <summary>
    /// Whether the rule for <paramref name="port"/> (and <paramref name="executablePath"/>) is in place.
    /// Reading rules needs no elevation; the check looks only for the port and the path in netsh's
    /// output, which is localized everywhere else.
    /// </summary>
    public static bool IsPrivateProfilePortRulePresent(int port, string? executablePath = null)
    {
        try
        {
            var psi = new ProcessStartInfo(SystemTool("netsh.exe"))
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var a in new[] { "advfirewall", "firewall", "show", "rule", $"name={RuleName}", "verbose" })
                psi.ArgumentList.Add(a);
            using var proc = Process.Start(psi);
            if (proc is null)
                return false;
            var stdout = proc.StandardOutput.ReadToEnd();
            proc.StandardError.ReadToEnd();
            proc.WaitForExit();
            return proc.ExitCode == 0 && RuleOutputMatches(stdout, port, executablePath);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>netsh's rule listing names this port (as a whole number) and, when given, this program.</summary>
    public static bool RuleOutputMatches(string netshOutput, int port, string? executablePath)
    {
        var portText = port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var tokens = netshOutput.Split(new[] { ' ', '\t', '\r', '\n', ',' }, StringSplitOptions.RemoveEmptyEntries);
        if (!tokens.Contains(portText, StringComparer.Ordinal))
            return false;
        return string.IsNullOrWhiteSpace(executablePath)
            || netshOutput.Contains(Path.GetFullPath(executablePath), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The command line for one elevated <c>cmd.exe</c>: delete an earlier rule of this name, then add
    /// the Private-profile rule, so the person sees one UAC prompt. Null when a path cannot be passed
    /// through cmd safely (a quote or a percent sign in it).
    /// </summary>
    public static string? BuildElevatedRuleCommandLine(int port, string? executablePath = null)
    {
        var netsh = SystemTool("netsh.exe");
        var program = string.IsNullOrWhiteSpace(executablePath) ? null : Path.GetFullPath(executablePath);
        foreach (var text in new[] { netsh, program })
        {
            if (text is not null && (text.Contains('"') || text.Contains('%')))
                return null;
        }

        var add = BuildPrivateProfileRuleArguments(port, null).Select(QuoteValue).ToList();
        if (program is not null)
            add.Add($"program=\"{program}\"");
        return $"/d /s /c \"\"{netsh}\" advfirewall firewall delete rule name=\"{RuleName}\" >nul 2>&1 & "
            + $"\"{netsh}\" {string.Join(' ', add)}\"";
    }

    /// <summary><c>name=Some Name</c> becomes <c>name="Some Name"</c>, netsh's own quoting.</summary>
    private static string QuoteValue(string arg)
    {
        var eq = arg.IndexOf('=');
        return eq > 0 && arg.IndexOfAny(new[] { ' ', '(', ')', '&' }) > eq
            ? $"{arg[..(eq + 1)]}\"{arg[(eq + 1)..]}\""
            : arg;
    }

    /// <summary>
    /// Adds the Private-profile rule through one UAC prompt (<c>runas</c>): only when the person asks
    /// for it, since adding firewall rules needs administrator rights and Klarbefund runs unelevated.
    /// </summary>
    public static FirewallRuleResult AddPrivateProfilePortRuleElevated(int port, string? executablePath = null)
    {
        var args = BuildElevatedRuleCommandLine(port, executablePath);
        if (args is null)
            return new FirewallRuleResult(FirewallRuleOutcome.Failed, "the program path cannot be passed to netsh");
        try
        {
            var psi = new ProcessStartInfo(SystemTool("cmd.exe"), args)
            {
                Verb = "runas",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            using var proc = Process.Start(psi);
            if (proc is null)
                return new FirewallRuleResult(FirewallRuleOutcome.Failed, "netsh failed to start");
            proc.WaitForExit();
            return proc.ExitCode == 0
                ? new FirewallRuleResult(FirewallRuleOutcome.Added, string.Empty)
                : new FirewallRuleResult(FirewallRuleOutcome.Failed, $"netsh exit code {proc.ExitCode}");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return new FirewallRuleResult(FirewallRuleOutcome.Declined, ex.Message);
        }
        catch (Exception ex)
        {
            return new FirewallRuleResult(FirewallRuleOutcome.Failed, ex.Message);
        }
    }

    /// <summary>ERROR_CANCELLED: the person said No to the UAC prompt.</summary>
    private const int ErrorCancelled = 1223;

    /// <summary>
    /// The Windows network category of the interface holding <paramref name="ipAddress"/>. A Public
    /// network gets no Private-profile rule: the person has to switch it to Private in Settings.
    /// </summary>
    public static NetworkCategory QueryNetworkCategory(string ipAddress)
    {
        if (!System.Net.IPAddress.TryParse(ipAddress, out var parsed))
            return NetworkCategory.Unknown;
        try
        {
            var psi = new ProcessStartInfo(SystemTool(Path.Combine("WindowsPowerShell", "v1.0", "powershell.exe")))
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-Command",
                         $"(Get-NetConnectionProfile -InterfaceIndex (Get-NetIPAddress -IPAddress '{parsed}' -ErrorAction Stop).InterfaceIndex).NetworkCategory" })
                psi.ArgumentList.Add(a);
            using var proc = Process.Start(psi);
            if (proc is null)
                return NetworkCategory.Unknown;
            var stdout = proc.StandardOutput.ReadToEndAsync();
            var stderr = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(15_000))
            {
                try { proc.Kill(); } catch { /* already gone */ }
                return NetworkCategory.Unknown;
            }
            _ = stderr.Result;
            return ParseNetworkCategory(stdout.Result);
        }
        catch
        {
            return NetworkCategory.Unknown;
        }
    }

    /// <summary>PowerShell prints the NetConnectionProfile enum's name, the same in every language.</summary>
    public static NetworkCategory ParseNetworkCategory(string output)
    {
        var first = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault() ?? string.Empty;
        return first switch
        {
            "Public" => NetworkCategory.Public,
            "Private" => NetworkCategory.Private,
            "DomainAuthenticated" => NetworkCategory.Domain,
            _ => NetworkCategory.Unknown,
        };
    }

    private static string SystemTool(string relative) => Path.Combine(Environment.SystemDirectory, relative);
}

public enum FirewallRuleOutcome
{
    Added,
    Declined,
    Failed,
}

public sealed record FirewallRuleResult(FirewallRuleOutcome Outcome, string Detail);

public enum NetworkCategory
{
    Unknown,
    Public,
    Private,
    Domain,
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
