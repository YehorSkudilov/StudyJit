using System.Threading.Channels;
using Microsoft.AspNetCore.Diagnostics;
using StudyJit.Api.Data;

namespace StudyJit.Api.Bugs;

/// <summary>
/// Every exception a request didn't handle (the 500s, whose response says only "An error occurred while processing your
/// request.") filed as a bug report, with who was signed in, the request and the whole stack. The usual problem response
/// still goes back.
/// </summary>
public class ServerErrors(IServiceScopeFactory scopes, ILogger<ServerErrors> log) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext http, Exception exception, CancellationToken ct)
    {
        if (exception is OperationCanceledException && http.RequestAborted.IsCancellationRequested)
            return false; // The caller went away: not a bug.
        try
        {
            // Its own context: the request's may hold the very changes that failed to save.
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
            var inner = exception.GetBaseException();
            await scope.ServiceProvider.GetRequiredService<ErrorReports>().RecordAsync(db, BugSources.Server,
                inner.GetType().FullName ?? "", inner.Message, exception.ToString(), http.User.FindFirst("sub")?.Value,
                method: http.Request.Method, path: http.Request.Path + http.Request.QueryString, traceId: http.TraceIdentifier);
        }
        catch (Exception e)
        {
            log.LogWarning(e, "Couldn't keep a server error for the admin's bugs");
        }
        return false;
    }
}

/// <summary>
/// Errors the server logs with an exception (LogError / LogCritical: an email that couldn't be sent, a background job
/// that failed) filed as bug reports too, so nothing that goes wrong on the server is only in the Logs tab. Requests that
/// failed are filed by <see cref="ServerErrors"/>, so ASP.NET Core's and EF Core's own logs of those aren't filed twice.
/// Logging never waits for the database: entries are queued and filed by <see cref="LoggedErrorFiler"/>.
/// </summary>
public sealed class LoggedErrorBugs : ILoggerProvider
{
    internal static readonly Channel<(string Category, string Message, Exception Exception)> Queue =
        Channel.CreateBounded<(string, string, Exception)>(new BoundedChannelOptions(200) { FullMode = BoundedChannelFullMode.DropWrite });

    public ILogger CreateLogger(string categoryName) => Files(categoryName) ? new Logger(categoryName) : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    // The app's own code, AppSkeleton.Server's, and the host's (a background service that stopped). Not this filing itself.
    static bool Files(string category) =>
        !category.StartsWith("StudyJit.Api.Bugs", StringComparison.Ordinal)
        && (category.StartsWith("StudyJit", StringComparison.Ordinal) || category.StartsWith("AppSkeleton", StringComparison.Ordinal)
            || category.StartsWith("Microsoft.Extensions.Hosting", StringComparison.Ordinal));

    public void Dispose()
    {
    }

    sealed class Logger(string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel < LogLevel.Error || exception == null || exception is OperationCanceledException)
                return;
            Queue.Writer.TryWrite((category, formatter(state, exception), exception));
        }
    }
}

/// <summary>Files what <see cref="LoggedErrorBugs"/> queued, one by one.</summary>
public sealed class LoggedErrorFiler(IServiceScopeFactory scopes, ILogger<LoggedErrorFiler> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await foreach (var (category, message, exception) in LoggedErrorBugs.Queue.Reader.ReadAllAsync(ct))
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
                var inner = exception.GetBaseException();
                await scope.ServiceProvider.GetRequiredService<ErrorReports>().RecordAsync(db, BugSources.Server,
                    inner.GetType().FullName ?? "", $"{message}: {inner.Message}", exception.ToString(), null, method: "LOG", path: category);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogWarning(e, "Couldn't file a logged error under a bug report");
            }
        }
    }
}
