using Knossos.NET;
using Knossos.NET.Classes.Helpers;
using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.NebulaApi;
using Knossos.NET.ViewModels;
using Knossos.NET.ViewModels.Templates.Tasks;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Knet = Knossos.NET.Knossos;

static partial class Program
{
    static void UploadArchiveSizeChecks(string output)
    {
        var method = typeof(TaskItemViewModel).GetMethod("PrepareModPkg", BindingFlags.Instance | BindingFlags.NonPublic)!;
        bool Prepare(ModPackage package, string path)
        {
            using var cancellation = new CancellationTokenSource();
            var task = (Task<bool>)method.Invoke(new TaskItemViewModel(), new object[] { package, path, cancellation })!;
            Pump(task);
            return task.Result;
        }

        var workspace = Directory.CreateDirectory(Path.Combine(output, "archive-size-workspace")).FullName;
        Directory.CreateDirectory(Path.Combine(workspace, "kn_upload"));
        var folder = Directory.CreateDirectory(Path.Combine(workspace, "payload", "data")).FullName;
        var content = new byte[4096];
        File.WriteAllBytes(Path.Combine(folder, "fixture.tbl"), content);
        var bundled7Zip = KnUtils.IsWindows ? "win/7za.exe" : KnUtils.IsMacOS
            ? "osx/7zz" : $"linux-{KnUtils.CpuArch.ToLowerInvariant()}/7zzs";
        var compressorPath = Path.GetFullPath(Path.Combine("Knossos.NET.Desktop", "Assets", "utils", bundled7Zip));
        Check(File.Exists(compressorPath), "the headless test can locate the desktop compressor");
        var compressorField = typeof(SevenZipConsoleWrapper)
            .GetField("pathToConsoleExecutable", BindingFlags.Static | BindingFlags.NonPublic)!;
        var previousCompressor = compressorField.GetValue(null);
        compressorField.SetValue(null, compressorPath);
        try
        {
            var plain = new ModPackage { name = "payload", folder = "payload" };
            Check(Prepare(plain, workspace) && plain.files!.Single() is { } plainArchive
                && plainArchive.extractedsize == content.LongLength && plainArchive.filesize != content.LongLength,
                "a normal upload records the extracted payload size separately from the compressed size");
            var vpPackage = new ModPackage { name = "payload", folder = "payload", isVp = true };
            Check(Prepare(vpPackage, workspace) && vpPackage.files!.Single().extractedsize
                == new FileInfo(Path.Combine(workspace, "kn_upload", "vps", "payload.vp")).Length,
                "a VP upload records the actual VP size, including its directory data");
            var tarPackage = new ModPackage { name = "payload", folder = "payload", environment = "macos" };
            Check(Prepare(tarPackage, workspace) && tarPackage.files!.Single().extractedsize == content.LongLength,
                "a tar.gz upload records its payload size without the intermediate TAR headers");
        }
        finally
        {
            compressorField.SetValue(null, previousCompressor);
        }

        var installed = Make("installed-archive-sizes", "1.0.0", Pkg("Core", "required"));
        installed.fullPath = workspace;
        installed.installed = true;
        var installedPackage = installed.packages.Single();
        ModFile Archive(char hash, string name, long? size = null) => new()
        {
            filename = name, checksum = new[] { "sha256", new string(hash, 64) }, extractedsize = size
        };
        var stored = Archive('a', "stored.7z", 9L * 1024 * 1024 * 1024);
        var installedOnly = Archive('b', "installed.7z");
        installedOnly.dest = "payload";
        installedPackage.files = new[] { stored, installedOnly };
        installedPackage.filelist = new ModFilelist[]
        {
            new() { archive = "installed.7z", origName = "data/fixture.tbl",
                checksum = new[] { "sha256", Convert.ToHexString(SHA256.HashData(content)) } }
        };
        Knet.AddMod(installed);

        var upload = Make("reuse-upload-archive-sizes", "1.0.0", Pkg("Core", "required"));
        var reused = Archive('A', "renamed.7z");
        var legacy = Archive('b', "legacy.7z");
        var missing = Archive('c', "missing.7z");
        upload.packages.Single().files = new[] { reused, legacy, missing };
        upload.tags = "Multiplayer, Custom";
        const BindingFlags internals = BindingFlags.Static | BindingFlags.NonPublic;
        var fill = typeof(Mod).Assembly.GetType("Knossos.NET.Classes.Tasks.UploadArchiveSizes")!
            .GetMethod("FillMissingAsync", internals)!;
        void FillSizes() => Pump((Task)fill.Invoke(null, new object?[] { upload, CancellationToken.None, null })!);
        FillSizes();
        Check(reused.extractedsize == stored.extractedsize && legacy.extractedsize == content.LongLength
            && missing.extractedsize == null,
            "reused archives recover 64-bit sizes by SHA-256 or verify installed contents, and unknown sizes stay optional");
        File.WriteAllBytes(Path.Combine(folder, "fixture.tbl"), new byte[] { 1, 2, 3 });
        legacy.extractedsize = null;
        FillSizes();
        Check(legacy.extractedsize == null, "changed installed data cannot provide a size for the published checksum");
        var serialize = typeof(Nebula).GetMethod("SerializeUploadMetadata", internals)!;
        using var wire = JsonDocument.Parse((string)serialize.Invoke(null, new object[] { upload, true })!);
        var files = wire.RootElement.GetProperty("packages")[0].GetProperty("files");
        Check(files[0].GetProperty("extractedsize").GetInt64() == stored.extractedsize
            && !files[2].TryGetProperty("extractedsize", out _)
            && wire.RootElement.GetProperty("tags").GetString() == upload.tags,
            "Nebula metadata includes known sizes and author tags, and omits unknown sizes");
    }
}
