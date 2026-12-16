using System.Security.Cryptography;

namespace AreaMap;

/// <summary>Finds the .hack//fragment disc image the client requires, by identity rather than by name.</summary>
internal static class DiscImage
{
    // Taken from the client's image, SHA-256 2343fa1fcd72634f...: its size and three 64 KB samples (volume descriptor, middle, tail).
    private const long ImageSize = 1_229_619_200;
    private const int SampleLength = 0x10000;
    private static readonly (long Offset, string Sha256)[] Samples =
    {
        (0x8000, "b3bb322248bacc8e0d6efb13cc5e95cdcb83985c10640324cb177a9cc04ac4a8"),
        (0x20000000, "c5f713a0cfc2bf8e35d943200fcb33326f1f59ad373349acaad0f9ffb07b6ad5"),
        (ImageSize - SampleLength, "e307603ad5b31c773d3a1e2c0cac5e3c207c67607a309751d8bae9445fd336fd"),
    };

    /// <summary>The matching image; else the only .iso there is; else null. why says which.</summary>
    public static string? Find(out string why) => Find(out why, out _);

    /// <summary>As <see cref="Find(out string)"/>; candidates is how many .iso files were seen.</summary>
    public static string? Find(out string why, out int candidates)
    {
        var files = Candidates();
        candidates = files.Count;
        foreach (var file in files)
            if (Matches(file))
            {
                why = $"disc image {Path.GetFileName(file)}";
                return file;
            }
        if (files.Count == 1)
        {
            why = $"disc image {Path.GetFileName(files[0])} (not the image the client checks)";
            return files[0];
        }
        why = files.Count == 0 ? "no disc image found in the Iso folder" : $"{files.Count} disc images, none is the one the client checks";
        return null;
    }

    public static bool Matches(string file)
    {
        try
        {
            using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.RandomAccess);
            if (f.Length != ImageSize)
                return false;
            var buf = new byte[SampleLength];
            foreach (var (offset, sha) in Samples)
            {
                f.Position = offset;
                f.ReadExactly(buf);
                if (!Convert.ToHexString(SHA256.HashData(buf)).Equals(sha, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // The launcher passes --iso <dir or file>; the default folder is Iso next to the client folder or inside it.
    private static List<string> Candidates()
    {
        var places = new List<string>();
        var args = Environment.GetCommandLineArgs();
        for (var i = 0; i + 1 < args.Length; i++)
            if (args[i] == "--iso")
                places.Add(args[i + 1]);
        var dir = Path.GetDirectoryName(Environment.ProcessPath ?? "");
        for (var i = 0; i < 2 && !string.IsNullOrEmpty(dir); i++, dir = Path.GetDirectoryName(dir))
            places.Add(Path.Combine(dir, "Iso"));
        var files = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in places)
        {
            try
            {
                if (File.Exists(p))
                    files.Add(Path.GetFullPath(p));
                else if (Directory.Exists(p))
                    foreach (var f in Directory.EnumerateFiles(p, "*.iso"))
                        files.Add(Path.GetFullPath(f));
            }
            catch (Exception)
            {
                // An unreadable place holds no image.
            }
        }
        return files.ToList();
    }
}
