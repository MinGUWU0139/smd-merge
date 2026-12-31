using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace SmdVpkHelper;

/// <summary>
/// SourceBox VPKMOD: a small outer header followed by one standard LZ4 frame.
/// The decompressed frame contains UTF-8 metadata, a JPEG thumbnail and an
/// embedded standard Valve VPK.
/// </summary>
internal sealed class VpkModArchive
{
    private const uint ModMagic = 0x01444F4D; // "MOD\1"
    private const uint FrameMagic = 0x184D2204;

    public string SourcePath { get; }
    public string InnerVpkPath { get; }
    public ulong AppId { get; }
    public ulong[] WorkshopIds { get; }
    public short ModType { get; }
    public string Name { get; }
    public string Author { get; }
    public ulong AuthorSteamId { get; }
    public byte[] ImageData { get; }
    public long EmbeddedLength { get; }

    private VpkModArchive(string sourcePath, string innerVpkPath, ulong appId, ulong[] workshopIds, short modType,
        string name, string author, ulong authorSteamId, byte[] imageData, long embeddedLength)
    {
        SourcePath = sourcePath;
        InnerVpkPath = innerVpkPath;
        AppId = appId;
        WorkshopIds = workshopIds;
        ModType = modType;
        Name = name;
        Author = author;
        AuthorSteamId = authorSteamId;
        ImageData = imageData;
        EmbeddedLength = embeddedLength;
    }

    public static bool IsVpkMod(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        Span<byte> magic = stackalloc byte[4];
        return stream.Read(magic) == 4 && BinaryPrimitives.ReadUInt32LittleEndian(magic) == ModMagic;
    }

    public static VpkModArchive Open(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var bytes = File.ReadAllBytes(fullPath);
        if (bytes.Length < 10 || BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(0, 4)) != ModMagic)
        {
            throw new InvalidDataException("不是 SourceBox VPKMOD 文件。");
        }

        var pos = 4;
        var appId = ReadUInt64(bytes, ref pos);
        var workshopCount = ReadInt32(bytes, ref pos);
        if (workshopCount < 0 || workshopCount > 4096)
        {
            throw new InvalidDataException("VPKMOD workshop 列表长度异常。");
        }
        var workshops = new ulong[workshopCount];
        for (var i = 0; i < workshopCount; i++)
        {
            workshops[i] = ReadUInt64(bytes, ref pos);
        }
        var modType = ReadInt16(bytes, ref pos);
        if (pos + 4 > bytes.Length || BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(pos, 4)) != FrameMagic)
        {
            throw new InvalidDataException("VPKMOD 缺少 LZ4 帧数据。");
        }

        var decoded = DecodeLz4Frame(bytes, pos);
        var r = 0;
        var name = ReadDotNetString(decoded, ref r);
        var author = ReadDotNetString(decoded, ref r);
        var authorSteamId = ReadUInt64(decoded, ref r);
        var imageLength = ReadInt32(decoded, ref r);
        if (imageLength < 0 || imageLength > decoded.Length - r)
        {
            throw new InvalidDataException("VPKMOD 缩略图长度异常。");
        }
        var image = decoded.AsSpan(r, imageLength).ToArray();
        r += imageLength;
        var embeddedLength = ReadInt64(decoded, ref r);
        if (embeddedLength <= 0 || embeddedLength > decoded.Length - r || embeddedLength > int.MaxValue)
        {
            throw new InvalidDataException("VPKMOD 内嵌 VPK 长度异常。");
        }
        var embedded = decoded.AsSpan(r, (int)embeddedLength);
        if (embedded.Length < 4 || BinaryPrimitives.ReadUInt32LittleEndian(embedded.Slice(0, 4)) != 0x55AA1234)
        {
            throw new InvalidDataException("VPKMOD 内嵌数据不是标准 Valve VPK。");
        }

        var cacheOverride = Environment.GetEnvironmentVariable("SMD_VPKMOD_CACHE");
        var cacheDirectory = !string.IsNullOrWhiteSpace(cacheOverride)
            ? cacheOverride
            : Path.Combine(Path.GetDirectoryName(Environment.ProcessPath) ?? Path.GetTempPath(), "vpkmod_cache");
        Directory.CreateDirectory(cacheDirectory);
        var cacheKey = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var innerPath = Path.Combine(cacheDirectory, cacheKey + ".vpk");
        if (!IsUsableCache(innerPath, embeddedLength))
        {
            var temporary = innerPath + "." + Environment.ProcessId + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    output.Write(embedded);
                }
                try
                {
                    File.Move(temporary, innerPath, true);
                }
                catch (IOException) when (IsUsableCache(innerPath, embeddedLength))
                {
                    File.Delete(temporary);
                }
            }
            finally
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
        }

        return new VpkModArchive(fullPath, innerPath, appId, workshops, modType, name, author,
            authorSteamId, image, embeddedLength);
    }

    private static bool IsUsableCache(string path, long expectedLength)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length != expectedLength)
            {
                return false;
            }
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            Span<byte> magic = stackalloc byte[4];
            return stream.Read(magic) == 4 && BinaryPrimitives.ReadUInt32LittleEndian(magic) == 0x55AA1234;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static int ReadInt32(byte[] data, ref int pos)
    {
        Ensure(data, pos, 4);
        var value = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos, 4));
        pos += 4;
        return value;
    }

    private static short ReadInt16(byte[] data, ref int pos)
    {
        Ensure(data, pos, 2);
        var value = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(pos, 2));
        pos += 2;
        return value;
    }

    private static ulong ReadUInt64(byte[] data, ref int pos)
    {
        Ensure(data, pos, 8);
        var value = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(pos, 8));
        pos += 8;
        return value;
    }

    private static long ReadInt64(byte[] data, ref int pos)
    {
        Ensure(data, pos, 8);
        var value = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(pos, 8));
        pos += 8;
        return value;
    }

    private static void Ensure(byte[] data, int pos, int count)
    {
        if (pos < 0 || count < 0 || pos > data.Length - count)
        {
            throw new InvalidDataException("VPKMOD 数据被截断。");
        }
    }

    private static int Read7BitInt(byte[] data, ref int pos)
    {
        uint result = 0;
        for (var shift = 0; shift < 35; shift += 7)
        {
            Ensure(data, pos, 1);
            var value = data[pos++];
            result |= (uint)(value & 0x7F) << shift;
            if ((value & 0x80) == 0)
            {
                if (result > int.MaxValue)
                {
                    break;
                }
                return (int)result;
            }
        }
        throw new InvalidDataException("VPKMOD 字符串长度编码异常。");
    }

    private static string ReadDotNetString(byte[] data, ref int pos)
    {
        var length = Read7BitInt(data, ref pos);
        Ensure(data, pos, length);
        var value = Encoding.UTF8.GetString(data, pos, length);
        pos += length;
        return value;
    }

    private static void EnsureCapacity(ref byte[] buffer, int required)
    {
        if (required <= buffer.Length)
        {
            return;
        }
        var size = buffer.Length;
        while (size < required)
        {
            size = size > int.MaxValue / 2 ? int.MaxValue : size * 2;
            if (size < required)
            {
                if (size == int.MaxValue)
                {
                    throw new InvalidDataException("VPKMOD 解压数据过大。");
                }
            }
        }
        Array.Resize(ref buffer, size);
    }

    private static byte[] DecodeLz4Frame(byte[] source, int pos)
    {
        if (pos + 7 > source.Length || BinaryPrimitives.ReadUInt32LittleEndian(source.AsSpan(pos, 4)) != FrameMagic)
        {
            throw new InvalidDataException("无效的 LZ4 帧。");
        }
        pos += 4;
        var flags = source[pos++];
        var blockDescriptor = source[pos++];
        if ((flags >> 6) != 1 || (flags & 0x02) != 0)
        {
            throw new InvalidDataException("不支持的 LZ4 帧版本。");
        }
        var independent = (flags & 0x20) != 0;
        var blockChecksum = (flags & 0x10) != 0;
        var hasContentSize = (flags & 0x08) != 0;
        var contentChecksum = (flags & 0x04) != 0;
        var hasDictionary = (flags & 0x01) != 0;
        var blockSizeId = (blockDescriptor >> 4) & 7;
        var maxBlockSize = blockSizeId switch
        {
            4 => 64 * 1024,
            5 => 256 * 1024,
            6 => 1024 * 1024,
            7 => 4 * 1024 * 1024,
            _ => throw new InvalidDataException("无效的 LZ4 块大小。"),
        };
        ulong expectedSize = 0;
        if (hasContentSize)
        {
            Ensure(source, pos, 8);
            expectedSize = BinaryPrimitives.ReadUInt64LittleEndian(source.AsSpan(pos, 8));
            pos += 8;
            if (expectedSize > int.MaxValue)
            {
                throw new InvalidDataException("VPKMOD 解压尺寸过大。");
            }
        }
        if (hasDictionary)
        {
            Ensure(source, pos, 4);
            pos += 4;
        }
        Ensure(source, pos, 1);
        pos++; // Header checksum.

        var initialSize = expectedSize > 0 ? (int)expectedSize : Math.Max(maxBlockSize, 1024 * 1024);
        var output = new byte[Math.Max(initialSize, 1024)];
        var outLength = 0;
        while (true)
        {
            Ensure(source, pos, 4);
            var rawLength = BinaryPrimitives.ReadUInt32LittleEndian(source.AsSpan(pos, 4));
            pos += 4;
            if (rawLength == 0)
            {
                break;
            }
            var uncompressed = (rawLength & 0x80000000u) != 0;
            var blockLength = (int)(rawLength & 0x7FFFFFFFu);
            Ensure(source, pos, blockLength);
            var blockStart = outLength;
            if (uncompressed)
            {
                if (blockLength > maxBlockSize)
                {
                    throw new InvalidDataException("LZ4 未压缩块超过限制。");
                }
                EnsureCapacity(ref output, outLength + blockLength);
                Buffer.BlockCopy(source, pos, output, outLength, blockLength);
                outLength += blockLength;
            }
            else
            {
                DecodeLz4Block(source, pos, blockLength, ref output, ref outLength, blockStart, independent, maxBlockSize);
            }
            pos += blockLength;
            if (blockChecksum)
            {
                Ensure(source, pos, 4);
                pos += 4;
            }
        }
        if (contentChecksum)
        {
            Ensure(source, pos, 4);
            pos += 4;
        }
        if (hasContentSize && (ulong)outLength != expectedSize)
        {
            throw new InvalidDataException("VPKMOD LZ4 解压尺寸不匹配。");
        }
        return output.AsSpan(0, outLength).ToArray();
    }

    private static void DecodeLz4Block(byte[] source, int pos, int blockLength, ref byte[] output,
        ref int outLength, int blockStart, bool independent, int maxBlockSize)
    {
        var end = pos + blockLength;
        while (pos < end)
        {
            var token = source[pos++];
            var literals = token >> 4;
            if (literals == 15)
            {
                int extra;
                do
                {
                    Ensure(source, pos, 1);
                    if (pos >= end) throw new InvalidDataException("LZ4 块字面量长度损坏。");
                    extra = source[pos++];
                    literals += extra;
                } while (extra == 255);
            }
            if (pos > end - literals)
            {
                throw new InvalidDataException("LZ4 块字面量越界。");
            }
            EnsureCapacity(ref output, outLength + literals);
            Buffer.BlockCopy(source, pos, output, outLength, literals);
            outLength += literals;
            pos += literals;
            if (pos >= end)
            {
                break;
            }
            if (pos + 2 > end)
            {
                throw new InvalidDataException("LZ4 块偏移被截断。");
            }
            var offset = source[pos] | (source[pos + 1] << 8);
            pos += 2;
            var available = independent ? outLength - blockStart : outLength;
            if (offset <= 0 || offset > available)
            {
                throw new InvalidDataException("LZ4 回写偏移无效。");
            }
            var matchLength = token & 15;
            if (matchLength == 15)
            {
                int extra;
                do
                {
                    Ensure(source, pos, 1);
                    if (pos >= end) throw new InvalidDataException("LZ4 块匹配长度损坏。");
                    extra = source[pos++];
                    matchLength += extra;
                } while (extra == 255);
            }
            matchLength += 4;
            if (outLength - blockStart + matchLength > maxBlockSize)
            {
                throw new InvalidDataException("LZ4 解码块超过限制。");
            }
            EnsureCapacity(ref output, outLength + matchLength);
            for (var i = 0; i < matchLength; i++)
            {
                output[outLength + i] = output[outLength + i - offset];
            }
            outLength += matchLength;
        }
    }
}
