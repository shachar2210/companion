using System.Globalization;
using System.Text;
using System.Text.Json;
using Companion.Core.Transfers;

namespace Companion.Host;

/// <summary>
/// Saves keyboard-lab recordings (S2, development only) sent from the phone's lab panel. Enabled only
/// with <c>--keyboard-lab &lt;folder&gt;</c>. The content must be a lab recording (JSON with
/// <c>"kind": "companion-keyboard-lab"</c>, version 1); file names are chosen here, never by the phone, and
/// existing files are never overwritten. Recordings hold the dummy phrases the lab asks for; nothing
/// here prints their content.
/// </summary>
internal sealed class KeyboardLabArchive(string directory)
{
    public const string Kind = "companion-keyboard-lab";

    private static readonly JsonDocumentOptions DocumentOptions = new() { MaxDepth = 32 };
    private int _counter;

    public string Directory { get; } = directory;

    /// <summary>Validates and writes one recording. Returns the file name, or a <see cref="TransferErrors"/> code.</summary>
    public (string? FileName, string? Error) Save(string json, DateTimeOffset now)
    {
        string scenario;
        try
        {
            using var document = JsonDocument.Parse(json, DocumentOptions);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("kind", out var kind)
                || kind.ValueKind != JsonValueKind.String
                || kind.GetString() != Kind
                || !root.TryGetProperty("version", out var version)
                || version.ValueKind != JsonValueKind.Number
                || !version.TryGetInt32(out var number)
                || number != 1)
            {
                return (null, TransferErrors.Invalid);
            }

            scenario = root.TryGetProperty("scenario", out var name) && name.ValueKind == JsonValueKind.String
                ? Sanitize(name.GetString())
                : "recording";
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return (null, TransferErrors.Invalid);
        }

        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            var stamp = now.ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            for (var attempt = 0; attempt < 100; attempt++)
            {
                var fileName = $"s2-{scenario}-{stamp}-{Interlocked.Increment(ref _counter)}.json";
                try
                {
                    using var stream = new FileStream(Path.Combine(Directory, fileName), FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    stream.Write(Encoding.UTF8.GetBytes(json));
                    return (fileName, null);
                }
                catch (IOException) when (File.Exists(Path.Combine(Directory, fileName)))
                {
                    // Taken (another host instance, or a clock step): try the next number.
                }
            }

            return (null, TransferErrors.WriteFailed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, TransferErrors.WriteFailed);
        }
    }

    /// <summary>A scenario id for a file name: lowercase letters, digits and dashes, at most 32.</summary>
    internal static string Sanitize(string? scenario)
    {
        var builder = new StringBuilder();
        foreach (var c in (scenario ?? string.Empty).ToLowerInvariant())
        {
            if (builder.Length == 32)
            {
                break;
            }

            if (c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-')
            {
                builder.Append(c);
            }
        }

        return builder.Length == 0 ? "recording" : builder.ToString();
    }
}
