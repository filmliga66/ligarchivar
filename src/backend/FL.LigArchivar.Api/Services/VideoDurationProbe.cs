using System.Diagnostics;
using System.Globalization;

namespace FL.LigArchivar.Api.Services;

public sealed class VideoDurationProbe : IDisposable
{
    private readonly SemaphoreSlim _slots;
    private readonly TimeSpan _timeout;
    private readonly string _executable;

    public VideoDurationProbe(IConfiguration configuration)
    {
        Parallelism = configuration.GetValue("VIDEO_PROBE_MAX_CONCURRENCY", 2);
        var timeoutSeconds = configuration.GetValue("VIDEO_PROBE_TIMEOUT_SECONDS", 30);
        if (Parallelism < 1 || timeoutSeconds < 1)
            throw new InvalidOperationException("Video probe concurrency and timeout must be positive.");

        _slots = new SemaphoreSlim(Parallelism, Parallelism);
        _timeout = TimeSpan.FromSeconds(timeoutSeconds);
        _executable = configuration["FFPROBE_PATH"] ?? "ffprobe";
    }

    public int Parallelism { get; }

    public async Task<decimal?> GetSecondsAsync(string path, CancellationToken cancellationToken)
    {
        await _slots.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return await RunAsync(path, cancellationToken);
        }
        finally
        {
            _slots.Release();
        }
    }

    private async Task<decimal?> RunAsync(string path, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(_executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
        };
        string[] arguments =
        [
            "-v", "quiet", "-show_entries", "format=duration", "-of", "default=noprint_wrappers=1:nokey=1",
            "-protocol_whitelist", "file",
            "-format_whitelist", "mpegts,mov,avi,matroska,webm,mpeg,mpegvideo,mxf,asf",
            "-i", path,
        ];
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var process = Process.Start(startInfo)!;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);

        try
        {
            var output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            return process.ExitCode == 0
                && decimal.TryParse(output, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
                && seconds >= 0 && seconds <= (decimal)TimeSpan.MaxValue.TotalSeconds
                    ? seconds
                    : null;
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) when (process.HasExited)
            {
                // Exit raced the timeout or cancellation.
            }
            await process.WaitForExitAsync(CancellationToken.None);
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    public void Dispose() => _slots.Dispose();
}
