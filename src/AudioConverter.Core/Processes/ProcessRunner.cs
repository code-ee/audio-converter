using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace AudioConverter.Core.Processes;

public sealed record ProcessRequest(string FileName, IReadOnlyList<string> Arguments)
{
    /// <summary>Optional limit for the whole run. Leave null for conversions, which may legitimately take long.</summary>
    public TimeSpan? Timeout { get; init; }

    /// <summary>When set, each stdout line is passed here (used for -progress output) instead of being captured.</summary>
    public Action<string>? OnStandardOutputLine { get; init; }

    /// <summary>Called with the process id right after the process starts.</summary>
    public Action<int>? OnStarted { get; init; }

    public int MaxStandardOutputChars { get; init; } = 16 * 1024 * 1024;

    public int MaxStandardErrorChars { get; init; } = 64 * 1024;
}

public sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError, bool StandardOutputTruncated, TimeSpan Elapsed);

public interface IProcessRunner
{
    /// <summary>
    /// Runs a process with structured arguments (no shell), a hidden window and redirected, bounded output.
    /// Throws <see cref="OperationCanceledException"/> on cancellation and <see cref="TimeoutException"/> on timeout,
    /// in both cases after the process tree has been killed and has exited.
    /// Throws <see cref="Win32Exception"/> if the executable cannot be started.
    /// </summary>
    Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken);
}

public sealed class ProcessRunner : IProcessRunner
{
    private static readonly TimeSpan KillWaitLimit = TimeSpan.FromSeconds(15);

    public async Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var psi = new ProcessStartInfo(request.FileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            WorkingDirectory = Path.GetDirectoryName(request.FileName) ?? AppContext.BaseDirectory,
        };
        foreach (var argument in request.Arguments)
        {
            psi.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = psi };
        var stopwatch = Stopwatch.StartNew();
        process.Start(); // Win32Exception propagates when the binary is missing or broken.
        ChildProcessJob.TryAssign(process);
        request.OnStarted?.Invoke(process.Id);

        var stdout = new BoundedText(request.MaxStandardOutputChars, keepTail: false);
        var stderr = new BoundedText(request.MaxStandardErrorChars, keepTail: true);
        var stdoutPump = PumpAsync(process.StandardOutput, request.OnStandardOutputLine ?? stdout.AppendLine);
        var stderrPump = PumpAsync(process.StandardError, stderr.AppendLine);

        using var timeoutCts = request.Timeout is { } timeout ? new CancellationTokenSource(timeout) : new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
        try
        {
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await KillAndWaitAsync(process).ConfigureAwait(false);
            await DrainAsync(stdoutPump, stderrPump).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException("The process was canceled.", cancellationToken);
            }

            throw new TimeoutException($"'{Path.GetFileName(request.FileName)}' did not finish within {request.Timeout}.\n{stderr}");
        }

        await DrainAsync(stdoutPump, stderrPump).ConfigureAwait(false);
        stopwatch.Stop();
        return new ProcessResult(process.ExitCode, stdout.ToString(), stderr.ToString(), stdout.Truncated, stopwatch.Elapsed);
    }

    private static async Task KillAndWaitAsync(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // Already exited.
        }
        catch (Win32Exception)
        {
            // Exiting concurrently; the wait below settles it.
        }

        using var waitCts = new CancellationTokenSource(KillWaitLimit);
        try
        {
            await process.WaitForExitAsync(waitCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Give up waiting; the job object still kills it when the app exits.
        }
    }

    private static async Task DrainAsync(Task stdoutPump, Task stderrPump)
    {
        // Pipes close when the process exits; bound the wait in case a grandchild inherited a handle.
        var all = Task.WhenAll(stdoutPump, stderrPump);
        await Task.WhenAny(all, Task.Delay(KillWaitLimit)).ConfigureAwait(false);
    }

    private static async Task PumpAsync(StreamReader reader, Action<string> onLine)
    {
        try
        {
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                onLine(line);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Pipe broken because the process was killed.
        }
    }

    /// <summary>Thread-safe text accumulator with a size bound (keeping either the head or the tail).</summary>
    private sealed class BoundedText(int maxChars, bool keepTail)
    {
        private readonly StringBuilder _builder = new();
        private readonly object _gate = new();

        public bool Truncated { get; private set; }

        public void AppendLine(string line)
        {
            lock (_gate)
            {
                if (!keepTail && _builder.Length + line.Length + 1 > maxChars)
                {
                    Truncated = true;
                    return;
                }

                _builder.Append(line).Append('\n');
                if (keepTail && _builder.Length > maxChars)
                {
                    _builder.Remove(0, _builder.Length - (maxChars * 3 / 4));
                    Truncated = true;
                }
            }
        }

        public override string ToString()
        {
            lock (_gate)
            {
                return Truncated && keepTail ? "[...earlier output omitted...]\n" + _builder : _builder.ToString();
            }
        }
    }
}
