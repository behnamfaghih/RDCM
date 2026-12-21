using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;

namespace RDCM;

/// <summary>
/// D4: a backup passphrase, held only in memory in a pinned buffer that Dispose clears. It is never stored, logged,
/// shown or copied anywhere else, and it has no text form.
/// </summary>
internal sealed class BackupPassphrase : IDisposable
{
    /// <summary>The passphrase fields' limit, which the recovery prompt also keeps.</summary>
    public const int MaxLength = 1024;
    private readonly char[] _characters;

    private BackupPassphrase(int length) => _characters = GC.AllocateArray<char>(length, pinned: true);

    public int Length => _characters.Length;

    internal ReadOnlySpan<char> Characters => _characters;

    public static BackupPassphrase From(ReadOnlySpan<char> characters)
    {
        var passphrase = new BackupPassphrase(characters.Length);
        characters.CopyTo(passphrase._characters);
        return passphrase;
    }

    /// <summary>Copies a password box's protected text without making a string of it.</summary>
    public static BackupPassphrase From(SecureString text)
    {
        var passphrase = new BackupPassphrase(text.Length);
        var copy = Marshal.SecureStringToGlobalAllocUnicode(text);
        try { Marshal.Copy(copy, passphrase._characters, 0, text.Length); }
        finally { Marshal.ZeroFreeGlobalAllocUnicode(copy); }
        return passphrase;
    }

    public bool Matches(BackupPassphrase other) => Characters.SequenceEqual(other.Characters);

    /// <summary>False for a lone surrogate, which has no UTF-8 form for the key derivation.</summary>
    public bool IsWellFormed
    {
        get
        {
            ReadOnlySpan<char> rest = _characters;
            while (!rest.IsEmpty)
            {
                if (Rune.DecodeFromUtf16(rest, out _, out var used) != OperationStatus.Done) return false;
                rest = rest[used..];
            }
            return true;
        }
    }

    public void Dispose() => CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(_characters.AsSpan()));

    public override string ToString() => nameof(BackupPassphrase);
}

/// <summary>
/// D4: the optional passphrase envelope around a whole workspace backup, with in-box cryptography only. Little-endian:
/// magic (8), envelope version (1), key derivation (1 = PBKDF2-HMAC-SHA256), cipher (1 = AES-256-GCM), reserved 0 (1),
/// iterations (4), salt (16), nonce (12), tag (16), then the encrypted backup archive. The 44 bytes before the tag are
/// the associated data, so a changed header fails like a wrong passphrase.
/// </summary>
internal static class WorkspaceBackupEnvelope
{
    /// <summary>OWASP's 2023 figure for PBKDF2-HMAC-SHA256.</summary>
    public const int Iterations = 600_000;
    /// <summary>Readers accept up to ten times today's count, so a hostile file can't hold a reader for minutes.</summary>
    public const int MaxIterations = 10 * Iterations;
    public const int HeaderLength = 44;
    public const int Overhead = HeaderLength + TagLength;
    private const byte Version = 1;
    private const byte Pbkdf2Sha256 = 1;
    private const byte Aes256Gcm = 1;
    private const int SaltLength = 16;
    private const int NonceLength = 12;
    private const int TagLength = 16;
    private const int KeyLength = 32;
    private static ReadOnlySpan<byte> Magic => [0x89, (byte)'R', (byte)'D', (byte)'C', (byte)'M', (byte)'E', (byte)'N', (byte)'C'];

    public static bool IsSealed(Stream file)
    {
        if (file.Length < Magic.Length) return false;
        Span<byte> start = stackalloc byte[Magic.Length];
        file.Position = 0;
        file.ReadExactly(start);
        file.Position = 0;
        return start.SequenceEqual(Magic);
    }

    public static void Seal(ReadOnlySpan<byte> archive, BackupPassphrase passphrase, Stream destination)
    {
        if (passphrase.Length == 0 || !passphrase.IsWellFormed)
            throw new ArgumentException("A backup passphrase can't be empty or have a lone surrogate.", nameof(passphrase));
        Span<byte> header = stackalloc byte[Overhead];
        Magic.CopyTo(header);
        header[8] = Version;
        header[9] = Pbkdf2Sha256;
        header[10] = Aes256Gcm;
        header[11] = 0;
        BinaryPrimitives.WriteUInt32LittleEndian(header[12..], Iterations);
        RandomNumberGenerator.Fill(header.Slice(16, SaltLength));
        RandomNumberGenerator.Fill(header.Slice(32, NonceLength));
        var ciphertext = GC.AllocateUninitializedArray<byte>(archive.Length);
        Span<byte> key = stackalloc byte[KeyLength];
        try
        {
            Rfc2898DeriveBytes.Pbkdf2(passphrase.Characters, header.Slice(16, SaltLength), key, Iterations, HashAlgorithmName.SHA256);
            using var aes = new AesGcm(key, TagLength);
            aes.Encrypt(header.Slice(32, NonceLength), archive, ciphertext, header.Slice(HeaderLength, TagLength), header[..HeaderLength]);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
        destination.Write(header);
        destination.Write(ciphertext);
    }

    /// <summary>
    /// The authenticated archive bytes. A structural fault is <see cref="InvalidDataException"/>, refused before any key
    /// derivation or allocation beyond the existing archive limit; a failed authentication is the one passphrase message.
    /// </summary>
    public static byte[] Open(Stream file, BackupPassphrase passphrase, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var length = file.Length - Overhead;
        if (length < 1 || length > WorkspaceBackupArchive.MaxArchiveBytes) throw Invalid();
        Span<byte> header = stackalloc byte[Overhead];
        file.Position = 0;
        file.ReadExactly(header);
        var iterations = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
        if (!header[..Magic.Length].SequenceEqual(Magic) || header[8] != Version || header[9] != Pbkdf2Sha256 ||
            header[10] != Aes256Gcm || header[11] != 0 || iterations is < Iterations or > MaxIterations)
            throw Invalid();

        var ciphertext = GC.AllocateUninitializedArray<byte>((int)length);
        for (var offset = 0; offset < ciphertext.Length;)
        {
            cancellation.ThrowIfCancellationRequested();
            var block = ciphertext.AsSpan(offset, Math.Min(64 * 1024, ciphertext.Length - offset));
            file.ReadExactly(block);
            offset += block.Length;
        }
        var archive = GC.AllocateUninitializedArray<byte>(ciphertext.Length);
        Span<byte> key = stackalloc byte[KeyLength];
        try
        {
            Rfc2898DeriveBytes.Pbkdf2(passphrase.Characters, header.Slice(16, SaltLength), key, (int)iterations, HashAlgorithmName.SHA256);
            cancellation.ThrowIfCancellationRequested();
            using var aes = new AesGcm(key, TagLength);
            aes.Decrypt(header.Slice(32, NonceLength), ciphertext, header.Slice(HeaderLength, TagLength), archive, header[..HeaderLength]);
            return archive;
        }
        catch (CryptographicException)
        {
            CryptographicOperations.ZeroMemory(archive);
            throw WrongPassphrase();
        }
        catch
        {
            CryptographicOperations.ZeroMemory(archive);
            throw;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    public static WorkspaceBackupException PassphraseRequired() => new(BackupProblem.PassphraseRequired,
        "This backup is protected by a passphrase. Enter the passphrase to open it.");

    // AES-GCM authenticates the key and every byte together, so the two causes give the same result.
    public static WorkspaceBackupException WrongPassphrase() => new(BackupProblem.WrongPassphrase,
        "The passphrase is wrong, or the backup was changed or damaged after it was made: the two can't be told apart. " +
        "Check the passphrase and try again. If it's right, this backup can't be used.");

    private static InvalidDataException Invalid() => new("The backup's passphrase envelope is invalid.");
}
