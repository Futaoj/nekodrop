// SPDX-License-Identifier: GPL-2.0-only
using System.IO;

namespace NekoDrop;

internal static class RelaySelfTest
{
    internal static int Run()
    {
        var folder = Directory.CreateTempSubdirectory("nekodrop-relay-");
        try
        {
            var still = Path.Combine(folder.FullName, "photo.jpg");
            var video = Path.Combine(folder.FullName, "photo.mp4");
            File.WriteAllBytes(still, [1]);
            File.WriteAllBytes(video, [2]);
            File.WriteAllText(Path.Combine(folder.FullName, "web.url"), "[InternetShortcut]\nURL=https://example.org/");

            var files = Relay.FilesToForward(folder.FullName, ["photo.jpg", "photo.mp4", "web.url", "photo.jpg"]);
            if (!files.SequenceEqual([still, video]))
                throw new InvalidOperationException("Relay must keep both received media files, once each");
            Console.WriteLine("PASS relay forwards both same-stem media files");
            return 0;
        }
        finally { folder.Delete(recursive: true); }
    }
}
