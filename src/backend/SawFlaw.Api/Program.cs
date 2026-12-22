using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.OpenApi;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using SawFlaw.Api.Security;
using SawFlaw.Application;
using SawFlaw.Infrastructure;
using SawFlaw.Infrastructure.Media;

var builder = WebApplication.CreateBuilder(args);
var connectionString = builder.Configuration.GetConnectionString("SawFlaw")
    ?? throw new InvalidOperationException("ConnectionStrings:SawFlaw is required.");
var dataSource = NpgsqlDataSource.Create(connectionString);

if (args.Contains("--migrate", StringComparer.Ordinal))
{
    await new DatabaseMigrator(dataSource).ApplyAsync();
    await dataSource.DisposeAsync();
    return;
}

var signingKey = builder.Configuration["Authentication:SigningKey"];
if (string.IsNullOrWhiteSpace(signingKey) || Encoding.UTF8.GetByteCount(signingKey) < 32)
    throw new InvalidOperationException("Authentication:SigningKey must be configured with at least 32 UTF-8 bytes.");

var issuer = builder.Configuration["Authentication:Issuer"] ?? "sawflaw-api";
var audience = builder.Configuration["Authentication:Audience"] ?? "sawflaw-clients";
var tokenLifetimeMinutes = int.TryParse(builder.Configuration["Authentication:TokenLifetimeMinutes"], out var configuredLifetime)
    ? Math.Clamp(configuredLifetime, 5, 120)
    : 30;
var signingSecurityKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey));

var dpKeyDirectory = builder.Configuration["DataProtection:KeyDirectory"];
if (!string.IsNullOrWhiteSpace(dpKeyDirectory))
{
    Directory.CreateDirectory(dpKeyDirectory);
    builder.Services.AddDataProtection()
        .PersistKeysToFileSystem(new DirectoryInfo(dpKeyDirectory));
}

// Configurable local/dev media validation guardrails. Not approved MVP SLA or final product limits.
var mediaValidationOptions = new MediaValidationOptions(
    MaxUploadBytes: ReadLongConfig(builder.Configuration, "Media:MaxUploadBytes", 5_242_880),
    MinWidth: ReadIntConfig(builder.Configuration, "Media:MinWidth", 32),
    MinHeight: ReadIntConfig(builder.Configuration, "Media:MinHeight", 32),
    MaxWidth: ReadIntConfig(builder.Configuration, "Media:MaxWidth", 8192),
    MaxHeight: ReadIntConfig(builder.Configuration, "Media:MaxHeight", 8192),
    MaxPixels: ReadLongConfig(builder.Configuration, "Media:MaxPixels", 33_554_432));

int? configuredJobMaxAttempts = int.TryParse(builder.Configuration["Worker:MaxAttempts"], out var parsedMaxAttempts) && parsedMaxAttempts > 0
    ? parsedMaxAttempts
    : null;

var mediaRootPath = builder.Configuration["Media:RootPath"];
IPrivateMediaStorage? mediaStorage = string.IsNullOrWhiteSpace(mediaRootPath)
    ? null
    : new PrivateVolumeMediaStorage(mediaRootPath);

builder.Services.Configure<FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = mediaValidationOptions.MaxUploadBytes + 262_144;
});

builder.Services.AddSingleton(dataSource);
builder.Services.AddSingleton<ISawFlawStore, PostgresSawFlawStore>();
builder.Services.AddSingleton(mediaValidationOptions);
builder.Services.AddSingleton<IMediaValidator, ImageSignatureValidator>();
builder.Services.AddSingleton(new PrivateMediaStorageHolder(mediaStorage));
builder.Services.AddSingleton(new PasswordHashService());
builder.Services.AddSingleton(new AccessTokenIssuer(signingSecurityKey, issuer, audience, TimeSpan.FromMinutes(tokenLifetimeMinutes)));
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = issuer,
            ValidateAudience = true,
            ValidAudience = audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = signingSecurityKey,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            NameClaimType = "sub",
            RoleClaimType = "role"
        };
    });
builder.Services.AddAuthorization(options => options.AddPolicy("admin", policy => policy.RequireRole("admin")));
builder.Services.AddHealthChecks();
builder.Services.AddOpenApi(options =>
{
    options.AddDocumentTransformer((document, _, _) =>
    {
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes["Bearer"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            Description = "Use a short-lived access token from POST /api/auth/login."
        };
        return Task.CompletedTask;
    });
    options.AddOperationTransformer((operation, context, _) =>
    {
        var metadata = context.Description.ActionDescriptor.EndpointMetadata;
        if (metadata.OfType<Microsoft.AspNetCore.Authorization.IAllowAnonymous>().Any()
            || !metadata.OfType<Microsoft.AspNetCore.Authorization.IAuthorizeData>().Any())
            return Task.CompletedTask;

        operation.Security ??= [];
        operation.Security.Add(new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference("Bearer", context.Document)] = []
        });
        return Task.CompletedTask;
    });
});

var app = builder.Build();
app.MapHealthChecks("/healthz").AllowAnonymous();
app.MapOpenApi().AllowAnonymous();
app.UseAuthentication();
app.UseAuthorization();

var api = app.MapGroup("/api");

api.MapPost("/auth/register", async (RegisterRequest request, ISawFlawStore store, PasswordHashService hasher, CancellationToken ct) =>
{
    var email = request.Email?.Trim() ?? string.Empty;
    if (!new EmailAddressAttribute().IsValid(email) || email.Length > 320)
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["email"] = ["A valid email address is required."] });
    if (string.IsNullOrEmpty(request.Password) || request.Password.Length < 12 || request.Password.Length > 1024)
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["password"] = ["Password must contain 12 to 1024 characters."] });

    var result = await store.RegisterAsync(new NewUser(email, hasher.Hash(request.Password)), ct);
    return result == RegistrationResult.Created
        ? Results.Created("/api/auth/register", new { email })
        : Results.Conflict(new { error = "An account with this email already exists." });
})
    .AllowAnonymous()
    .WithTags("Authentication")
    .WithSummary("Register a user account. Public registration always receives the user role.");

api.MapPost("/auth/login", async (LoginRequest request, ISawFlawStore store, PasswordHashService hasher, AccessTokenIssuer tokens, CancellationToken ct) =>
{
    var email = request.Email?.Trim() ?? string.Empty;
    var credential = await store.FindCredentialAsync(email, ct);
    if (credential is null || !credential.IsActive || !hasher.Verify(request.Password ?? string.Empty, credential.PasswordHash))
        return Results.Unauthorized();

    var (token, expiresAt) = tokens.Issue(credential.Id, credential.Email, credential.Roles);
    return Results.Ok(new LoginResponse(token, "Bearer", expiresAt));
})
    .AllowAnonymous()
    .WithTags("Authentication")
    .WithSummary("Exchange email and password for a short-lived bearer access token.");

api.MapGet("/reports/map", async (ISawFlawStore store, CancellationToken ct) =>
    Results.Ok(await store.GetPublicReportsAsync(ct)))
    .AllowAnonymous()
    .WithTags("Public reports")
    .WithSummary("List only current public reports for active road issues.");

api.MapGet("/reports/{reportId:guid}", async (Guid reportId, ISawFlawStore store, CancellationToken ct) =>
{
    var report = await store.GetPublicReportAsync(reportId, ct);
    return report is null ? Results.NotFound() : Results.Ok(report);
})
    .AllowAnonymous()
    .WithTags("Public reports")
    .WithSummary("Get one current public report; private media and owner fields are never returned.");

api.MapPost("/submissions", async (
    HttpRequest httpRequest,
    ClaimsPrincipal principal,
    ISawFlawStore store,
    IMediaValidator validator,
    MediaValidationOptions options,
    PrivateMediaStorageHolder storageHolder,
    CancellationToken ct) =>
{
    var storage = storageHolder.Storage;
    if (storage is null)
        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

    if (!httpRequest.Headers.TryGetValue("Idempotency-Key", out var idempotencyValues)
        || string.IsNullOrWhiteSpace(idempotencyValues.ToString())
        || idempotencyValues.ToString().Trim().Length > 200)
    {
        return Results.BadRequest(new { errorCode = "missing_idempotency_key", error = "Idempotency-Key header is required (1-200 chars)." });
    }

    var idempotencyKey = idempotencyValues.ToString().Trim();
    var userId = GetUserId(principal);
    if (userId is null) return Results.Unauthorized();

    if (!httpRequest.HasFormContentType)
        return Results.BadRequest(new { errorCode = "invalid_content_type", error = "multipart/form-data is required." });

    IFormCollection form;
    try
    {
        form = await httpRequest.ReadFormAsync(ct);
    }
    catch (InvalidDataException)
    {
        return Results.BadRequest(new { errorCode = "invalid_multipart", error = "Multipart upload payload is malformed or exceeds configured body bound." });
    }

    var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
    if (file is null)
        return Results.BadRequest(new { errorCode = "missing_file", error = "An image file part is required." });

    if (!TryParseOptionalMetadata(form, out var captureSource, out var latitude, out var longitude,
            out var accuracyMeters, out var capturedAt, out var measuredAt, out var metadataError))
    {
        return Results.BadRequest(new { errorCode = "invalid_metadata", error = metadataError });
    }

    byte[] payloadBytes;
    await using (var uploadStream = file.OpenReadStream())
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16384];
        long totalRead = 0;
        var cap = options.MaxUploadBytes + 1;
        while (true)
        {
            var read = await uploadStream.ReadAsync(chunk, ct);
            if (read == 0) break;
            totalRead += read;
            if (totalRead > cap)
                return Results.BadRequest(new { errorCode = "file_too_large", error = $"Uploaded media exceeds configured byte bound ({options.MaxUploadBytes} bytes)." });
            buffer.Write(chunk, 0, read);
        }

        payloadBytes = buffer.ToArray();
    }

    var validation = validator.Validate(file.ContentType, payloadBytes, options);
    if (!validation.IsValid || validation.Metadata is null)
    {
        return Results.BadRequest(new { errorCode = validation.ErrorCode, error = validation.ErrorMessage });
    }

    var requestHash = ComputeRequestHash(validation.Metadata, captureSource, latitude, longitude, accuracyMeters, capturedAt, measuredAt);

    // Fast path for idempotent replay or conflict before writing to disk.
    var existing = await store.FindSubmissionByIdempotencyKeyAsync(userId.Value, idempotencyKey, ct);
    if (existing is not null)
    {
        if (string.Equals(existing.RequestHash, requestHash, StringComparison.Ordinal))
        {
            return Results.Ok(new
            {
                id = existing.SubmissionId,
                submissionId = existing.SubmissionId,
                mediaAssetId = existing.MediaAssetId,
                jobId = existing.JobId,
                mediaVersion = existing.MediaVersion,
                processingStatus = existing.ProcessingStatus,
                publicationStatus = existing.PublicationStatus,
                matchStatus = existing.MatchStatus,
                replayed = true
            });
        }

        return Results.Conflict(new { errorCode = "idempotency_conflict", error = "Idempotency-Key was already used with different upload content." });
    }

    var submissionId = Guid.NewGuid();
    var mediaAssetId = Guid.NewGuid();
    var storageKey = await storage.StageAndCommitAsync(submissionId, 1, mediaAssetId, validation.Metadata.FileExtension, payloadBytes, ct);

    SubmissionUploadResult writeResult;
    try
    {
        writeResult = await store.CreateSubmissionAsync(
            new NewSubmissionUpload(
                submissionId,
                mediaAssetId,
                userId.Value,
                idempotencyKey,
                requestHash,
                captureSource,
                latitude,
                longitude,
                accuracyMeters,
                capturedAt,
                measuredAt,
                storageKey,
                validation.Metadata,
                configuredJobMaxAttempts),
            ct);
    }
    catch
    {
        await storage.TryDeleteUncommittedAsync(storageKey, CancellationToken.None);
        throw;
    }

    if (writeResult.Kind != SubmissionUploadResultKind.Created)
    {
        // A concurrent duplicate won the unique constraint; clean up our uncommitted copy.
        await storage.TryDeleteUncommittedAsync(storageKey, ct);
    }

    return writeResult.Kind switch
    {
        SubmissionUploadResultKind.Created => Results.Accepted(
            $"/api/submissions/{writeResult.SubmissionId}",
            new
            {
                id = writeResult.SubmissionId,
                submissionId = writeResult.SubmissionId,
                mediaAssetId = writeResult.MediaAssetId,
                jobId = writeResult.JobId,
                mediaVersion = writeResult.MediaVersion,
                processingStatus = writeResult.ProcessingStatus,
                publicationStatus = writeResult.PublicationStatus,
                matchStatus = writeResult.MatchStatus,
                replayed = false
            }),
        SubmissionUploadResultKind.Existing => Results.Ok(new
        {
            id = writeResult.SubmissionId,
            submissionId = writeResult.SubmissionId,
            mediaAssetId = writeResult.MediaAssetId,
            jobId = writeResult.JobId,
            mediaVersion = writeResult.MediaVersion,
            processingStatus = writeResult.ProcessingStatus,
            publicationStatus = writeResult.PublicationStatus,
            matchStatus = writeResult.MatchStatus,
            replayed = true
        }),
        _ => Results.Conflict(new { errorCode = "idempotency_conflict", error = "Idempotency-Key was already used with different upload content." })
    };
})
    .RequireAuthorization()
    .DisableAntiforgery()
    .WithTags("Submissions")
    .WithSummary("Accept an authenticated media upload durably into private storage and enqueue analysis without waiting for AI.");

api.MapGet("/submissions/me", async (ClaimsPrincipal principal, ISawFlawStore store, CancellationToken ct) =>
{
    var userId = GetUserId(principal);
    if (userId is null) return Results.Unauthorized();
    return Results.Ok(await store.GetSubmissionsForOwnerAsync(userId.Value, ct));
})
    .RequireAuthorization()
    .WithTags("Submissions")
    .WithSummary("List submissions owned by the authenticated user.");

api.MapGet("/submissions/{submissionId:guid}", async (Guid submissionId, ClaimsPrincipal principal, ISawFlawStore store, CancellationToken ct) =>
{
    var submission = await store.GetSubmissionAsync(submissionId, ct);
    if (submission is null) return Results.NotFound();
    var userId = GetUserId(principal);
    if (userId is null) return Results.Unauthorized();
    if (submission.OwnerUserId != userId.Value && !principal.IsInRole("admin")) return Results.NotFound();
    return Results.Ok(submission);
})
    .RequireAuthorization()
    .WithTags("Submissions")
    .WithSummary("Get a submission for its owner or an administrator.");

api.MapGet("/submissions/{submissionId:guid}/media/{version:int}", async (
    Guid submissionId,
    int version,
    ClaimsPrincipal principal,
    HttpResponse httpResponse,
    ISawFlawStore store,
    PrivateMediaStorageHolder storageHolder,
    CancellationToken ct) =>
{
    var storage = storageHolder.Storage;
    if (storage is null) return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    if (version <= 0) return Results.NotFound();

    var userId = GetUserId(principal);
    if (userId is null) return Results.Unauthorized();

    var asset = await store.GetPrivateMediaAssetAsync(submissionId, version, ct);
    if (asset is null) return Results.NotFound();
    if (asset.OwnerUserId != userId.Value && !principal.IsInRole("admin")) return Results.NotFound();

    Stream? stream;
    try
    {
        stream = await storage.OpenReadVerifiedAsync(asset.StorageKey, asset.Sha256, ct);
    }
    catch (InvalidDataException)
    {
        return Results.StatusCode(StatusCodes.Status500InternalServerError);
    }

    if (stream is null) return Results.NotFound();
    httpResponse.Headers.CacheControl = "private, no-store";
    httpResponse.Headers["X-Content-Type-Options"] = "nosniff";
    return Results.File(stream, asset.ContentType, enableRangeProcessing: false);
})
    .RequireAuthorization()
    .WithTags("Submissions")
    .WithSummary("Stream private original submission media exclusively for its owner or an administrator.");

api.MapPost("/road-issues/{roadIssueId:guid}/observations", async (
    Guid roadIssueId, ObservationRequest request, HttpRequest httpRequest, ClaimsPrincipal principal,
    ISawFlawStore store, CancellationToken ct) =>
{
    if (!httpRequest.Headers.TryGetValue("Idempotency-Key", out var idempotencyValues)
        || string.IsNullOrWhiteSpace(idempotencyValues.ToString()))
        return Results.BadRequest(new { error = "Idempotency-Key header is required." });
    if (!double.IsFinite(request.Latitude) || request.Latitude is < -90 or > 90
        || !double.IsFinite(request.Longitude) || request.Longitude is < -180 or > 180
        || !double.IsFinite(request.AccuracyMeters) || request.AccuracyMeters < 0)
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["location"] = ["Latitude, longitude, and accuracy must be valid finite coordinates."] });

    var userId = GetUserId(principal);
    if (userId is null) return Results.Unauthorized();
    var result = await store.CreateObservationAsync(new NewObservation(roadIssueId, userId.Value,
        idempotencyValues.ToString(), request.Latitude, request.Longitude, request.MeasuredAt, request.AccuracyMeters), ct);
    return result.Kind switch
    {
        ObservationWriteResultKind.Created => Results.Created($"/api/observations/{result.ObservationId}", new { id = result.ObservationId }),
        ObservationWriteResultKind.Existing => Results.Ok(new { id = result.ObservationId, replayed = true }),
        ObservationWriteResultKind.Conflict => Results.Conflict(new { error = "This user or idempotency key already has a different observation." }),
        _ => Results.NotFound()
    };
})
    .RequireAuthorization()
    .WithTags("Observations")
    .WithSummary("Create one member observation with database-enforced user/issue idempotency.");

api.MapGet("/admin/users", async (ISawFlawStore store, CancellationToken ct) => Results.Ok(await store.GetUsersForAdminAsync(ct)))
    .RequireAuthorization("admin")
    .WithTags("Admin")
    .WithSummary("List account and role summaries for administrators.");

app.Run();

static Guid? GetUserId(ClaimsPrincipal principal) =>
    Guid.TryParse(principal.FindFirstValue("sub"), out var userId) ? userId : null;

static long ReadLongConfig(IConfiguration configuration, string key, long fallback) =>
    long.TryParse(configuration[key], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value > 0
        ? value
        : fallback;

static int ReadIntConfig(IConfiguration configuration, string key, int fallback) =>
    int.TryParse(configuration[key], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value > 0
        ? value
        : fallback;

static bool TryParseOptionalMetadata(
    IFormCollection form,
    out string? captureSource,
    out double? latitude,
    out double? longitude,
    out double? accuracyMeters,
    out DateTimeOffset? capturedAt,
    out DateTimeOffset? measuredAt,
    out string? error)
{
    captureSource = null;
    latitude = null;
    longitude = null;
    accuracyMeters = null;
    capturedAt = null;
    measuredAt = null;
    error = null;

    var rawSource = form["captureSource"].ToString().Trim().ToLowerInvariant();
    if (!string.IsNullOrEmpty(rawSource))
    {
        if (rawSource is not ("camera" or "gallery"))
        {
            error = "captureSource must be 'camera' or 'gallery'.";
            return false;
        }
        captureSource = rawSource;
    }

    var rawLat = form["latitude"].ToString().Trim();
    var rawLon = form["longitude"].ToString().Trim();
    if (!string.IsNullOrEmpty(rawLat) || !string.IsNullOrEmpty(rawLon))
    {
        if (!double.TryParse(rawLat, NumberStyles.Float, CultureInfo.InvariantCulture, out var lat)
            || !double.TryParse(rawLon, NumberStyles.Float, CultureInfo.InvariantCulture, out var lon)
            || !double.IsFinite(lat) || lat is < -90 or > 90
            || !double.IsFinite(lon) || lon is < -180 or > 180)
        {
            error = "latitude and longitude must both be valid finite coordinates.";
            return false;
        }

        latitude = lat;
        longitude = lon;
    }

    var rawAcc = form["accuracyMeters"].ToString().Trim();
    if (!string.IsNullOrEmpty(rawAcc))
    {
        if (!double.TryParse(rawAcc, NumberStyles.Float, CultureInfo.InvariantCulture, out var acc)
            || !double.IsFinite(acc) || acc < 0)
        {
            error = "accuracyMeters must be a non-negative finite number.";
            return false;
        }
        accuracyMeters = acc;
    }

    var rawCaptured = form["capturedAt"].ToString().Trim();
    if (!string.IsNullOrEmpty(rawCaptured))
    {
        if (!DateTimeOffset.TryParse(rawCaptured, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
        {
            error = "capturedAt must be an ISO-8601 timestamp.";
            return false;
        }
        capturedAt = parsed.ToUniversalTime();
    }

    var rawMeasured = form["measuredAt"].ToString().Trim();
    if (!string.IsNullOrEmpty(rawMeasured))
    {
        if (!DateTimeOffset.TryParse(rawMeasured, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
        {
            error = "measuredAt must be an ISO-8601 timestamp.";
            return false;
        }
        measuredAt = parsed.ToUniversalTime();
    }

    return true;
}

static string ComputeRequestHash(
    ValidatedImageMetadata media,
    string? captureSource,
    double? latitude,
    double? longitude,
    double? accuracyMeters,
    DateTimeOffset? capturedAt,
    DateTimeOffset? measuredAt)
{
    var canonical = string.Join('|',
        media.Sha256,
        media.ContentType,
        captureSource ?? string.Empty,
        latitude?.ToString("R", CultureInfo.InvariantCulture) ?? string.Empty,
        longitude?.ToString("R", CultureInfo.InvariantCulture) ?? string.Empty,
        accuracyMeters?.ToString("R", CultureInfo.InvariantCulture) ?? string.Empty,
        capturedAt?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? string.Empty,
        measuredAt?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? string.Empty);
    return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
}

internal sealed record PrivateMediaStorageHolder(IPrivateMediaStorage? Storage);
public sealed record RegisterRequest(string? Email, string? Password);
public sealed record LoginRequest(string? Email, string? Password);
public sealed record LoginResponse(string AccessToken, string TokenType, DateTimeOffset ExpiresAt);
public sealed record ObservationRequest(double Latitude, double Longitude, DateTimeOffset MeasuredAt, double AccuracyMeters);
