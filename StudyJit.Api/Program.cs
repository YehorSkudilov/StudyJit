using System.IO.Compression;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using AppSkeleton.Server.Accounts;
using AppSkeleton.Server.Admin;
using AppSkeleton.Server.Auth;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using StudyJit.Api;
using StudyJit.Api.Admin;
using StudyJit.Api.Ads;
using StudyJit.Api.Auth;
using StudyJit.Api.Bugs;
using StudyJit.Api.Data;
using StudyJit.Api.Files;
using StudyJit.Api.Quizzes;
using StudyJit.Api.Subscriptions;
using StudyJit.Api.Swagger;

// Settings from .env next to the project, the same file docker-compose uses (see .env.example). Must run before the
// builder reads environment variables.
DotEnv.Load(Path.Combine(Directory.GetCurrentDirectory(), ".env"));

var builder = WebApplication.CreateBuilder(args);

var jwt = builder.Configuration.GetSection("Jwt").Get<JwtOptions>() ?? new JwtOptions();
jwt.Validate();
builder.Services.AddSingleton(jwt);
builder.Services.AddSingleton(TimeProvider.System);

// Nothing legitimate is large except file chunks, whose endpoint raises its own limit.
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 1024 * 1024);

builder.Services.AddHttpContextAccessor();
builder.Services.AddMemoryCache();
builder.Services.AddScoped<ICurrentUser, HttpCurrentUser>();
builder.Services.AddDbContext<ApiDbContext>(o => o.UseNpgsql(
    builder.Configuration.GetConnectionString("Default") ?? throw new InvalidOperationException("ConnectionStrings:Default is not configured.")));

builder.Services.AddIdentityCore<AppUser>(o =>
    {
        o.User.RequireUniqueEmail = true;
        // The user name is the email, so allow every character an email can contain.
        o.User.AllowedUserNameCharacters = "";
        // Length over composition rules (NIST SP 800-63B); lockout and rate limits handle guessing.
        o.Password.RequiredLength = AuthPolicies.MinPasswordLength;
        o.Password.RequireDigit = false;
        o.Password.RequireLowercase = false;
        o.Password.RequireUppercase = false;
        o.Password.RequireNonAlphanumeric = false;
        o.Lockout.AllowedForNewUsers = true;
        o.Lockout.MaxFailedAccessAttempts = 5;
        o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        // Email verification and password reset codes are six digits to type from an email, not links. They're derived
        // from the security stamp, so nothing is stored and a used code stops working once the change is made.
        o.Tokens.EmailConfirmationTokenProvider = TokenOptions.DefaultEmailProvider;
        o.Tokens.PasswordResetTokenProvider = TokenOptions.DefaultEmailProvider;
    })
    .AddSignInManager()
    .AddEntityFrameworkStores<ApiDbContext>()
    .AddTokenProvider<EmailTokenProvider<AppUser>>(TokenOptions.DefaultEmailProvider);

// The codes go by email (Smtp__*); without it, nobody can verify an email, so nobody gets admin access (Development
// logs the codes instead).
builder.Services.AddSingleton(builder.Configuration.GetSection("Smtp").Get<SmtpOptions>() ?? new SmtpOptions());
builder.Services.AddSingleton<EmailSender>();
// Sign in with Google, Apple and Microsoft (AppSkeleton.Server.Auth, the same in every app's API), each off until
// configured (Google__ClientId, Apple__ClientIds, Microsoft__ClientId).
builder.Services.AddExternalSignIn(builder.Configuration);

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o =>
    {
        o.MapInboundClaims = false;
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = jwt.Issuer,
            ValidAudience = jwt.Audience,
            IssuerSigningKey = jwt.Key,
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            RequireExpirationTime = true,
            RequireSignedTokens = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            NameClaimType = "sub",
            RoleClaimType = AuthPolicies.RoleClaim,
        };
    });

// Every endpoint requires a signed-in user unless it opts out with [AllowAnonymous]. Every admin endpoint needs a
// permission its roles allow, with a verified email ("admin:<permission>" policies, see Admin/AdminRoles.cs).
builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())
    .AddPolicy(AuthPolicies.AdminAccess, AdminPolicyProvider.Build(null));
builder.Services.AddSingleton<AdminAccess>();
builder.Services.AddSingleton<IAuthorizationHandler, AdminPermissionHandler>();
builder.Services.AddSingleton<IAuthorizationPolicyProvider, AdminPolicyProvider>();
// The shared admin endpoints (AppSkeleton.Server): api/admin/logs, api/admin/stats/*, api/admin/deployments/*, checked
// with the same permissions. Deployments__GitHubToken and Deployments__Repository.
builder.AddAdminServer(o => o.RoutePrefix = "api", StudyJitReleaseTargets.All);

var authPerMinute = builder.Configuration.GetValue("RateLimiting:AuthPerMinute", 10);
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    // Open endpoints (the app's error reports): a few a second at most per address.
    o.AddPolicy(RateLimits.Public, ctx => RateLimitPartition.GetTokenBucketLimiter(
        RateLimits.AddressOf(ctx),
        _ => new TokenBucketRateLimiterOptions { TokenLimit = 20, TokensPerPeriod = 60, ReplenishmentPeriod = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    o.AddPolicy(RateLimits.Auth, ctx => RateLimitPartition.GetFixedWindowLimiter(
        RateLimits.AddressOf(ctx),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = authPerMinute, Window = TimeSpan.FromMinutes(1) }));
    // Renewing and ending sessions: a refresh token can't be guessed, and a whole school can be behind one address.
    o.AddPolicy(RateLimits.Session, ctx => RateLimitPartition.GetFixedWindowLimiter(
        RateLimits.AddressOf(ctx),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 300, Window = TimeSpan.FromMinutes(1) }));
    // Changes to the signed-in user's own account, and purchases: per user, not shared with everyone at their address.
    o.AddPolicy(RateLimits.Account, ctx => RateLimitPartition.GetFixedWindowLimiter(
        RateLimits.CallerOf(ctx),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 15, Window = TimeSpan.FromMinutes(1) }));
    // Files go up 5 MB at a time, each small one in a request of its own.
    o.AddPolicy(RateLimits.Upload, ctx => RateLimitPartition.GetTokenBucketLimiter(
        RateLimits.CallerOf(ctx),
        _ => new TokenBucketRateLimiterOptions { TokenLimit = 600, TokensPerPeriod = 300, ReplenishmentPeriod = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    // Each zip is a copy of the files on the server's disk until it's sent.
    o.AddPolicy(RateLimits.Zip, ctx => RateLimitPartition.GetConcurrencyLimiter(
        RateLimits.CallerOf(ctx), _ => new ConcurrencyLimiterOptions { PermitLimit = 1, QueueLimit = 1 }));
    // Each generation is a paid OpenAI call (a bulk regenerate counts once here; Attempts.TryGenerate counts every set).
    o.AddPolicy(RateLimits.Generate, ctx => RateLimitPartition.GetTokenBucketLimiter(
        RateLimits.CallerOf(ctx),
        _ => new TokenBucketRateLimiterOptions { TokenLimit = 30, TokensPerPeriod = 30, ReplenishmentPeriod = TimeSpan.FromHours(1) }));
    // The small AI helpers (reading a course list, sorting files) are cheap; they get their own, larger allowance.
    o.AddPolicy(RateLimits.Assist, ctx => RateLimitPartition.GetTokenBucketLimiter(
        RateLimits.CallerOf(ctx),
        _ => new TokenBucketRateLimiterOptions { TokenLimit = 60, TokensPerPeriod = 60, ReplenishmentPeriod = TimeSpan.FromHours(1) }));
    // Marking a written answer is a small AI call, made once per answer while studying.
    o.AddPolicy(RateLimits.Grade, ctx => RateLimitPartition.GetTokenBucketLimiter(
        RateLimits.CallerOf(ctx),
        _ => new TokenBucketRateLimiterOptions { TokenLimit = 150, TokensPerPeriod = 150, ReplenishmentPeriod = TimeSpan.FromHours(1) }));
});

builder.Services.AddScoped<TokenService>();
builder.Services.AddHostedService<ExpiredTokenCleaner>();
builder.Services.AddSingleton<Attempts>();
// Accounts nobody uses are deactivated until their owner is back (Auth/AccountActivity.cs).
builder.Services.AddSingleton<RecentlyUsedAccounts>();
builder.Services.AddSingleton(sp => new ReactivationTickets(System.Text.Encoding.UTF8.GetBytes(jwt.SigningKey), sp.GetRequiredService<TimeProvider>()));
builder.Services.AddScoped<AccountActivity>();
builder.Services.AddHostedService<InactiveAccountsJob>();
// Settings admins change while the server runs (web admin › Settings): sign-up, StudyJit Pro and the ads.
builder.Services.AddScoped<ServerSettings>();

// StudyJit Pro (Subscriptions/): off until an admin turns it on. Purchases are checked with Google Play (GooglePlay__*)
// and the App Store (AppStore__*); either unset, that store's purchases can't be checked and nothing else changes.
builder.Services.AddScoped<ProAccess>();
builder.Services.AddSingleton(builder.Configuration.GetSection("GooglePlay").Get<GooglePlayOptions>() ?? new GooglePlayOptions());
builder.Services.AddSingleton(builder.Configuration.GetSection("AppStore").Get<AppStoreOptions>() ?? new AppStoreOptions());
builder.Services.AddScoped<GooglePlayBilling>();
builder.Services.AddScoped<AppStoreBilling>();
builder.Services.AddHttpClient(AppStoreBilling.ClientName, c => c.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddHostedService<SubscriptionChecker>();

// Ads in the phone apps and the AI generations rewarded ads give (Ads/), checked with AdMob's signed callbacks.
builder.Services.AddScoped<AdRewards>();
builder.Services.AddHttpClient<AdMobVerifier>(c => c.Timeout = TimeSpan.FromSeconds(10));

// Bugs (the web admin's): every request that fails, every error the server logs, and the app's and the web admin's own
// crashes and errors (POST api/errors), one report per distinct error.
builder.Services.AddSingleton<ErrorReports>();
builder.Services.AddExceptionHandler<ServerErrors>();
builder.Services.AddSingleton<ILoggerProvider, LoggedErrorBugs>();
builder.Services.AddHostedService<LoggedErrorFiler>();

// Uploaded files on disk (see Files/).
builder.Services.AddSingleton(builder.Configuration.GetSection("Storage").Get<StorageOptions>() ?? new StorageOptions());
builder.Services.AddSingleton<FileStorage>();
builder.Services.AddSingleton<YouTubeDownloader>();

// Quiz generation with OpenAI, a few quizzes at a time (see Quizzes/).
var openAi = builder.Configuration.GetSection("OpenAI").Get<OpenAiOptions>() ?? new OpenAiOptions();
builder.Services.AddSingleton(openAi);
builder.Services.AddHttpClient<OpenAiQuizClient>(c => c.Timeout = TimeSpan.FromSeconds(openAi.TimeoutSeconds));
builder.Services.AddScoped<QuizGenerator>();
builder.Services.AddScoped<CourseAssistant>();
builder.Services.AddScoped<StudySetSync>();
builder.Services.AddSingleton<QuizGenerationQueue>();
builder.Services.AddSingleton<GenerationProgress>();
builder.Services.AddHostedService<QuizGenerationWorker>();

// The website (StudyJit.Web) and the admin site (StudyJit.AdminWeb) call the API from their own addresses: their
// origins, from Cors__AllowedOrigins (comma-separated). Bearer tokens, no cookies, so no credentials. Unset: no browser
// origin may call it.
var corsOrigins = (builder.Configuration["Cors:AllowedOrigins"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
    .Select(o => o.TrimEnd('/')).ToArray();
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins(corsOrigins).AllowAnyHeader().AllowAnyMethod()
    // How long until another emailed code: the sites count it down.
    .WithExposedHeaders("Retry-After")));
// Study sets are long, repetitive JSON: a fraction of the size compressed. Fast rather than small, as it's done on every
// answer. A proxy that compresses leaves these as they are.
builder.Services.AddResponseCompression(o => o.EnableForHttps = true);
builder.Services.Configure<BrotliCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
builder.Services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
builder.Services.AddProblemDetails();
builder.Services.AddControllers(o =>
    {
        // Otherwise every non-nullable string becomes [Required], which rejects legitimately empty values.
        o.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;
        o.MaxModelValidationErrors = 50;
        o.Filters.Add<AccountDeactivatedFilter>();
    })
    .AddJsonOptions(o =>
    {
        // The web app sends ids as strings ("12"), and "root" or "" for the top folder.
        o.JsonSerializerOptions.NumberHandling = JsonNumberHandling.AllowReadingFromString;
        o.JsonSerializerOptions.Converters.Add(new LenientNullableIntConverter());
    });
builder.Services.AddSwagger(builder.Configuration);

var app = builder.Build();

// Only trusts X-Forwarded-* from loopback, plus any networks in ReverseProxy:KnownNetworks (comma-separated
// CIDRs) - otherwise behind a proxy, client IPs (used for rate limiting) would all be the proxy's.
var forwarded = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto };
foreach (var network in (app.Configuration["ReverseProxy:KnownNetworks"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    forwarded.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
app.UseForwardedHeaders(forwarded);

// Single-instance deployments apply pending migrations at startup (docker-compose.yml turns this on).
if (app.Environment.IsDevelopment() || app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    using var scope = app.Services.CreateScope();
    scope.ServiceProvider.GetRequiredService<ApiDbContext>().Database.Migrate();
}

// The built-in admin roles, then the first SuperAdmin(s) from Admin__BootstrapEmails.
await app.Services.GetRequiredService<AdminAccess>().EnsureRolesAsync();
using (var scope = app.Services.CreateScope())
    await AdminBootstrapper.RunAsync(scope.ServiceProvider, app.Configuration);
// Days without use count from the first start with this, once and for all.
using (var scope = app.Services.CreateScope())
    await scope.ServiceProvider.GetRequiredService<AccountActivity>().StartClockAsync();

// A request's unhandled exception: filed under Bugs (ServerErrors), then the usual 500 problem response.
app.UseExceptionHandler();
// What browsers may do with a response opened as a page: nothing (files are only ever downloads). Swagger UI is one.
app.Use((context, next) =>
{
    context.Response.OnStarting(() =>
    {
        var headers = context.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers.XFrameOptions = "DENY";
        headers["Referrer-Policy"] = "no-referrer";
        if (!context.Request.Path.StartsWithSegments("/swagger"))
            headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'";
        return Task.CompletedTask;
    });
    return next(context);
});
// Times every request for the admin web's Stats screen.
app.UseAdminServer();
if (!app.Environment.IsDevelopment())
    app.UseHsts();

app.UseHttpsRedirection();
// Not where tokens and codes go back: what's sent and what's secret don't belong in one compressed answer. (YouTube
// progress, an event stream, isn't a type that's compressed.)
app.UseWhen(ctx => !ctx.Request.Path.StartsWithSegments("/api/auth") && !ctx.Request.Path.StartsWithSegments("/api/account")
    && !ctx.Request.Path.StartsWithSegments("/api/users") && !ctx.Request.Path.StartsWithSegments("/api/ads"), branch => branch.UseResponseCompression());
app.UseSwaggerWithAuth();
app.UseCors();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
// Notes that the account is used, and stops one that was deactivated meanwhile.
app.UseMiddleware<AccountUseMiddleware>();
app.MapControllers();
app.MapGet("/health", () => Results.Ok()).AllowAnonymous();

app.Run();

namespace StudyJit.Api
{
    public static class RateLimits
    {
        public const string Auth = "auth";
        public const string Session = "session";
        public const string Account = "account";
        public const string Upload = "upload";
        public const string Zip = "zip";
        public const string Public = "public";
        public const string Generate = "generate";
        public const string Assist = "assist";
        public const string Grade = "grade";

        /// <summary>The signed-in user, else the address.</summary>
        public static string CallerOf(HttpContext ctx) => ctx.User.FindFirst("sub")?.Value ?? AddressOf(ctx);

        /// <summary>
        /// Who's calling, by address. An IPv6 connection gets a whole /64 to itself (2^64 addresses), so that counts as one
        /// caller; else a new address for each request would never reach a limit.
        /// </summary>
        public static string AddressOf(HttpContext ctx) => AddressOf(ctx.Connection.RemoteIpAddress);

        internal static string AddressOf(System.Net.IPAddress? ip)
        {
            if (ip == null)
                return "unknown";
            if (ip.IsIPv4MappedToIPv6)
                ip = ip.MapToIPv4();
            if (ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6)
                return ip.ToString();
            var bytes = ip.GetAddressBytes();
            Array.Clear(bytes, 8, 8);
            return new System.Net.IPAddress(bytes) + "/64";
        }
    }

    /// <summary>Reads an int? from a number, a numeric string, or null; any other string ("root", "") reads as null.</summary>
    public class LenientNullableIntConverter : JsonConverter<int?>
    {
        public override int? Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options) =>
            reader.TokenType switch
            {
                System.Text.Json.JsonTokenType.Number => reader.GetInt32(),
                System.Text.Json.JsonTokenType.String => int.TryParse(reader.GetString(), out var value) ? value : null,
                System.Text.Json.JsonTokenType.Null => null,
                _ => throw new System.Text.Json.JsonException("Expected a number."),
            };

        public override void Write(System.Text.Json.Utf8JsonWriter writer, int? value, System.Text.Json.JsonSerializerOptions options)
        {
            if (value is { } v)
                writer.WriteNumberValue(v);
            else
                writer.WriteNullValue();
        }
    }
}
