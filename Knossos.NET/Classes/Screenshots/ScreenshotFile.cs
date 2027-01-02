using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace Knossos.NET.Classes.Screenshots;

public sealed record ScreenshotFile(string Path, string Name, DateTime ModifiedUtc, string MimeType)
{
    public DateTime ModifiedLocal => ModifiedUtc.ToLocalTime();

    internal static ScreenshotFile[] ReadFolder(string path, CancellationToken token)
    {
        try
        {
            return new DirectoryInfo(path).EnumerateFiles()
                .Select(file =>
                {
                    token.ThrowIfCancellationRequested();
                    var mimeType = file.Extension.ToLowerInvariant() switch
                    {
                        ".png" => "image/png",
                        ".jpeg" or ".jpg" => "image/jpeg",
                        ".bmp" => "image/bmp",
                        _ => null
                    };
                    return mimeType == null ? null :
                        new ScreenshotFile(file.FullName, file.Name, file.LastWriteTimeUtc, mimeType);
                })
                .OfType<ScreenshotFile>()
                .OrderByDescending(file => file.ModifiedUtc)
                .ThenBy(file => file.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
    }
}
