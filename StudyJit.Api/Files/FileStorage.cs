using System.Security.Cryptography;
using System.Text;

namespace StudyJit.Api.Files;

public class StorageOptions
{
    /// <summary>Where uploaded files are kept: a Docker volume at /shared-files on the server (see docker-compose.yml).</summary>
    public string Root { get; set; } = "storage";
    /// <summary>Biggest file, in bytes (Storage__MaxFileBytes).</summary>
    public long MaxFileBytes { get; set; } = 2L * 1024 * 1024 * 1024;
    /// <summary>All of an account's files together, in bytes (Storage__MaxUserBytes): everyone shares the server's disk.</summary>
    public long MaxUserBytes { get; set; } = 10L * 1024 * 1024 * 1024;
}

/// <summary>
/// Uploaded and downloaded files on disk: {root}/{user}/{a folder of its own}/{name}, so equal names never collide (files
/// from before that are right in the user's folder). Uploads and downloads that aren't finished are in {user}/.parts.
/// </summary>
public class FileStorage(StorageOptions options, ILogger<FileStorage> log)
{
    /// <summary>Names never start with a dot (<see cref="SafeName"/>), so none can be this.</summary>
    const string Parts = ".parts";
    /// <summary>An unfinished upload is given up after this.</summary>
    static readonly TimeSpan PartLife = TimeSpan.FromHours(24);
    const int MaxNameBytes = 200;

    public string Root { get; } = Path.GetFullPath(options.Root);
    public long MaxFileBytes => options.MaxFileBytes;
    public long MaxUserBytes => options.MaxUserBytes;

    public string UserFolder(string userId)
    {
        var folder = Path.Combine(Root, userId);
        Directory.CreateDirectory(folder);
        return folder;
    }

    string PartsFolder(string userId) => Path.Combine(UserFolder(userId), Parts);

    /// <summary>Where an upload's chunks gather until it's whole; the same <paramref name="upload"/> (what's uploaded, to where) is the same file.</summary>
    public string PartPath(string userId, string upload)
    {
        Directory.CreateDirectory(PartsFolder(userId));
        return Path.Combine(PartsFolder(userId), Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(upload)))[..32]);
    }

    /// <summary>An empty folder for a download in progress; the caller deletes it.</summary>
    public string NewPartFolder(string userId) => Directory.CreateDirectory(Path.Combine(PartsFolder(userId), Guid.NewGuid().ToString("N"))).FullName;

    /// <summary>What unfinished uploads and downloads take up, after removing the ones given up.</summary>
    public long PartBytes(string userId)
    {
        var folder = new DirectoryInfo(PartsFolder(userId));
        if (!folder.Exists)
            return 0;
        long total = 0;
        try
        {
            foreach (var part in folder.EnumerateFiles("*", SearchOption.AllDirectories))
                if (DateTime.UtcNow - part.LastWriteTimeUtc > PartLife)
                    part.Delete();
                else
                    total += part.Length;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // One finished or went meanwhile.
        }
        return total;
    }

    /// <summary>Takes a finished file in under the name the user gave it; returns where it's kept.</summary>
    public string Keep(string userId, string partPath, string fileName)
    {
        var folder = Directory.CreateDirectory(Path.Combine(UserFolder(userId), Guid.NewGuid().ToString("N"))).FullName;
        var path = Path.Combine(folder, SafeName(fileName));
        File.Move(partPath, path);
        return path;
    }

    public static string SafeName(string fileName)
    {
        var name = Path.GetFileName(fileName.Replace('\\', '/'));
        foreach (var c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        name = name.Trim().TrimStart('.');
        return name.Length == 0 ? "file" : Shorten(name);
    }

    /// <summary>Within what a file system takes for a name (255 bytes, and most letters outside English are two or three), keeping the extension.</summary>
    static string Shorten(string name)
    {
        if (Encoding.UTF8.GetByteCount(name) <= MaxNameBytes)
            return name;
        var ext = Path.GetExtension(name);
        if (Encoding.UTF8.GetByteCount(ext) > 20)
            ext = "";
        var left = MaxNameBytes - Encoding.UTF8.GetByteCount(ext);
        var start = new StringBuilder();
        foreach (var rune in name[..^ext.Length].EnumerateRunes())
        {
            if ((left -= rune.Utf8SequenceLength) < 0)
                break;
            start.Append(rune.ToString());
        }
        return start.ToString().TrimEnd() + ext;
    }

    /// <summary>Removes a file if it's under the storage root; a missing file is fine.</summary>
    public void Delete(string path)
    {
        var full = Path.GetFullPath(path);
        if (!full.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            log.LogWarning("Not deleting {Path}: outside the storage root.", path);
            return;
        }
        try
        {
            File.Delete(full);
            // The folder it had to itself.
            var folder = Path.GetDirectoryName(full)!;
            if (Path.GetDirectoryName(Path.GetDirectoryName(folder)) == Root && !Directory.EnumerateFileSystemEntries(folder).Any())
                Directory.Delete(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.LogWarning(e, "Couldn't delete {Path}.", full);
        }
    }

    public void DeleteUserFolder(string userId)
    {
        var folder = Path.Combine(Root, userId);
        try
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.LogWarning(e, "Couldn't delete {Folder}.", folder);
        }
    }

    public static string? MimeTypeOf(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".pdf" => "application/pdf",
        ".txt" => "text/plain",
        ".md" => "text/markdown",
        ".csv" => "text/csv",
        ".json" => "application/json",
        ".html" or ".htm" => "text/html",
        ".xml" => "application/xml",
        ".doc" => "application/msword",
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".ppt" => "application/vnd.ms-powerpoint",
        ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".mp3" => "audio/mpeg",
        ".m4a" => "audio/mp4",
        ".wav" => "audio/wav",
        ".mp4" => "video/mp4",
        ".webm" => "video/webm",
        _ => null,
    };
}
