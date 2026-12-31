using System.Globalization;
using System.Text;
using System.Text.Json;
using ValvePak;

namespace SmdVpkHelper;

internal static class Program
{
    private static readonly StreamWriter Output = new(Console.OpenStandardOutput(), new UTF8Encoding(false))
    {
        AutoFlush = true,
    };

    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private static void Emit(object payload) => Output.WriteLine(JsonSerializer.Serialize(payload));

    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0)
            {
                Emit(new { type = "error", message = "usage: smd_vpk --list|--extract-list|--verify <vpk|vpkmod> ..." });
                return 2;
            }

            return args[0] switch
            {
                "--list" when args.Length == 2 => ListPackage(args[1]),
                "--extract-list" when args.Length == 4 => ExtractList(args[1], args[2], args[3]),
                "--verify" when args.Length == 2 => VerifyPackage(args[1]),
                _ => Usage(),
            };
        }
        catch (Exception ex)
        {
            Emit(new { type = "error", message = ex.Message, detail = ex.GetType().FullName });
            return 1;
        }
    }

    private static int Usage()
    {
        Emit(new { type = "error", message = "usage: smd_vpk --list <vpk|vpkmod> | --extract-list <vpk|vpkmod> <outdir> <listfile> | --verify <vpk|vpkmod>" });
        return 2;
    }

    private static string ResolvePackagePath(string inputPath, out VpkModArchive? mod)
    {
        var fullPath = Path.GetFullPath(inputPath);
        mod = VpkModArchive.IsVpkMod(fullPath) ? VpkModArchive.Open(fullPath) : null;
        return mod is null ? fullPath : mod.InnerVpkPath;
    }

    private static List<PackageEntry> AllEntries(Package package)
    {
        var result = new List<PackageEntry>();
        if (package.Entries is null)
        {
            return result;
        }

        foreach (var group in package.Entries)
        {
            result.AddRange(group.Value);
        }
        return result;
    }

    private static int ListPackage(string vpkPath)
    {
        var sourcePath = Path.GetFullPath(vpkPath);
        var path = ResolvePackagePath(sourcePath, out var mod);
        using var package = Package.Open(path, StringComparison.OrdinalIgnoreCase);
        var entries = AllEntries(package);
        long totalSize = 0;
        var archives = new SortedSet<int>();
        foreach (var entry in entries)
        {
            totalSize += Convert.ToInt64(entry.TotalLength, CultureInfo.InvariantCulture);
            archives.Add(entry.ArchiveIndex);
        }
        archives.Remove(Package.DirectoryArchiveIndex);

        var meta = new Dictionary<string, object?>
        {
            ["type"] = "meta",
            ["path"] = sourcePath,
            ["version"] = package.Version,
            ["isDirVpk"] = package.IsDirVPK,
            ["hasChunkFiles"] = package.HasChunkFiles,
            ["isSigned"] = package.IsSigned,
            ["entries"] = entries.Count,
            ["totalSize"] = totalSize,
            ["chunkFiles"] = archives.Count,
            ["directoryFileSize"] = new FileInfo(sourcePath).Length,
            ["headerSize"] = package.HeaderSize,
            ["treeSize"] = package.TreeSize,
            ["isVpkMod"] = mod is not null,
        };
        if (mod is not null)
        {
            meta["innerVpkPath"] = mod.InnerVpkPath;
            meta["embeddedSize"] = mod.EmbeddedLength;
            meta["modName"] = mod.Name;
            meta["modAuthor"] = mod.Author;
            meta["modAuthorSteamId"] = mod.AuthorSteamId;
            meta["modAppId"] = mod.AppId;
            meta["modType"] = mod.ModType;
            meta["modWorkshopIds"] = string.Join(",", mod.WorkshopIds.Select(static id => id.ToString(CultureInfo.InvariantCulture)));
            meta["modThumbnail"] = mod.ImageData.Length == 0 ? "" : Convert.ToBase64String(mod.ImageData);
        }
        Emit(meta);

        foreach (var entry in entries)
        {
            Emit(new
            {
                type = "entry",
                path = entry.GetFullPath().Replace('\\', '/'),
                name = entry.GetFileName(),
                dir = entry.GetDirectoryPath().Replace('\\', '/'),
                kind = entry.TypeName,
                size = Convert.ToInt64(entry.TotalLength, CultureInfo.InvariantCulture),
                stored = Convert.ToInt64(entry.Length, CultureInfo.InvariantCulture),
                crc32 = entry.CRC32.ToString("X8", CultureInfo.InvariantCulture),
                archive = entry.ArchiveIndex,
                offset = Convert.ToInt64(entry.Offset, CultureInfo.InvariantCulture),
            });
        }
        Emit(new { type = "done", count = entries.Count });
        return 0;
    }

    private static PackageEntry? Find(Package package, List<PackageEntry> entries, string normalized)
    {
        var found = package.FindEntry(normalized);
        if (found is not null)
        {
            return found;
        }
        foreach (var entry in entries)
        {
            if (string.Equals(entry.GetFullPath(), normalized, StringComparison.OrdinalIgnoreCase))
            {
                return entry;
            }
        }
        return null;
    }

    private static string SafeDestination(string root, string relative)
    {
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var rel = relative.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
        var parts = rel.Split([Path.DirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Any(static p => p == "." || p == ".."))
        {
            throw new InvalidDataException("Unsafe package entry path: " + relative);
        }
        var dest = Path.GetFullPath(Path.Combine([fullRoot, .. parts]));
        if (!dest.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Unsafe package entry path: " + relative);
        }
        return dest;
    }

    private static int ExtractList(string vpkPath, string outDir, string listFile)
    {
        var path = ResolvePackagePath(vpkPath, out _);
        var wanted = new List<string>();
        foreach (var line in File.ReadLines(listFile, Encoding.UTF8))
        {
            var value = line.Trim();
            if (value.Length > 0)
            {
                wanted.Add(value.Replace('\\', '/'));
            }
        }
        Directory.CreateDirectory(outDir);
        using var package = Package.Open(path, StringComparison.OrdinalIgnoreCase);
        var entries = AllEntries(package);
        var succeeded = 0;
        var failed = 0;
        for (var i = 0; i < wanted.Count; i++)
        {
            var requested = wanted[i];
            try
            {
                var entry = Find(package, entries, requested);
                if (entry is null)
                {
                    failed++;
                    Emit(new { type = "progress", done = i + 1, total = wanted.Count, path = requested, ok = false, error = "entry not found" });
                    continue;
                }
                var fullPath = entry.GetFullPath().Replace('\\', '/');
                var dest = SafeDestination(outDir, fullPath);
                var parent = Path.GetDirectoryName(dest);
                if (!string.IsNullOrEmpty(parent))
                {
                    Directory.CreateDirectory(parent);
                }
                using (var stream = package.GetMemoryMappedStreamIfPossible(entry))
                using (var file = File.Create(dest))
                {
                    stream.CopyTo(file, 1024 * 1024);
                }
                succeeded++;
                Emit(new { type = "progress", done = i + 1, total = wanted.Count, path = fullPath, size = Convert.ToInt64(entry.TotalLength, CultureInfo.InvariantCulture), ok = true });
            }
            catch (Exception ex)
            {
                failed++;
                Emit(new { type = "progress", done = i + 1, total = wanted.Count, path = requested, ok = false, error = ex.Message });
            }
        }
        Emit(new { type = "done", total = wanted.Count, succeeded, failed, outDir = Path.GetFullPath(outDir) });
        return failed == 0 ? 0 : 1;
    }

    private static int VerifyPackage(string vpkPath)
    {
        var path = ResolvePackagePath(vpkPath, out _);
        using var package = Package.Open(path, StringComparison.OrdinalIgnoreCase);
        var progress = new SyncProgress<(int step, int totalSteps, string message)>(value =>
            Emit(new { type = "progress", step = value.step, totalSteps = value.totalSteps, message = value.message }));
        package.Verify(progress, CancellationToken.None);
        Emit(new { type = "done", verified = true });
        return 0;
    }
}
