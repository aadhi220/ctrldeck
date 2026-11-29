using System.ComponentModel;
using System.Diagnostics;
using CtrlDeck.Agent.Interop;
using CtrlDeck.Agent.Util;
using CtrlDeck.Protocol;

namespace CtrlDeck.Agent.Actions;

/// <summary>open (ShellExecute) and run (process with exit code), plus lock/sleep.</summary>
internal sealed class ShellExecutor : IShellExecutor, ISystemExecutor
{
    public static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan OpenFocusTimeout = TimeSpan.FromSeconds(4);

    public ActionOutcome Open(string target, string? args)
    {
        var expanded = Environment.ExpandEnvironmentVariables(target.Trim());
        try
        {
            var psi = new ProcessStartInfo(expanded) { UseShellExecute = true };
            if (!string.IsNullOrWhiteSpace(args)) psi.Arguments = args;
            var before = ForegroundWindows.TopLevelWindows();
            using var p = Process.Start(psi);   // null when an existing process handles it (Explorer, browser)
            // Bring the new window to the front; focus-stealing protection would leave it behind.
            if (!ForegroundWindows.BringNewWindowToFront(before, p?.Id, OpenFocusTimeout))
                Log.Info($"open '{target}': no new window to bring to the front");
            return ActionOutcome.Success;
        }
        catch (Win32Exception ex)
        {
            return ActionOutcome.Fail($"cannot open '{target}': {ex.Message}");
        }
    }

    /// <summary>The process to start for a run action (pure; tested).</summary>
    internal static ProcessStartInfo BuildStartInfo(RunAction run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var command = Environment.ExpandEnvironmentVariables(run.Command);
        var args = string.IsNullOrWhiteSpace(run.Args) ? "" : " " + run.Args;
        var psi = run.Shell switch
        {
            RunShell.Cmd => new ProcessStartInfo("cmd.exe", $"/d /s /c \"{command}{args}\""),
            RunShell.Powershell => new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -Command {command}{args}"),
            _ => new ProcessStartInfo(command, run.Args ?? ""),
        };
        psi.UseShellExecute = false;
        psi.CreateNoWindow = run.Hidden;
        if (run.Hidden)
        {
            psi.WindowStyle = ProcessWindowStyle.Hidden;
            psi.RedirectStandardError = true;
            psi.RedirectStandardOutput = true;
        }
        if (!string.IsNullOrWhiteSpace(run.Cwd)) psi.WorkingDirectory = Environment.ExpandEnvironmentVariables(run.Cwd);
        return psi;
    }

    public async Task<ActionOutcome> RunAsync(RunAction run, CancellationToken ct)
    {
        var psi = BuildStartInfo(run);
        if (psi.WorkingDirectory.Length > 0 && !Directory.Exists(psi.WorkingDirectory))
            return ActionOutcome.Fail($"cwd not found: {psi.WorkingDirectory}");
        Process? p;
        try
        {
            p = Process.Start(psi);
        }
        catch (Win32Exception ex)
        {
            return ActionOutcome.Fail($"cannot run '{run.Command}': {ex.Message}");
        }
        if (p is null) return ActionOutcome.Fail($"cannot run '{run.Command}'");
        using (p)
        {
            var lastError = "";
            if (psi.RedirectStandardError)
            {
                p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) lastError = e.Data.Trim(); };
                p.OutputDataReceived += (_, _) => { };
                p.BeginErrorReadLine();
                p.BeginOutputReadLine();
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(RunTimeout);
            try
            {
                await p.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { p.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { }
                return ActionOutcome.Fail(ct.IsCancellationRequested ? "cancelled" : $"timed out after {RunTimeout.TotalSeconds:0} s");
            }
            if (p.ExitCode == 0) return ActionOutcome.Success;
            var detail = lastError.Length > 0 ? $": {ActionDispatcher.Short(lastError)}" : "";
            return ActionOutcome.Fail($"exit code {p.ExitCode}{detail}");
        }
    }

    public ActionOutcome Lock()
    {
        if (Win32.LockWorkStation()) return ActionOutcome.Success;
        return ActionOutcome.Fail("lock failed");
    }

    public ActionOutcome Sleep()
    {
        Log.Info("sleep requested by deck");
        // SetSuspendState only returns after resume, so answer first and suspend a moment later
        _ = Task.Run(async () =>
        {
            await Task.Delay(500).ConfigureAwait(false);
            if (!Win32.SetSuspendState(false, false, false)) Log.Warn("sleep was refused by Windows");
        });
        return ActionOutcome.Success;
    }
}
