using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace Companion.Desktop;

/// <summary>
/// M2.4: Explorer's Send to starts a second Companion.exe with the chosen files; that copy hands them to the one running
/// and exits. The first copy listens on a named pipe only this Windows user can open (<see cref="PipeOptions.CurrentUserOnly"/>),
/// named after the session and the instance (<see cref="SingleInstance.NameFor"/>), so another user, session or test copy
/// never reaches it. What comes through is only a list of paths: the running copy checks each like a drop on its window,
/// and they go only to this owner's own paired phone. Event-driven (a pending connect), never polled.
/// </summary>
internal sealed class SendToHandoff : IDisposable
{
    /// <summary>The most a handoff carries (about 1000 long paths).</summary>
    public const int MaxBytes = 256 * 1024;

    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;

    private SendToHandoff(string pipeName, Action<IReadOnlyList<string>> received, Action<LaunchNote>? launched)
    {
        _loop = Task.Run(() => ListenAsync(pipeName, received, launched, _stop.Token));
    }

    /// <summary>The pipe of an instance in this Windows session.</summary>
    public static string PipeName(string instanceName) => $"{instanceName}.SendTo.{System.Diagnostics.Process.GetCurrentProcess().SessionId}";

    /// <summary>Starts listening; <paramref name="received"/> runs (on a pool thread) for every handoff.</summary>
    public static SendToHandoff Listen(string instanceName, Action<IReadOnlyList<string>> received, Action<LaunchNote>? launched = null) =>
        new(PipeName(instanceName), received, launched);

    /// <summary>
    /// M2.5: a second Companion.exe tells the running one which version it is and where it runs from, so the running one can
    /// offer to update to it (or say it is the newer one already). Nothing else: no command, no option.
    /// </summary>
    public static bool TrySendLaunch(string instanceName, LaunchNote note, TimeSpan timeout)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName(instanceName), PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(timeout);
            if (!note.Uninstalling)
            {
                // The running copy shows its window for this launch: it may come to the front, as this launch would have.
                Foreground.AllowServer(pipe);
            }

            pipe.Write(JsonSerializer.SerializeToUtf8Bytes(note, SendToJson.Default.LaunchNote));
            pipe.Flush();
            return true;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>A launch note: a full path to a Companion.exe and a short version; anything else gives none.</summary>
    internal static LaunchNote? ParseLaunch(ReadOnlySpan<byte> data)
    {
        try
        {
            return JsonSerializer.Deserialize(data, SendToJson.Default.LaunchNote) is { } note
                && note.Executable is { Length: > 0 and < 32768 } exe && Path.IsPathFullyQualified(exe)
                && string.Equals(Path.GetFileName(exe), "Companion.exe", StringComparison.OrdinalIgnoreCase)
                && note.Version is { Length: > 0 and < 64 }
                ? note
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Hands <paramref name="paths"/> to the running copy; false when none listens (it may be starting) or it fails.</summary>
    public static bool TrySend(string instanceName, IReadOnlyList<string> paths, TimeSpan timeout)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName(instanceName), PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(timeout);
            var data = JsonSerializer.SerializeToUtf8Bytes([.. paths], SendToJson.Default.StringArray);
            if (data.Length > MaxBytes)
            {
                return false;
            }

            pipe.Write(data);
            pipe.Flush();
            return true;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The paths a handoff carried: full paths only, at most <see cref="MaxBytes"/> of them; anything else gives none.</summary>
    internal static IReadOnlyList<string> Parse(ReadOnlySpan<byte> data)
    {
        try
        {
            var paths = JsonSerializer.Deserialize(data, SendToJson.Default.StringArray) ?? [];
            return [.. paths.Where(p => p is { Length: > 0 and < 32768 } && Path.IsPathFullyQualified(p))];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static async Task ListenAsync(string pipeName, Action<IReadOnlyList<string>> received, Action<LaunchNote>? launched, CancellationToken token)
    {
        // A few failures in a row (another program holds the name) end listening: no loop that never stops trying. A later
        // Send to then just shows the window.
        var failures = 0;
        while (!token.IsCancellationRequested && failures < 5)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(token);
                using var buffer = new MemoryStream();
                var chunk = new byte[16 * 1024];
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                int read;
                while ((read = await pipe.ReadAsync(chunk, timeout.Token)) > 0)
                {
                    buffer.Write(chunk, 0, read);
                    if (buffer.Length > MaxBytes)
                    {
                        buffer.SetLength(0);
                        break;
                    }
                }

                failures = 0;
                var data = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
                if (data.Length > 0 && data[0] == (byte)'{')
                {
                    if (ParseLaunch(data) is { } note)
                    {
                        launched?.Invoke(note);
                    }

                    continue;
                }

                var paths = Parse(data);
                if (paths.Count > 0)
                {
                    received(paths);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException)
            {
                // A client that went away, a slow one, or a name another program holds: wait a moment, then listen again.
                failures++;
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try
        {
            _loop.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }

        _stop.Dispose();
    }
}

/// <summary>
/// M2.5: what a second Companion.exe says of itself: where it runs from and which version it is; <paramref name="Uninstalling"/>
/// when Windows started it to uninstall (the running copy then quits, so its folder can go).
/// </summary>
internal sealed record LaunchNote(string Executable, string Version, bool Uninstalling = false);

[System.Text.Json.Serialization.JsonSourceGenerationOptions(PropertyNamingPolicy = System.Text.Json.Serialization.JsonKnownNamingPolicy.CamelCase)]
[System.Text.Json.Serialization.JsonSerializable(typeof(string[]))]
[System.Text.Json.Serialization.JsonSerializable(typeof(LaunchNote))]
internal sealed partial class SendToJson : System.Text.Json.Serialization.JsonSerializerContext;
