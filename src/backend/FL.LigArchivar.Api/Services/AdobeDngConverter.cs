using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace FL.LigArchivar.Api.Services;

public sealed class AdobeDngConverter(IConfiguration configuration, ILogger<AdobeDngConverter> logger)
{
    private const string Sdk = "Adobe DNG SDK 1.7.1 (2802)";
    private readonly string _executable = configuration["RAW_DNG_CONVERTER_PATH"] ?? "ligarchivar-dng";
    private readonly int _timeoutSeconds = int.TryParse(configuration["RAW_DNG_TIMEOUT_SECONDS"] ?? "90", out var timeout)
        ? timeout : 0;
    private readonly string _profile = configuration["RAW_DNG_VERSION"] ?? "1.4";

    public string Version => $"{Sdk}; DNG {_profile}";

    public async Task CheckVersionAsync(CancellationToken token)
    {
        if (_profile is not ("1.4" or "1.7"))
            throw new IOException("RAW_DNG_VERSION muss 1.4 oder 1.7 sein.");
        if (_timeoutSeconds <= 0 || _timeoutSeconds > 3600)
            throw new IOException("RAW_DNG_TIMEOUT_SECONDS muss zwischen 1 und 3600 liegen.");
        var version = await RunAsync(["--version"], token);
        if (!version.StartsWith($"ligarchivar-dng 1; {Sdk}; LibRaw ", StringComparison.Ordinal))
            throw new IOException($"Für diese Prüfung wird ligarchivar-dng mit {Sdk} benötigt.");
    }

    public async Task<DngVerification> VerifyConversionAsync(string source, string target, CancellationToken token)
    {
        await RunAsync(["convert", _profile, source, target], token);
        RawReplacementMarker.Append(target);
        var result = await RunAsync(["verify", _profile, source, target], token);
        return result switch
        {
            "complete" => DngVerification.FullLayout,
            "samples" => DngVerification.DecodedSamples,
            _ => throw new IOException("Der DNG-Konverter hat kein gültiges Prüfergebnis gemeldet."),
        };
    }

    private async Task<string> RunAsync(string[] arguments, CancellationToken token)
    {
        var info = new ProcessStartInfo(_executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = info };
        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            throw new IOException("Der DNG-Konverter konnte nicht gestartet werden.", ex);
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(_timeoutSeconds));
        var output = ReadTextAsync(process.StandardOutput.BaseStream, timeout.Token);
        var diagnostic = ReadTextAsync(process.StandardError.BaseStream, timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            var result = await output;
            var error = await diagnostic;
            if (process.ExitCode == 0)
                return result;

            logger.LogWarning("DNG converter {Command} failed with {ExitCode}: {Diagnostic}",
                arguments[0], process.ExitCode, error);
            var message = arguments[0] == "convert" ? "Das RAW konnte nicht konvertiert werden."
                : "Das DNG konnte nicht vollständig gegen das RAW geprüft werden.";
            throw new IOException(error.Length == 0 ? message : $"{message} {error}");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new IOException("Zeitlimit für den DNG-Konverter überschritten.");
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
                await process.WaitForExitAsync(CancellationToken.None);
            }
            try { await Task.WhenAll(output, diagnostic); }
            catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
        }
    }

    private static async Task<string> ReadTextAsync(Stream input, CancellationToken token)
    {
        const int limit = 4096;
        using var output = new MemoryStream();
        var buffer = new byte[4096];
        int read;
        while ((read = await input.ReadAsync(buffer, token)) > 0)
            output.Write(buffer, 0, Math.Min(read, limit - (int)output.Length));
        return Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length).Trim();
    }
}

public enum DngVerification
{
    DecodedSamples,
    FullLayout,
}
