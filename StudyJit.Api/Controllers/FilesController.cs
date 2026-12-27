using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using StudyJit.Api.Auth;
using StudyJit.Api.Data;
using StudyJit.Api.Files;
using StudyJit.Api.Quizzes;

namespace StudyJit.Api.Controllers;

public record FileRow(
    int Id,
    string Name,
    [property: JsonPropertyName("folder_id")] int? FolderId,
    [property: JsonPropertyName("course_id")] int? CourseId,
    long Size,
    [property: JsonPropertyName("mime_type")] string? MimeType,
    [property: JsonPropertyName("uploaded_at")] DateTimeOffset UploadedAt);

public record MoveItemRequest([property: JsonPropertyName("folder_id")] int? FolderId);

public record DeleteItemsRequest(int[] Ids);

public record DownloadFilesRequest(int[] Ids, string? Name = null);

public record YouTubeRequest(string? Url, string? Folder, int? Course = null);

public record ChunkResponse(bool Success, long Start, long End, long Total, int? FolderId);

public record DeletedFileResponse(bool Success, int Id);

/// <summary>The user's files: uploads (in chunks) and YouTube downloads, which quizzes are generated from.</summary>
[Route("api/items/files")]
public partial class FilesController(ApiDbContext db, ICurrentUser me, FileStorage storage, TimeProvider clock, IOptions<JsonOptions> json,
    StudySetSync studySets, QuizGenerationQueue queue, Attempts attempts) : ApiControllerBase
{
    /// <summary>Most a chunk may be (the web app sends 5 MB).</summary>
    const int MaxChunkBytes = 16 * 1024 * 1024;
    const int MaxFiles = 5000;
    const int YouTubeAnHour = 20;

    /// <summary>Every file, or with course={id} a course's, newest first (the web app picks a folder's own).</summary>
    [HttpGet]
    [ProducesResponseType<List<FileRow>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(int? course, CancellationToken ct)
    {
        var userId = me.Id;
        var files = db.Files.Where(f => f.UserId == userId);
        if (course != null)
            files = files.Where(f => f.CourseId == course);
        return Ok(await files.OrderByDescending(f => f.UploadedAt)
            .Select(f => new FileRow(f.Id, f.Name, f.FolderId, f.CourseId, f.Size, f.MimeType, f.UploadedAt)).ToListAsync(ct));
    }

    [HttpDelete("{id:int}")]
    [ProducesResponseType<DeletedFileResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Delete(int id)
    {
        var userId = me.Id;
        var file = await db.Files.FirstOrDefaultAsync(f => f.Id == id && f.UserId == userId);
        if (file == null)
            return NotFoundError("File not found.");
        db.Files.Remove(file);
        await db.SaveChangesAsync();
        storage.Delete(file.Path);
        await studySets.FoldersChangedAsync([file.FolderId], CancellationToken.None);
        return Ok(new DeletedFileResponse(true, id));
    }

    [HttpPost("delete")]
    [ProducesResponseType<SuccessResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> DeleteMany(DeleteItemsRequest request)
    {
        if (request.Ids is not { Length: > 0 })
            return BadRequestError("No file IDs provided.");
        var userId = me.Id;
        var files = await db.Files.Where(f => f.UserId == userId && request.Ids.Contains(f.Id)).ToListAsync();
        db.Files.RemoveRange(files);
        await db.SaveChangesAsync();
        foreach (var file in files)
            storage.Delete(file.Path);
        await studySets.FoldersChangedAsync(files.Select(f => f.FolderId), CancellationToken.None);
        return Ok(Success());
    }

    /// <summary>The file itself, as an attachment.</summary>
    [HttpGet("{id:int}/download")]
    public async Task<IActionResult> Download(int id, CancellationToken ct)
    {
        var userId = me.Id;
        var file = await db.Files.FirstOrDefaultAsync(f => f.Id == id && f.UserId == userId, ct);
        if (file == null || !System.IO.File.Exists(file.Path))
            return NotFoundError("File not found.");
        return PhysicalFile(file.Path, file.MimeType ?? "application/octet-stream", file.Name, enableRangeProcessing: true);
    }

    /// <summary>
    /// Several files in one zip, each inside a folder named after its course folder (files outside folders sit at the
    /// top). The zip is built in a temporary file, removed once it's sent.
    /// </summary>
    [HttpPost("download")]
    [EnableRateLimiting(RateLimits.Zip)]
    public async Task<IActionResult> DownloadMany(DownloadFilesRequest request, CancellationToken ct)
    {
        if (request.Ids is not { Length: > 0 })
            return BadRequestError("No file IDs provided.");
        var userId = me.Id;
        var files = await db.Files.Where(f => f.UserId == userId && request.Ids.Contains(f.Id)).OrderBy(f => f.Name).ToListAsync(ct);
        files = files.Where(f => System.IO.File.Exists(f.Path)).ToList();
        if (files.Count == 0)
            return NotFoundError("Files not found.");
        var folderIds = files.Select(f => f.FolderId).OfType<int>().Distinct().ToList();
        var folders = await db.Folders.Where(f => f.UserId == userId && folderIds.Contains(f.Id)).ToDictionaryAsync(f => f.Id, f => f.Name, ct);

        var zipPath = Path.Combine(Path.GetTempPath(), $"studyjit-{Guid.NewGuid():N}.zip");
        try
        {
            await using (var output = new FileStream(zipPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create))
            {
                var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var file in files)
                {
                    var folder = file.FolderId is { } id && folders.TryGetValue(id, out var name) ? FileStorage.SafeName(name) + "/" : "";
                    var entryName = UniqueEntry(used, folder, FileStorage.SafeName(file.Name));
                    var entry = zip.CreateEntry(entryName, CompressionLevel.Fastest);
                    entry.LastWriteTime = file.UploadedAt;
                    await using var source = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
                    await using var target = entry.Open();
                    await source.CopyToAsync(target, ct);
                }
            }
        }
        catch
        {
            System.IO.File.Delete(zipPath);
            throw;
        }

        var zipName = FileStorage.SafeName(string.IsNullOrWhiteSpace(request.Name) ? "files" : request.Name);
        var stream = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        return File(stream, "application/zip", zipName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? zipName : zipName + ".zip");
    }

    /// <summary>"notes.pdf", then "notes (2).pdf" if the zip already holds one.</summary>
    static string UniqueEntry(HashSet<string> used, string folder, string name)
    {
        var entry = folder + name;
        for (var n = 2; !used.Add(entry); n++)
            entry = $"{folder}{Path.GetFileNameWithoutExtension(name)} ({n}){Path.GetExtension(name)}";
        return entry;
    }

    /// <summary>Moves a file into a files folder (or to the top with a null folder_id).</summary>
    [HttpPatch("move/{id:int}")]
    [ProducesResponseType<SuccessResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Move(int id, MoveItemRequest request)
    {
        var userId = me.Id;
        if (request.FolderId != null && !await db.Folders.AnyAsync(f => f.Id == request.FolderId && f.UserId == userId && f.Context == FolderContext.Files))
            return NotFoundError("Folder not found.");
        var moved = await db.Files.Where(f => f.Id == id && f.UserId == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.FolderId, request.FolderId));
        return moved == 0 ? NotFoundError("File not found.") : Ok(Success());
    }

    /// <summary>
    /// Two uses, told apart by Content-Type:
    /// <list type="bullet">
    ///   <item>A chunk of a file: the raw bytes, with Content-Range (bytes start-end/total), X-Filename (URL-encoded) and
    ///   X-Folder (a folder id or "root"). Chunks come in order; the file is listed once the last one arrives, replacing one
    ///   with the same name in the same place.</item>
    ///   <item>application/json { url, folder }: downloads a YouTube video, answering with server-sent events
    ///   ({ percent }, then { status: "complete" } or { status: "error", error }).</item>
    /// </list>
    /// </summary>
    [HttpPost("upload")]
    [EnableRateLimiting(RateLimits.Upload)]
    [RequestSizeLimit(MaxChunkBytes)]
    [RawBody]
    [ProducesResponseType<ChunkResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Upload([FromServices] YouTubeDownloader youTube, CancellationToken ct)
    {
        if (Request.ContentType?.Contains("application/json", StringComparison.OrdinalIgnoreCase) == true)
        {
            YouTubeRequest? request;
            try
            {
                request = await JsonSerializer.DeserializeAsync<YouTubeRequest>(Request.Body, json.Value.JsonSerializerOptions, ct);
            }
            catch (JsonException)
            {
                return BadRequestError("Missing YouTube URL.");
            }
            if (string.IsNullOrWhiteSpace(request?.Url))
                return BadRequestError("Missing YouTube URL.");
            if (request.Course != null && !await CoursesController.Owns(db, me.Id, request.Course.Value, ct))
                return NotFoundError("Course not found.");
            if (await NoRoomAsync(me.Id, 0, ct) is { } full)
                return BadRequestError(full);
            if (!attempts.TryTake($"youtube:{me.Id}", YouTubeAnHour, TimeSpan.FromHours(1)))
                return Error(StatusCodes.Status429TooManyRequests, "That's a lot of videos. Please try again in an hour.");
            await DownloadYouTube(youTube, request.Url.Trim(), FoldersController.ParseFolder(request.Folder), request.Course, ct);
            return new EmptyResult();
        }

        // Several files going up together are generated from once, not once each.
        using var uploading = queue.Uploading(me.Id);
        var range = ContentRangePattern().Match(Request.Headers.ContentRange.ToString());
        var fileName = Uri.UnescapeDataString(Request.Headers["X-Filename"].ToString());
        if (!range.Success || fileName.Length == 0 || !long.TryParse(range.Groups[1].Value, out var start)
            || !long.TryParse(range.Groups[2].Value, out var end) || !long.TryParse(range.Groups[3].Value, out var total))
            return BadRequestError("Missing or invalid Content-Range or X-Filename header.");
        if (end < start || end >= total)
            return BadRequestError("Invalid Content-Range header.");

        var userId = me.Id;
        var folderId = FoldersController.ParseFolder(Request.Headers["X-Folder"].ToString());
        if (folderId != null && !await db.Folders.AnyAsync(f => f.Id == folderId && f.UserId == userId && f.Context == FolderContext.Files, ct))
            return NotFoundError("Folder not found.");
        int? courseId = int.TryParse(Request.Headers["X-Course"].ToString(), out var c) ? c : null;
        if (courseId != null && !await CoursesController.Owns(db, userId, courseId.Value, ct))
            return NotFoundError("Course not found.");
        if (folderId != null && courseId != null && !await db.Folders.AnyAsync(f => f.Id == folderId && f.CourseId == courseId, ct))
            return NotFoundError("Folder not found in this course.");

        if (total > storage.MaxFileBytes)
            return BadRequestError($"Files can be up to {Gigabytes(storage.MaxFileBytes)}.");
        // The whole file when it starts, then what's really there as it grows.
        if (await NoRoomAsync(userId, start == 0 ? total : end - start + 1, ct) is { } noRoom)
            return BadRequestError(noRoom);

        // The chunks gather aside, so the file it replaces (if any) stays until this one is whole.
        var name = FileStorage.SafeName(fileName);
        var part = storage.PartPath(userId, $"{courseId}/{folderId}/{total}/{name}");
        if (start > 0 && (!System.IO.File.Exists(part) || new FileInfo(part).Length != start))
            return ConflictError("Chunks arrived out of order. Please upload the file again.");
        FileStream stream;
        try
        {
            stream = new FileStream(part, start == 0 ? FileMode.Create : FileMode.Open, FileAccess.Write, FileShare.None);
        }
        catch (IOException)
        {
            return ConflictError("This file is being uploaded already.");
        }
        await using (stream)
        {
            stream.Position = start;
            // Its declared size and no more. (An empty file comes as an empty chunk of "0-0/1".)
            var expected = end - start + 1;
            var received = await CopyUpToAsync(Request.Body, stream, expected, ct);
            if (received != expected && !(total == 1 && received == 0))
            {
                stream.SetLength(start);
                return BadRequestError("That chunk isn't the size it says. Please upload the file again.");
            }
        }

        if (end + 1 >= total)
            await AddFile(userId, part, name, folderId, courseId, ct);
        return Ok(new ChunkResponse(true, start, end, total, folderId));
    }

    /// <summary>Copies up to <paramref name="most"/> bytes; returns how many there were, more than that if there were more.</summary>
    static async Task<long> CopyUpToAsync(Stream from, Stream to, long most, CancellationToken ct)
    {
        var buffer = new byte[81920];
        long copied = 0;
        for (int read; (read = await from.ReadAsync(buffer, ct)) > 0;)
        {
            if ((copied += read) > most)
                return copied;
            await to.WriteAsync(buffer.AsMemory(0, read), ct);
        }
        return copied;
    }

    /// <summary>Why this account can't store <paramref name="more"/> bytes, or null when it can.</summary>
    async Task<string?> NoRoomAsync(string userId, long more, CancellationToken ct)
    {
        var files = db.Files.Where(f => f.UserId == userId);
        if (await files.CountAsync(ct) >= MaxFiles)
            return $"You can have up to {MaxFiles:N0} files. Delete some first.";
        var used = await files.SumAsync(f => f.Size, ct) + storage.PartBytes(userId);
        return used + more > storage.MaxUserBytes
            ? $"That doesn't fit: an account has room for {Gigabytes(storage.MaxUserBytes)} of files. Delete some first."
            : null;
    }

    static string Gigabytes(long bytes) => $"{bytes / (1024d * 1024 * 1024):0.#} GB";

    async Task DownloadYouTube(YouTubeDownloader youTube, string url, int? folderId, int? courseId, CancellationToken ct)
    {
        HttpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        Response.ContentType = "text/event-stream; charset=utf-8";
        Response.Headers.CacheControl = "no-cache, no-transform";
        // Keeps nginx (the reverse proxy) from holding the events back.
        Response.Headers["X-Accel-Buffering"] = "no";

        async Task Send(object message)
        {
            await Response.WriteAsync($"data: {JsonSerializer.Serialize(message, json.Value.JsonSerializerOptions)}\n\n", ct);
            await Response.Body.FlushAsync(ct);
        }

        var userId = me.Id;
        var folder = storage.NewPartFolder(userId);
        try
        {
            if (folderId != null && !await db.Folders.AnyAsync(f => f.Id == folderId && f.UserId == userId && f.Context == FolderContext.Files, ct))
                throw new InvalidOperationException("Folder not found.");
            var path = await youTube.DownloadAsync(userId, url, folder, percent => Send(new { percent = Math.Round(percent, 1) }), ct);
            await Send(new { status = "merging" });
            if (await NoRoomAsync(userId, 0, ct) is { } full)
                throw new InvalidOperationException(full);
            await AddFile(userId, path, FileStorage.SafeName(Path.GetFileName(path)), folderId, courseId, ct);
            await Send(new { percent = 100, status = "complete" });
        }
        catch (InvalidOperationException e)
        {
            await Send(new { status = "error", error = e.Message });
        }
        finally
        {
            // What a download that failed or was stopped left behind.
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Given up with the other unfinished ones later.
            }
        }
    }

    /// <summary>Lists a finished upload or download, taking it out of the unfinished ones.</summary>
    async Task AddFile(string userId, string part, string name, int? folderId, int? courseId, CancellationToken ct)
    {
        // Uploading a file with the same name to the same place again replaces it; elsewhere, it's another file.
        var existing = await db.Files.FirstOrDefaultAsync(f => f.UserId == userId && f.Name == name && f.FolderId == folderId && f.CourseId == courseId, ct);
        var path = storage.Keep(userId, part, name);
        var replaced = existing?.Path;
        try
        {
            var file = existing ?? db.Files.Add(new StoredFile { UserId = userId }).Entity;
            file.Path = path;
            file.Name = name;
            file.FolderId = folderId;
            file.CourseId = courseId;
            file.Size = new FileInfo(path).Length;
            file.MimeType = FileStorage.MimeTypeOf(name);
            file.UploadedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            storage.Delete(path);
            throw;
        }
        if (replaced != null)
            storage.Delete(replaced);
        // A file landing in a course folder regenerates that folder's study set.
        await studySets.FoldersChangedAsync([folderId], ct);
    }

    [GeneratedRegex(@"^bytes (\d+)-(\d+)/(\d+)$")]
    private static partial Regex ContentRangePattern();
}

/// <summary>
/// The action reads the request body itself: keeps MVC from reading it first as a form (a chunk sent with a form
/// Content-Type would otherwise be consumed, or refused as too many form values).
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public class RawBodyAttribute : Attribute, Microsoft.AspNetCore.Mvc.Filters.IResourceFilter
{
    public void OnResourceExecuting(Microsoft.AspNetCore.Mvc.Filters.ResourceExecutingContext context)
    {
        var factories = context.ValueProviderFactories;
        factories.RemoveType<FormValueProviderFactory>();
        factories.RemoveType<FormFileValueProviderFactory>();
        factories.RemoveType<JQueryFormValueProviderFactory>();
    }

    public void OnResourceExecuted(Microsoft.AspNetCore.Mvc.Filters.ResourceExecutedContext context)
    {
    }
}
