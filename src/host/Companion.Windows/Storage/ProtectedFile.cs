using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace Companion.Windows.Storage;

/// <summary>The result of reading a <see cref="ProtectedFile"/>.</summary>
/// <param name="Data">The decrypted contents; null if the file is missing or unreadable.</param>
/// <param name="Problem">Why an existing file could not be read; null otherwise.</param>
public sealed record ProtectedRead(byte[]? Data, string? Problem);

/// <summary>
/// A small file encrypted with DPAPI for the current Windows user (CurrentUser scope), so only this
/// user on this PC can read it, and any change to it makes decryption fail. <c>purpose</c> is mixed
/// in as DPAPI entropy, so one Companion file cannot be swapped in for another.
/// <para>
/// Writes are atomic: a temporary file next to the target, flushed to disk, then renamed over it. A
/// file that cannot be read is moved aside to <c>&lt;name&gt;.unreadable</c> (replacing an older one) so
/// the caller can start empty without destroying it.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class ProtectedFile(string path, string purpose)
{
    private readonly byte[] _entropy = Encoding.UTF8.GetBytes($"Companion/{purpose}");

    public string Path { get; } = path;

    public string QuarantinePath => Path + ".unreadable";

    public ProtectedRead Read()
    {
        byte[] encrypted;
        try
        {
            if (!File.Exists(Path))
            {
                return new ProtectedRead(null, null);
            }

            encrypted = File.ReadAllBytes(Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ProtectedRead(null, $"could not read {Path}: {ex.Message}");
        }

        try
        {
            return new ProtectedRead(Unprotect(encrypted, _entropy), null);
        }
        catch (CryptographicException)
        {
            return new ProtectedRead(null, Quarantine("it is damaged, was changed, or belongs to another Windows user"));
        }
    }

    /// <summary>Moves an unusable file aside. Returns a message describing what happened.</summary>
    public string Quarantine(string reason)
    {
        try
        {
            File.Move(Path, QuarantinePath, overwrite: true);
            return $"{Path} could not be used ({reason}); it was moved to {QuarantinePath}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"{Path} could not be used ({reason}), and could not be moved aside: {ex.Message}";
        }
    }

    /// <summary>Encrypts and writes <paramref name="plaintext"/> atomically. Throws <see cref="IOException"/> on failure.</summary>
    public void Write(ReadOnlySpan<byte> plaintext)
    {
        byte[] encrypted;
        try
        {
            encrypted = Protect(plaintext, _entropy);
        }
        catch (CryptographicException ex)
        {
            throw new IOException($"DPAPI could not encrypt the data: {ex.Message}", ex);
        }

        var temporary = Path + ".tmp";
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                stream.Write(encrypted);
                stream.Flush(flushToDisk: true);
            }

            // One rename replaces the old file: readers see the old or the new contents, never a mix.
            // Write-through makes the rename itself durable before this returns.
            if (!MoveFileEx(temporary, Path, MoveFileReplaceExisting | MoveFileWriteThrough))
            {
                throw new IOException($"could not replace {Path}: {new Win32Exception(Marshal.GetLastPInvokeError()).Message}");
            }
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new IOException(ex.Message, ex);
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    /// <summary>
    /// Makes the file unusable when it can no longer be rewritten: deletes it, else renames it to
    /// <c>&lt;name&gt;.invalidated</c>, else empties it in place (an empty file cannot be decrypted). A
    /// missing file is already unusable. Throws <see cref="IOException"/> if all three fail.
    /// </summary>
    public void Invalidate()
    {
        var errors = new List<string>();
        try
        {
            File.Delete(Path); // No error if it does not exist.
            if (!File.Exists(Path))
            {
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            errors.Add($"delete: {ex.Message}");
        }

        try
        {
            File.Move(Path, Path + ".invalidated", overwrite: true);
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            errors.Add($"rename: {ex.Message}");
        }

        try
        {
            using var stream = new FileStream(Path, FileMode.Truncate, FileAccess.Write, FileShare.None, 1, FileOptions.WriteThrough);
            stream.Flush(flushToDisk: true);
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            errors.Add($"empty: {ex.Message}");
        }

        throw new IOException($"{Path} is still usable ({string.Join("; ", errors)})");
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static unsafe byte[] Protect(ReadOnlySpan<byte> data, byte[] entropy)
    {
        fixed (byte* input = data)
        fixed (byte* salt = entropy)
        {
            var inBlob = new DataBlob { Size = (uint)data.Length, Data = input };
            var entropyBlob = new DataBlob { Size = (uint)entropy.Length, Data = salt };
            if (!CryptProtectData(&inBlob, null, &entropyBlob, 0, 0, CryptProtectUiForbidden, out var outBlob))
            {
                throw new CryptographicException(new Win32Exception(Marshal.GetLastPInvokeError()).Message);
            }

            return TakeBlob(outBlob);
        }
    }

    private static unsafe byte[] Unprotect(byte[] data, byte[] entropy)
    {
        fixed (byte* input = data)
        fixed (byte* salt = entropy)
        {
            var inBlob = new DataBlob { Size = (uint)data.Length, Data = input };
            var entropyBlob = new DataBlob { Size = (uint)entropy.Length, Data = salt };
            if (!CryptUnprotectData(&inBlob, 0, &entropyBlob, 0, 0, CryptProtectUiForbidden, out var outBlob))
            {
                throw new CryptographicException(new Win32Exception(Marshal.GetLastPInvokeError()).Message);
            }

            return TakeBlob(outBlob);
        }
    }

    /// <summary>Decrypts a DPAPI blob made without entropy, as PowerShell's ConvertFrom-SecureString makes them.</summary>
    internal static unsafe byte[] UnprotectUnsalted(byte[] data)
    {
        fixed (byte* input = data)
        {
            var inBlob = new DataBlob { Size = (uint)data.Length, Data = input };
            if (!CryptUnprotectData(&inBlob, 0, null, 0, 0, CryptProtectUiForbidden, out var outBlob))
            {
                throw new CryptographicException(new Win32Exception(Marshal.GetLastPInvokeError()).Message);
            }

            return TakeBlob(outBlob);
        }
    }

    /// <summary>The counterpart of <see cref="UnprotectUnsalted"/>, for tests.</summary>
    internal static unsafe byte[] ProtectUnsalted(ReadOnlySpan<byte> data)
    {
        fixed (byte* input = data)
        {
            var inBlob = new DataBlob { Size = (uint)data.Length, Data = input };
            if (!CryptProtectData(&inBlob, null, null, 0, 0, CryptProtectUiForbidden, out var outBlob))
            {
                throw new CryptographicException(new Win32Exception(Marshal.GetLastPInvokeError()).Message);
            }

            return TakeBlob(outBlob);
        }
    }

    /// <summary>Copies a DPAPI output blob, then wipes and frees the native copy.</summary>
    private static unsafe byte[] TakeBlob(DataBlob blob)
    {
        try
        {
            return new ReadOnlySpan<byte>(blob.Data, (int)blob.Size).ToArray();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(new Span<byte>(blob.Data, (int)blob.Size));
            LocalFree((nint)blob.Data);
        }
    }

    private const uint CryptProtectUiForbidden = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct DataBlob
    {
        public uint Size;
        public byte* Data;
    }

    [LibraryImport("crypt32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool CryptProtectData(
        DataBlob* dataIn, string? description, DataBlob* entropy, nint reserved, nint prompt, uint flags, out DataBlob dataOut);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool CryptUnprotectData(
        DataBlob* dataIn, nint description, DataBlob* entropy, nint reserved, nint prompt, uint flags, out DataBlob dataOut);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint memory);

    private const uint MoveFileReplaceExisting = 0x1;
    private const uint MoveFileWriteThrough = 0x8;

    [LibraryImport("kernel32.dll", EntryPoint = "MoveFileExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool MoveFileEx(string existingFileName, string newFileName, uint flags);
}
