using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FL.LigArchivar.Api.Services;

public sealed class DngLabConverter(IConfiguration configuration, ILogger<DngLabConverter> logger)
{
    public const string Version = "0.8.0";
    private readonly string _executable = configuration["DNGLAB_PATH"] ?? "dnglab";
    private readonly TimeSpan _timeout = TimeSpan.FromSeconds(configuration.GetValue("DNGLAB_TIMEOUT_SECONDS", 90));

    public async Task CheckVersionAsync(CancellationToken token)
    {
        var version = await RunTextAsync(["--version"], token);
        if (version.Trim() != $"dnglab {Version}")
            throw new IOException($"Für diese Prüfung wird dnglab {Version} benötigt.");
    }

    public async Task<DngVerification> VerifyConversionAsync(string source, string target, CancellationToken token)
    {
        await RunTextAsync(["convert", "-c", "lossless", "--embed-raw", "false", source, target], token);
        RawReplacementMarker.Append(target);
        try
        {
            var sourceInfo = await ReadMetadataAsync(source, token);
            var targetInfo = await ReadMetadataAsync(target, token);
            var profile = GetReplacementProfile(source, sourceInfo);
            if (sourceInfo != targetInfo)
                throw new IOException("Aktive Bildfläche, Bittiefe oder Aufnahmedaten stimmen nicht überein.");

            var structure = await RunTextAsync(["analyze", "--structure", "--json", target], token);
            var channels = ValidateStructure(structure, targetInfo, profile);
            var header = FormattableString.Invariant(
                $"P{(channels == 1 ? 5 : 6)} {sourceInfo.Width} {sourceInfo.Height} 65535\n");
            var pixels = checked((long)sourceInfo.Width * sourceInfo.Height * channels * 2);
            var original = await ReadPixelsAsync(source, Encoding.ASCII.GetBytes(header), pixels, token);
            var converted = await ReadPixelsAsync(target, Encoding.ASCII.GetBytes(header), pixels, token);
            if (!original.SequenceEqual(converted))
                throw new IOException("Die dekodierten RAW-Bildwerte stimmen nicht überein.");
            return profile is null ? DngVerification.DecodedSamples : DngVerification.FullLayout;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException
            or FormatException or OverflowException or EndOfStreamException)
        {
            throw new IOException("Die Bilddaten oder Metadaten konnten nicht vollständig geprüft werden.", ex);
        }
    }

    private async Task<RawMetadata> ReadMetadataAsync(string file, CancellationToken token)
    {
        using var document = JsonDocument.Parse(await RunTextAsync(["analyze", "--meta", "--json", file], token));
        var data = document.RootElement.GetProperty("data").GetProperty("metadata");
        var raw = data.GetProperty("rawParams");
        var metadata = data.GetProperty("rawMetadata");
        var exif = metadata.GetProperty("exif");
        return new RawMetadata(raw.GetProperty("rawWidth").GetInt32(), raw.GetProperty("rawHeight").GetInt32(),
            raw.GetProperty("bitDepth").GetInt32(), ReadArea(raw.GetProperty("activeArea")),
            ReadArea(raw.GetProperty("cropArea")), metadata.GetProperty("make").GetString(),
            metadata.GetProperty("model").GetString(), exif.GetProperty("date_time_original").GetString(),
            exif.GetProperty("offset_time_original").GetString(), exif.GetProperty("sub_sec_time_original").GetString());
    }

    private static Area? ReadArea(JsonElement raw)
    {
        if (raw.ValueKind == JsonValueKind.Null)
            return null;
        var position = raw.GetProperty("p");
        var size = raw.GetProperty("d");
        return new Area(position.GetProperty("x").GetInt32(), position.GetProperty("y").GetInt32(),
            size.GetProperty("w").GetInt32(), size.GetProperty("h").GetInt32());
    }

    private static Profile? GetReplacementProfile(string source, RawMetadata metadata)
    {
        using var file = File.OpenRead(source);
        Span<byte> header = stackalloc byte[12];
        file.ReadExactly(header);
        if (header[8..].SequenceEqual("CR\x02\0"u8) && metadata.Make == "Canon" && metadata.BitDepth == 16)
        {
            // These are the two camera/recording variants with reproducible reference checks.
            if (metadata is { Model: "EOS 350D", Width: 3516, Height: 2328 })
                return new Profile(1, 32803, [0, 1, 1, 2]);
            if (metadata is { Model: "EOS 40D", Width: 1944, Height: 1296 })
                return new Profile(3, 34892, null);
        }
        return null;
    }

    private static int ValidateStructure(string json, RawMetadata metadata, Profile? profile)
    {
        using var document = JsonDocument.Parse(json);
        var tiff = document.RootElement.GetProperty("data").GetProperty("fileStructure").GetProperty("dng")
            .GetProperty("tiff").GetProperty("file").GetProperty("chain");
        var directories = tiff.EnumerateArray().SelectMany(ImageDirectories).ToArray();
        if (directories.Length == 0 || !directories[0].TryGetProperty("50706", out _)
            || directories.Any(entries => entries.TryGetProperty("50828", out _)))
            throw new IOException("Das Ergebnis ist kein DNG ohne eingebettetes RAW.");

        var main = directories.Where(entries => Tag(entries, 254).SequenceEqual([0])).ToArray();
        if (main.Length != 1 || metadata.Width <= 0 || metadata.Height <= 0)
            throw new IOException("Das DNG enthält kein eindeutiges RAW-Hauptbild.");
        var image = main[0];
        var photometric = Tag(image, 262).SingleOrDefault();
        var channels = photometric switch
        {
            1 or 32803 => 1, // monochrome or CFA mosaic
            34892 => 3, // LinearRaw, not rendered RGB
            _ => 0,
        };
        var borders = metadata.ActiveArea is { } area
            ? new[] { area.Y, area.X, area.Y + area.Height, area.X + area.Width }
            : [];
        if (channels == 0
            || !Tag(image, 259).SequenceEqual([7])
            || !Tag(image, 258).SequenceEqual(Enumerable.Repeat(16, channels))
            || !Tag(image, 277).SequenceEqual([channels])
            || !Tag(image, 284).SequenceEqual([1])
            || !Tag(image, 50829).SequenceEqual(borders))
            throw new IOException("RAW-Bildtyp, aktive Fläche oder Sample-Anordnung im DNG sind unerwartet.");

        if (profile is not null && (profile.Channels != channels || profile.Photometric != photometric
            || metadata.ActiveArea is null))
            throw new IOException("RAW-Bildtyp oder aktive Fläche stimmen nicht mit der freigegebenen Variante überein.");
        if (profile?.Cfa is { } cfa && metadata.ActiveArea is { } active)
        {
            // DNG records the CFA relative to the active area; the camera pattern starts at the sensor origin.
            var shifted = Enumerable.Range(0, 4)
                .Select(index => cfa[((index / 2 + active.Y) % 2) * 2 + (index % 2 + active.X) % 2]);
            if (!Tag(image, 33421).SequenceEqual([2, 2])
                || !Tag(image, 33422).SequenceEqual(shifted)
                || !Tag(image, 50710).SequenceEqual([0, 1, 2])
                || !Tag(image, 50711).SequenceEqual([1]))
                throw new IOException("Das Farbfiltermuster des DNG stimmt nicht mit dem RAW überein.");
        }
        return channels;
    }

    private static IEnumerable<JsonElement> ImageDirectories(JsonElement directory)
    {
        yield return directory.GetProperty("entries");
        foreach (var children in directory.GetProperty("sub").EnumerateObject())
        foreach (var child in children.Value.EnumerateArray())
        foreach (var entries in ImageDirectories(child))
            yield return entries;
        foreach (var child in directory.GetProperty("chain").EnumerateArray())
        foreach (var entries in ImageDirectories(child))
            yield return entries;
    }

    private static int[] Tag(JsonElement entries, int tag) =>
        entries.TryGetProperty(tag.ToString(System.Globalization.CultureInfo.InvariantCulture), out var entry)
            ? entry.GetProperty("value").EnumerateObject().Single().Value.EnumerateArray()
                .Select(value => value.GetInt32()).ToArray()
            : [];

    private Task<string> RunTextAsync(string[] arguments, CancellationToken token) =>
        RunAsync(arguments, async (output, cancellation) =>
        {
            using var buffer = new MemoryStream();
            await ReadAllAsync(output, buffer, 4 * 1024 * 1024, cancellation);
            return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        }, token);

    private Task<byte[]> ReadPixelsAsync(string file, byte[] header, long size, CancellationToken token) =>
        RunAsync(["analyze", "--raw-pixel", file], async (output, cancellation) =>
        {
            var actual = new byte[header.Length];
            await output.ReadExactlyAsync(actual, cancellation);
            if (!actual.SequenceEqual(header))
                throw new IOException("Das dekodierte RAW hat einen unerwarteten Bildtyp oder unerwartete Abmessungen.");

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[128 * 1024];
            while (size > 0)
            {
                var count = (int)Math.Min(size, buffer.Length);
                await output.ReadExactlyAsync(buffer.AsMemory(0, count), cancellation);
                hash.AppendData(buffer, 0, count);
                size -= count;
            }
            if (await output.ReadAsync(buffer.AsMemory(0, 1), cancellation) != 0)
                throw new IOException("Die Menge der dekodierten Bilddaten ist unerwartet.");
            return hash.GetHashAndReset();
        }, token);

    private async Task<T> RunAsync<T>(string[] arguments, Func<Stream, CancellationToken, Task<T>> read,
        CancellationToken token)
    {
        var info = new ProcessStartInfo(_executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (arguments[0] != "--version")
        {
            info.ArgumentList.Add("-d");
            info.ArgumentList.Add("error");
        }
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = info };
        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            throw new IOException($"dnglab {Version} konnte nicht gestartet werden.", ex);
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(_timeout);
        using var stderr = new MemoryStream();
        var diagnostic = ReadAllAsync(process.StandardError.BaseStream, stderr, 16 * 1024, timeout.Token);
        try
        {
            var result = await read(process.StandardOutput.BaseStream, timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            await diagnostic;
            if (process.ExitCode == 0)
                return result;
            var error = Encoding.UTF8.GetString(stderr.ToArray()).Trim();
            logger.LogWarning("dnglab {Command} failed with {ExitCode}: {Diagnostic}", arguments[0],
                process.ExitCode, error);
            throw new IOException(arguments[0] == "convert"
                ? "dnglab konnte das RAW nicht konvertieren. Das Format wird möglicherweise nicht unterstützt oder die Datei ist beschädigt."
                : "dnglab konnte die Bilddaten nicht vollständig lesen.");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new IOException("Zeitlimit für dnglab überschritten.");
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
                await process.WaitForExitAsync(CancellationToken.None);
            }
            // Observe errors from the diagnostic stream even if decoding ended early.
            try { await diagnostic; }
            catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
        }
    }

    private static async Task ReadAllAsync(Stream input, Stream output, int limit, CancellationToken token)
    {
        var buffer = new byte[8192];
        int read;
        while ((read = await input.ReadAsync(buffer, token)) > 0)
        {
            var count = Math.Min(read, limit - (int)output.Length);
            await output.WriteAsync(buffer.AsMemory(0, count), token);
        }
    }

    private sealed record Area(int X, int Y, int Width, int Height);
    private sealed record Profile(int Channels, int Photometric, int[]? Cfa);
    private sealed record RawMetadata(int Width, int Height, int BitDepth, Area? ActiveArea, Area? CropArea,
        string? Make, string? Model, string? CaptureTime, string? CaptureOffset, string? CaptureSubseconds);
}

public enum DngVerification
{
    DecodedSamples,
    FullLayout,
}
