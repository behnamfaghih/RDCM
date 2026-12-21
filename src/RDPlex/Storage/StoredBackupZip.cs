using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace RDCM;

/// <summary>Reads the deliberately small v1 subset of ZIP before any payload allocation or decoding.</summary>
internal sealed class StoredBackupZip
{
    private const int EndLength = 22;
    private const int CentralHeaderLength = 46;
    private const int LocalHeaderLength = 30;
    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(value =>
    {
        var crc = (uint)value;
        for (var bit = 0; bit < 8; bit++)
            crc = (crc & 1) == 0 ? crc >> 1 : (crc >> 1) ^ 0xedb88320;
        return crc;
    }).ToArray();
    private readonly Stream _file;
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    public StoredBackupZip(Stream file, IReadOnlyDictionary<string, int> limits)
    {
        _file = file;
        if (file.Length < EndLength) throw Invalid();
        file.Position = file.Length - EndLength;
        Span<byte> end = stackalloc byte[EndLength];
        file.ReadExactly(end);
        var centralStart = U32(end, 16);
        var centralLength = U32(end, 12);
        if (U32(end, 0) != 0x06054b50 || U16(end, 4) != 0 || U16(end, 6) != 0 ||
            U16(end, 8) != limits.Count || U16(end, 10) != limits.Count || U16(end, 20) != 0 ||
            (long)centralStart + centralLength != file.Length - EndLength)
            throw Invalid();

        file.Position = centralStart;
        Span<byte> central = stackalloc byte[CentralHeaderLength];
        Span<byte> name = stackalloc byte[32];
        long expanded = 0;
        for (var index = 0; index < limits.Count; index++)
        {
            file.ReadExactly(central);
            var nameLength = U16(central, 28);
            var flags = U16(central, 8);
            var size = U32(central, 24);
            if (U32(central, 0) != 0x02014b50 || U16(central, 6) > 20 ||
                (flags & ~0x0800) != 0 || U16(central, 10) != 0 || U32(central, 20) != size ||
                nameLength == 0 || nameLength > name.Length || U16(central, 30) != 0 ||
                U16(central, 32) != 0 || U16(central, 34) != 0 || U32(central, 38) != 0)
                throw Invalid();

            var rawName = name[..nameLength];
            file.ReadExactly(rawName);
            var entryName = Encoding.ASCII.GetString(rawName);
            if (!limits.TryGetValue(entryName, out var limit) || size > limit ||
                !_entries.TryAdd(entryName, new((int)size, U32(central, 42), U32(central, 16), flags,
                    U16(central, 6), U32(central, 12))))
                throw Invalid();
            expanded += size;
        }
        if (file.Position != file.Length - EndLength || expanded > WorkspaceBackupArchive.MaxArchiveBytes)
            throw Invalid();

        Span<byte> local = stackalloc byte[LocalHeaderLength];
        long next = 0;
        foreach (var (entryName, entry) in _entries.OrderBy(pair => pair.Value.Offset))
        {
            var dataStart = next + LocalHeaderLength + entryName.Length;
            if (entry.Offset != next || dataStart + entry.Size > centralStart)
                throw Invalid();
            file.Position = next;
            file.ReadExactly(local);
            if (U32(local, 0) != 0x04034b50 || U16(local, 4) != entry.Version || U16(local, 6) != entry.Flags ||
                U16(local, 8) != 0 || U32(local, 10) != entry.DosTimestamp || U32(local, 14) != entry.Crc ||
                U32(local, 18) != entry.Size || U32(local, 22) != entry.Size ||
                U16(local, 26) != entryName.Length || U16(local, 28) != 0)
                throw Invalid();
            var rawName = name[..entryName.Length];
            file.ReadExactly(rawName);
            if (Encoding.ASCII.GetString(rawName) != entryName)
                throw Invalid();
            next = dataStart + entry.Size;
        }
        if (next != centralStart) throw Invalid();
    }

    public int Length(string name) => _entries[name].Size;

    public byte[] Read(string name, CancellationToken cancellation)
    {
        var entry = _entries[name];
        _file.Position = entry.Offset + LocalHeaderLength + name.Length;
        var bytes = GC.AllocateUninitializedArray<byte>(entry.Size);
        var crc = uint.MaxValue;
        for (var offset = 0; offset < bytes.Length;)
        {
            cancellation.ThrowIfCancellationRequested();
            var block = bytes.AsSpan(offset, Math.Min(64 * 1024, bytes.Length - offset));
            _file.ReadExactly(block);
            foreach (var value in block) crc = CrcTable[(crc ^ value) & 0xff] ^ (crc >> 8);
            offset += block.Length;
        }
        if (~crc != entry.Crc) throw Invalid();
        return bytes;
    }

    private static ushort U16(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt16LittleEndian(bytes[offset..]);

    private static uint U32(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);

    private static InvalidDataException Invalid() => new("The backup ZIP structure or entry integrity is invalid.");

    private sealed record Entry(int Size, uint Offset, uint Crc, ushort Flags, ushort Version, uint DosTimestamp);
}
