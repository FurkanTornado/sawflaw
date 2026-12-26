using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.OpenApi;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using SawFlaw.Api.Security;
using SawFlaw.Application;
using SawFlaw.Domain.Matching;
using SawFlaw.Infrastructure;
using SawFlaw.Infrastructure.Matching;
using SawFlaw.Infrastructure.Media;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile(
    Path.Combine(AppContext.BaseDirectory, "location-policy.provisional.json"),
    optional: false,
    reloadOnChange: false);
builder.Configuration.AddEnvironmentVariables();
builder.Configuration.AddCommandLine(args);

var connectionString = builder.Configuration.GetConnectionString("SawFlaw")
    ?? throw new InvalidOperationException("ConnectionStrings:SawFlaw is required.");
var dataSource = NpgsqlDataSource.Create(connectionString);

if (args.Contains("--migrate", StringComparer.Ordinal))
{
    await new DatabaseMigrator(dataSource).ApplyAsync();
    await dataSource.DisposeAsync();
    return;
}

var locationPolicy = LocationPolicyReader.Read(key => builder.Configuration[key]);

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
    MaxUploadBytes: ReadLongConfig(builder.Configuration, "Media:MaxUploadBytes", 15_728_640),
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

builder.Services.AddSingleton(locationPolicy);
builder.Services.AddSingleton(dataSource);
builder.Services.AddSingleton<PostgresSawFlawStore>();
builder.Services.AddSingleton<ISawFlawStore>(sp => sp.GetRequiredService<PostgresSawFlawStore>());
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

api.MapGet("/media/crops/{mediaAssetId:guid}", async (
    Guid mediaAssetId,
    HttpResponse httpResponse,
    ISawFlawStore store,
    PrivateMediaStorageHolder storageHolder,
    CancellationToken ct) =>
{
    var storage = storageHolder.Storage;
    if (storage is null) return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

    var asset = await store.GetApprovedPublicCropAssetAsync(mediaAssetId, ct);
    if (asset is null) return Results.NotFound();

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
    httpResponse.Headers.CacheControl = "no-store";
    httpResponse.Headers["X-Content-Type-Options"] = "nosniff";
    return Results.File(stream, asset.ContentType, enableRangeProcessing: false);
})
    .AllowAnonymous()
    .WithTags("Public reports")
    .WithSummary("Stream an admin-approved, EXIF-stripped public crop asset. Unapproved crops and originals always return 404.");

api.MapGet("/road-issues/nearby", async (
    double? latitude,
    double? longitude,
    double? accuracyMeters,
    string? locationSource,
    string? measuredAt,
    ISawFlawStore store,
    CancellationToken ct) =>
{
    if (!latitude.HasValue || !longitude.HasValue
        || !double.IsFinite(latitude.Value) || latitude.Value is < -90 or > 90
        || !double.IsFinite(longitude.Value) || longitude.Value is < -180 or > 180)
    {
        return Results.BadRequest(new { errorCode = "invalid_coordinates", error = "Valid finite latitude and longitude query parameters are required." });
    }

    if (accuracyMeters.HasValue && (!double.IsFinite(accuracyMeters.Value) || accuracyMeters.Value < 0))
    {
        return Results.BadRequest(new { errorCode = "invalid_accuracy", error = "accuracyMeters must be non-negative and finite." });
    }

    if (!TryParseLocationSource(locationSource, LocationSource.Gps, out var parsedSource))
    {
        return Results.BadRequest(new { errorCode = "invalid_location_source", error = "locationSource must be 'gps', 'exif', or 'pin'." });
    }

    DateTimeOffset? parsedMeasuredAt = null;
    if (!string.IsNullOrWhiteSpace(measuredAt))
    {
        if (!DateTimeOffset.TryParse(measuredAt.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto))
        {
            return Results.BadRequest(new { errorCode = "invalid_measured_at", error = "measuredAt must be a valid ISO-8601 timestamp." });
        }
        parsedMeasuredAt = dto.ToUniversalTime();
    }

    var measurement = new LocationMeasurement(latitude.Value, longitude.Value, accuracyMeters, parsedMeasuredAt, parsedSource);
    var response = await store.GetNearbyRoadIssuesAsync(measurement, DateTimeOffset.UtcNow, ct);
    return Results.Ok(new
    {
        policyVersion = response.PolicyVersion,
        isProvisional = response.IsProvisional,
        radiusMeters = response.RadiusMeters,
        wasTruncated = response.WasTruncated,
        items = response.Items.Select(i => new
        {
            roadIssueId = i.RoadIssueId,
            reportId = i.ReportId,
            version = i.Version,
            status = i.Status,
            latitude = i.Latitude,
            longitude = i.Longitude,
            distanceMeters = i.DistanceMeters,
            safeMediaAssetId = i.SafeMediaAssetId,
            cropUrl = i.SafeMediaAssetId is { } cropId ? $"/api/media/crops/{cropId}" : null,
            observerCount = i.ObserverCount,
            canConfirmWithoutPhoto = i.CanConfirmWithoutPhoto
        })
    });
})
    .AllowAnonymous()
    .WithTags("Road issues")
    .WithSummary("List nearby active published road issues using the configured PostGIS location policy.");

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

    if (!TryReadIdempotencyKey(httpRequest, out var idempotencyKey))
    {
        return Results.BadRequest(new { errorCode = "missing_idempotency_key", error = "Idempotency-Key header is required (1-200 chars)." });
    }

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

    if (!TryParseOptionalMetadata(form, out var captureSource, out var locationSource, out var latitude, out var longitude,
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

    var requestHash = ComputeRequestHash(validation.Metadata, captureSource, locationSource, latitude, longitude, accuracyMeters, capturedAt, measuredAt);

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
                configuredJobMaxAttempts,
                locationSource),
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

    var asset = await store.GetPrivateMediaAssetAsync(submissionId, version, "original", ct);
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

api.MapGet("/submissions/{submissionId:guid}/media/{version:int}/crop", async (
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

    var asset = await store.GetPrivateMediaAssetAsync(submissionId, version, "public-crop", ct);
    if (asset is null) return Results.NotFound();
    var isAdmin = principal.IsInRole("admin");
    if (asset.OwnerUserId != userId.Value && !isAdmin) return Results.NotFound();
    if (asset.Visibility == "blocked" && !isAdmin) return Results.NotFound();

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
    .WithSummary("Stream the EXIF-stripped primary detection crop for its owner or an administrator before publication.");

api.MapGet("/submissions/{submissionId:guid}/matches", async (
    Guid submissionId,
    ClaimsPrincipal principal,
    ISawFlawStore store,
    CancellationToken ct) =>
{
    var userId = GetUserId(principal);
    if (userId is null) return Results.Unauthorized();

    var submission = await store.GetSubmissionAsync(submissionId, ct);
    if (submission is null) return Results.NotFound();
    if (submission.OwnerUserId != userId.Value && !principal.IsInRole("admin")) return Results.NotFound();

    var view = await store.GetSubmissionMatchesAsync(submissionId, ct);
    if (view is null) return Results.NotFound();

    return Results.Ok(new
    {
        submissionId = view.SubmissionId,
        processingStatus = view.ProcessingStatus,
        publicationStatus = view.PublicationStatus,
        matchStatus = view.MatchStatus,
        candidateListVersion = view.CandidateListVersion,
        requiresEmptyConfirmation = view.RequiresEmptyConfirmation,
        candidates = FormatCandidates(view.Candidates)
    });
})
    .RequireAuthorization()
    .WithTags("Matching")
    .WithSummary("List the current versioned match candidates (at most 3) for a submission.");

api.MapPost("/submissions/{submissionId:guid}/match-decision", async (
    Guid submissionId,
    MatchDecisionRequest request,
    HttpRequest httpRequest,
    ClaimsPrincipal principal,
    ISawFlawStore store,
    CancellationToken ct) =>
{
    if (!TryReadIdempotencyKey(httpRequest, out var idempotencyKey))
    {
        return Results.BadRequest(new { errorCode = "missing_idempotency_key", error = "Idempotency-Key header is required (1-200 chars)." });
    }

    var userId = GetUserId(principal);
    if (userId is null) return Results.Unauthorized();

    if (request.CandidateListVersion <= 0)
    {
        return Results.BadRequest(new { errorCode = "invalid_list_version", error = "candidateListVersion must be a positive integer." });
    }

    var decisionKind = request.DecisionKind?.Trim().ToLowerInvariant() ?? string.Empty;
    if (decisionKind == "selected" && request.SelectedRoadIssueId is null)
    {
        return Results.BadRequest(new { errorCode = "missing_selected_issue", error = "selectedRoadIssueId is required when decisionKind is 'selected'." });
    }

    if (decisionKind == "none" && request.SelectedRoadIssueId is not null)
    {
        return Results.BadRequest(new { errorCode = "unexpected_selected_issue", error = "selectedRoadIssueId must be null when decisionKind is 'none'." });
    }

    if (decisionKind is not ("selected" or "none"))
    {
        return Results.BadRequest(new { errorCode = "invalid_decision_kind", error = "decisionKind must be 'selected' or 'none'." });
    }

    var result = await store.SubmitMatchDecisionAsync(
        new SubmitMatchDecision(
            submissionId,
            userId.Value,
            idempotencyKey,
            request.CandidateListVersion,
            decisionKind,
            request.SelectedRoadIssueId),
        ct);

    return result.Kind switch
    {
        MatchDecisionResultKind.Applied => Results.Ok(new
        {
            submissionId = result.SubmissionId,
            candidateListVersion = result.CandidateListVersion,
            decisionKind = result.DecisionKind,
            selectedRoadIssueId = result.SelectedRoadIssueId,
            matchStatus = result.MatchStatus,
            publicationStatus = result.PublicationStatus,
            observationId = result.ObservationId,
            replayed = false
        }),
        MatchDecisionResultKind.Replayed => Results.Ok(new
        {
            submissionId = result.SubmissionId,
            candidateListVersion = result.CandidateListVersion,
            decisionKind = result.DecisionKind,
            selectedRoadIssueId = result.SelectedRoadIssueId,
            matchStatus = result.MatchStatus,
            publicationStatus = result.PublicationStatus,
            observationId = result.ObservationId,
            replayed = true
        }),
        MatchDecisionResultKind.StaleCandidateList => Results.Conflict(new
        {
            errorCode = result.ErrorCode ?? "stale_candidate_list",
            error = result.ErrorMessage,
            submissionId = result.SubmissionId,
            candidateListVersion = result.CandidateListVersion,
            matchStatus = result.MatchStatus,
            publicationStatus = result.PublicationStatus,
            requiresEmptyConfirmation = result.RequiresEmptyConfirmation,
            rescoreQueued = result.RescoreQueued,
            candidates = FormatCandidates(result.CurrentCandidates ?? [])
        }),
        MatchDecisionResultKind.InvalidCandidate => Results.BadRequest(new
        {
            errorCode = result.ErrorCode ?? "candidate_not_in_list",
            error = result.ErrorMessage
        }),
        MatchDecisionResultKind.NotAwaitingUser or MatchDecisionResultKind.Conflict => Results.Conflict(new
        {
            errorCode = result.ErrorCode ?? "match_decision_conflict",
            error = result.ErrorMessage
        }),
        _ => Results.NotFound()
    };
})
    .RequireAuthorization()
    .WithTags("Matching")
    .WithSummary("Submit an explicit owner match decision ('selected' or 'none') validated under ADR-006 freshness lock.");

var handleObservation = async (
    Guid roadIssueId,
    ObservationRequest request,
    HttpRequest httpRequest,
    ClaimsPrincipal principal,
    ISawFlawStore store,
    CancellationToken ct) =>
{
    if (!TryReadIdempotencyKey(httpRequest, out var idempotencyKey))
        return Results.BadRequest(new { errorCode = "missing_idempotency_key", error = "Idempotency-Key header is required." });
    if (!double.IsFinite(request.Latitude) || request.Latitude is < -90 or > 90
        || !double.IsFinite(request.Longitude) || request.Longitude is < -180 or > 180
        || !double.IsFinite(request.AccuracyMeters) || request.AccuracyMeters < 0)
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["location"] = ["Latitude, longitude, and accuracy must be valid finite coordinates."] });
    if (!TryParseLocationSource(request.LocationSource, LocationSource.Gps, out var source))
        return Results.BadRequest(new { errorCode = "invalid_location_source", error = "locationSource must be 'gps', 'exif', or 'pin'." });

    var userId = GetUserId(principal);
    if (userId is null) return Results.Unauthorized();
    var result = await store.CreateObservationAsync(new NewObservation(
        roadIssueId,
        userId.Value,
        idempotencyKey,
        request.Latitude,
        request.Longitude,
        request.MeasuredAt,
        request.AccuracyMeters,
        source), ct);

    return result.Kind switch
    {
        ObservationWriteResultKind.Created => Results.Created($"/api/observations/{result.ObservationId}", new
        {
            id = result.ObservationId,
            roadIssueId,
            distanceMeters = result.DistanceMeters,
            policyVersion = result.PolicyVersion
        }),
        ObservationWriteResultKind.Existing => Results.Ok(new
        {
            id = result.ObservationId,
            replayed = true,
            distanceMeters = result.DistanceMeters,
            policyVersion = result.PolicyVersion
        }),
        ObservationWriteResultKind.ProximityRejected => Results.UnprocessableEntity(new
        {
            errorCode = MapProximityErrorCode(result.ProximityFailure),
            reason = result.ProximityFailure?.ToString(),
            distanceMeters = result.DistanceMeters,
            policyVersion = result.PolicyVersion,
            error = DescribeProximityFailure(result.ProximityFailure)
        }),
        ObservationWriteResultKind.Conflict => Results.Conflict(new
        {
            errorCode = "idempotency_conflict",
            error = "This user or idempotency key already has a different observation."
        }),
        _ => Results.NotFound()
    };
};

api.MapPost("/road-issues/{roadIssueId:guid}/observations", handleObservation)
    .RequireAuthorization()
    .WithTags("Observations")
    .WithSummary("Create one member photo-less observation enforced by G06 GPS policy and user/issue idempotency.");

api.MapPost("/road-issues/{roadIssueId:guid}/confirmations", handleObservation)
    .RequireAuthorization()
    .WithTags("Observations")
    .WithSummary("Create one member photo-less confirmation enforced by G06 GPS policy and user/issue idempotency.");

api.MapPost("/admin/submissions/{submissionId:guid}/approve", async (
    Guid submissionId,
    HttpRequest httpRequest,
    ClaimsPrincipal principal,
    ISawFlawStore store,
    PrivateMediaStorageHolder storageHolder,
    CancellationToken ct) =>
{
    if (!TryReadIdempotencyKey(httpRequest, out var idempotencyKey))
    {
        return Results.BadRequest(new { errorCode = "missing_idempotency_key", error = "Idempotency-Key header is required (1-200 chars)." });
    }

    var adminUserId = GetUserId(principal);
    if (adminUserId is null) return Results.Unauthorized();

    string? reason = null;
    int? mediaVersion = null;
    if (httpRequest.ContentLength is > 0 || !string.IsNullOrWhiteSpace(httpRequest.ContentType))
    {
        try
        {
            var body = await JsonSerializer.DeserializeAsync<AdminApproveRequest>(
                httpRequest.Body,
                new JsonSerializerOptions(JsonSerializerDefaults.Web),
                ct);
            reason = string.IsNullOrWhiteSpace(body?.Reason) ? null : body.Reason.Trim();
            mediaVersion = body?.MediaVersion;
            if (reason is not null && reason.Length > 500)
                return Results.BadRequest(new { errorCode = "reason_too_long", error = "reason must be at most 500 characters." });
        }
        catch (JsonException)
        {
            return Results.BadRequest(new { errorCode = "invalid_json", error = "Approval body must be valid JSON." });
        }
    }

    // ADR-009: the approval covers only the photo version the admin actually looked at.
    if (mediaVersion is null or < 1)
        return Results.BadRequest(new { errorCode = "missing_media_version", error = "mediaVersion of the reviewed photo is required." });

    // Verify committed crop bytes exist on disk before entering the ADR-006 DB lock.
    if (storageHolder.Storage is { } storage)
    {
        var sub = await store.GetSubmissionAsync(submissionId, ct);
        if (sub is not null && sub.CurrentMediaVersion > 0)
        {
            var cropAsset = await store.GetPrivateMediaAssetAsync(submissionId, sub.CurrentMediaVersion, "public-crop", ct);
            if (cropAsset is not null)
            {
                bool fileOk;
                try
                {
                    fileOk = await storage.ExistsVerifiedAsync(cropAsset.StorageKey, cropAsset.Sha256, ct);
                }
                catch (InvalidDataException)
                {
                    fileOk = false;
                }

                if (!fileOk)
                {
                    return Results.UnprocessableEntity(new
                    {
                        errorCode = "missing_crop_file",
                        error = "The committed crop asset file is missing or failed integrity verification."
                    });
                }
            }
        }
    }

    var result = await store.ApproveSubmissionAsync(
        new AdminApproveSubmission(submissionId, adminUserId.Value, idempotencyKey, reason, mediaVersion.Value),
        ct);

    return result.Kind switch
    {
        AdminApprovalResultKind.Approved => Results.Ok(new
        {
            submissionId = result.SubmissionId,
            roadIssueId = result.RoadIssueId,
            reportId = result.ReportId,
            cropAssetId = result.CropAssetId,
            cropUrl = result.CropAssetId is { } cropId ? $"/api/media/crops/{cropId}" : null,
            publicationStatus = result.PublicationStatus,
            matchStatus = result.MatchStatus,
            replayed = false
        }),
        AdminApprovalResultKind.Replayed => Results.Ok(new
        {
            submissionId = result.SubmissionId,
            roadIssueId = result.RoadIssueId,
            reportId = result.ReportId,
            cropAssetId = result.CropAssetId,
            cropUrl = result.CropAssetId is { } cropId ? $"/api/media/crops/{cropId}" : null,
            publicationStatus = result.PublicationStatus,
            matchStatus = result.MatchStatus,
            replayed = true
        }),
        AdminApprovalResultKind.CandidatesChanged => Results.Conflict(new
        {
            errorCode = result.ErrorCode ?? "candidates_changed",
            error = result.ErrorMessage,
            submissionId = result.SubmissionId,
            publicationStatus = result.PublicationStatus,
            matchStatus = result.MatchStatus,
            candidateListVersion = result.CandidateListVersion,
            requiresEmptyConfirmation = result.RequiresEmptyConfirmation,
            rescoreQueued = result.RescoreQueued,
            candidates = FormatCandidates(result.CurrentCandidates ?? [])
        }),
        AdminApprovalResultKind.ValidationFailed => Results.UnprocessableEntity(new
        {
            errorCode = result.ErrorCode ?? "approval_validation_failed",
            error = result.ErrorMessage
        }),
        AdminApprovalResultKind.Conflict => Results.Conflict(new
        {
            errorCode = result.ErrorCode ?? "approval_conflict",
            error = result.ErrorMessage
        }),
        _ => Results.NotFound()
    };
})
    .RequireAuthorization("admin")
    .WithTags("Admin")
    .WithSummary("Approve and publish a submission's EXIF-free crop and road issue under ADR-006 lock and ADR-009 privacy gate.");

ReviewEndpoints.Map(api);

api.MapGet("/admin/users", async (ISawFlawStore store, CancellationToken ct) => Results.Ok(await store.GetUsersForAdminAsync(ct)))
    .RequireAuthorization("admin")
    .WithTags("Admin")
    .WithSummary("List account and role summaries for administrators.");

app.Run();

static Guid? GetUserId(ClaimsPrincipal principal) =>
    Guid.TryParse(principal.FindFirstValue("sub"), out var userId) ? userId : null;

static bool TryReadIdempotencyKey(HttpRequest httpRequest, out string key)
{
    key = string.Empty;
    if (!httpRequest.Headers.TryGetValue("Idempotency-Key", out var values))
        return false;
    var trimmed = values.ToString().Trim();
    if (string.IsNullOrWhiteSpace(trimmed) || trimmed.Length > 200)
        return false;
    key = trimmed;
    return true;
}

static bool TryParseLocationSource(string? raw, LocationSource defaultWhenEmpty, out LocationSource source)
{
    if (string.IsNullOrWhiteSpace(raw))
    {
        source = defaultWhenEmpty;
        return true;
    }

    switch (raw.Trim().ToLowerInvariant())
    {
        case "gps":
            source = LocationSource.Gps;
            return true;
        case "exif":
            source = LocationSource.Exif;
            return true;
        case "pin":
            source = LocationSource.Pin;
            return true;
        default:
            source = default;
            return false;
    }
}

static object[] FormatCandidates(IReadOnlyList<MatchCandidateView> candidates) =>
    candidates.Select(c => (object)new
    {
        position = c.Position,
        roadIssueId = c.RoadIssueId,
        roadIssueVersion = c.RoadIssueVersion,
        reportId = c.ReportId,
        latitude = c.Latitude,
        longitude = c.Longitude,
        distanceMeters = c.DistanceMeters,
        visualScore = c.VisualScore,
        scorePolicyVersion = c.ScorePolicyVersion,
        safeMediaAssetId = c.SafeMediaAssetId,
        cropUrl = c.SafeMediaAssetId is { } cropId ? $"/api/media/crops/{cropId}" : null,
        observerCount = c.ObserverCount
    }).ToArray();

static string MapProximityErrorCode(ProximityResult? failure) => failure switch
{
    ProximityResult.NotLiveGps => "proximity_not_live_gps",
    ProximityResult.InvalidMeasurement => "proximity_invalid_measurement",
    ProximityResult.MeasuredInFuture => "proximity_measured_in_future",
    ProximityResult.Stale => "proximity_stale",
    ProximityResult.TooInaccurate => "proximity_too_inaccurate",
    ProximityResult.TooFar => "proximity_too_far",
    _ => "proximity_rejected"
};

static string DescribeProximityFailure(ProximityResult? failure) => failure switch
{
    ProximityResult.NotLiveGps => "Photo-less confirmation requires a live GPS reading; map pins and photo EXIF cannot prove proximity.",
    ProximityResult.InvalidMeasurement => "GPS coordinates, accuracy, or measurement timestamp are invalid.",
    ProximityResult.MeasuredInFuture => "GPS measurement timestamp is too far in the future.",
    ProximityResult.Stale => "GPS measurement is too old; acquire a fresh GPS fix.",
    ProximityResult.TooInaccurate => "GPS accuracy exceeds the allowed threshold for photo-less confirmation.",
    ProximityResult.TooFar => "User GPS position is outside the allowed proximity radius for this road issue.",
    _ => "Location measurement did not pass proximity verification."
};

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
    out string? locationSource,
    out double? latitude,
    out double? longitude,
    out double? accuracyMeters,
    out DateTimeOffset? capturedAt,
    out DateTimeOffset? measuredAt,
    out string? error)
{
    captureSource = null;
    locationSource = null;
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

    var rawLocSource = form["locationSource"].ToString().Trim().ToLowerInvariant();
    if (!string.IsNullOrEmpty(rawLocSource))
    {
        if (rawLocSource is not ("gps" or "exif" or "pin"))
        {
            error = "locationSource must be 'gps', 'exif', or 'pin'.";
            return false;
        }
        locationSource = rawLocSource;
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
    string? locationSource,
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
        locationSource ?? string.Empty,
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
public sealed record ObservationRequest(double Latitude, double Longitude, DateTimeOffset MeasuredAt, double AccuracyMeters, string? LocationSource = null);
public sealed record MatchDecisionRequest(int CandidateListVersion, string? DecisionKind, Guid? SelectedRoadIssueId = null);
public sealed record AdminApproveRequest(string? Reason = null, int? MediaVersion = null);
