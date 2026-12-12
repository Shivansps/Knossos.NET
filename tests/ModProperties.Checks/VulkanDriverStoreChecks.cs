using System.IO.Compression;
using System.Security.Cryptography;
using Knossos.NET;

static partial class Program
{
    static void VulkanDriverStoreChecks(string output)
    {
        const string libraryName = "libvulkan_fixture.so";
        var root = Path.Combine(output, "vulkan-drivers");
        var storeType = typeof(KnUtils).Assembly.GetType("Knossos.NET.Classes.VulkanDrivers.VulkanDriverStore")!;
        var store = Activator.CreateInstance(storeType, root, 28)!;
        var install = storeType.GetMethod("InstallAsync")!;

        // The importer reads these identification, type and machine fields from an ARM64 ELF header.
        byte[] libraryHeader = [0x7f, (byte)'E', (byte)'L', (byte)'F', 2, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 3, 0, 183, 0];
        MemoryStream CreateArchive(string metadata)
        {
            var stream = new MemoryStream();
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            {
                using (var writer = new StreamWriter(archive.CreateEntry("meta.json").Open()))
                    writer.Write(metadata);
                using (var library = archive.CreateEntry(libraryName).Open())
                    library.Write(libraryHeader);
                archive.CreateEntry("notes/README.txt");
            }
            stream.Position = 0;
            return stream;
        }

        Task Install(MemoryStream archive, string? digest = null) =>
            (Task)install.Invoke(store, [archive, "fixture.adpkg", null, digest])!;

        using var valid = CreateArchive($$"""{"name":"Fixture","libraryName":"{{libraryName}}","minApi":28}""");
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(valid.GetBuffer().AsSpan(0, (int)valid.Length)));
        Pump(Install(valid, "sha256:" + sha256));
        var installed = Directory.GetDirectories(root).Single();
        Check(File.ReadAllBytes(Path.Combine(installed, libraryName)).SequenceEqual(libraryHeader)
            && File.Exists(Path.Combine(installed, "install.json"))
            && !Directory.Exists(Path.Combine(installed, "notes")),
            "Vulkan ZIP import verifies the digest and publishes only supported entries");

        using var oversizedMetadata = CreateArchive(new string(' ', 64 * 1024 + 1));
        var rejected = false;
        try
        {
            Pump(Install(oversizedMetadata));
        }
        catch (InvalidDataException)
        {
            rejected = true;
        }

        Check(rejected && Directory.GetDirectories(root).SequenceEqual(new[] { installed }),
            "Vulkan ZIP import rejects oversized metadata and cleans up its staging directory");
    }
}
