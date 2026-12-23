using System.Security.Claims;
using SawFlaw.Application;
using SawFlaw.Infrastructure;

internal static class ReviewEndpoints
{
    private static Guid? User(ClaimsPrincipal p) => Guid.TryParse(p.FindFirstValue(ClaimTypes.NameIdentifier) ?? p.FindFirstValue("sub"),out var id) ? id : null;
    private static bool Key(HttpRequest request,out string key)
    {
        key=request.Headers["Idempotency-Key"].ToString().Trim();
        return key.Length is > 0 and <= 200;
    }
    private static IResult Response(ReviewWrite result) => Results.Json(result.Body,statusCode:result.Status);
    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/admin/review",async (PostgresSawFlawStore store,CancellationToken ct,string? filter,string? search,int? page,int? pageSize) =>
        {
            filter ??= "review";
            if (filter is not ("all" or "review" or "awaiting_or_manual" or "rephoto" or "published" or "rejected" or "resolved") ||
                page is < 1 or > 1000000 || pageSize is < 1 or > 100 || search?.Length>200)
                return Results.BadRequest(new { errorCode="invalid_query" });
            return Results.Ok(await store.ReviewListAsync(filter,search?.Trim() ?? "",page ?? 1,pageSize ?? 25,ct));
        }).RequireAuthorization("admin").WithTags("Admin");
        api.MapGet("/admin/submissions/{id:guid}",async (Guid id,PostgresSawFlawStore store,CancellationToken ct) =>
            await store.ReviewDetailAsync(id,ct) is { } detail ? Results.Ok(detail) : Results.NotFound())
            .RequireAuthorization("admin").WithTags("Admin");
        api.MapPatch("/admin/submissions/{id:guid}/decision",async (Guid id,ReviewDecision decision,HttpRequest req,ClaimsPrincipal p,PostgresSawFlawStore store,CancellationToken ct) =>
        {
            if(User(p) is not { } admin) return Results.Unauthorized();
            if(!Key(req,out var key)) return Results.BadRequest(new { errorCode="missing_idempotency_key" });
            return Response(await store.DecideAsync(id,admin,key,decision,ct));
        }).RequireAuthorization("admin").WithTags("Admin");
        api.MapPatch("/admin/road-issues/{id:guid}",async (Guid id,ResolveRequest body,HttpRequest req,ClaimsPrincipal p,PostgresSawFlawStore store,CancellationToken ct) =>
        {
            if(User(p) is not { } admin) return Results.Unauthorized();
            if(!Key(req,out var key)) return Results.BadRequest(new { errorCode="missing_idempotency_key" });
            return Response(await store.ResolveAsync(id,admin,key,body.Reason,ct));
        }).RequireAuthorization("admin").WithTags("Admin");
        api.MapGet("/notifications",async (ClaimsPrincipal p,PostgresSawFlawStore store,CancellationToken ct) =>
            User(p) is { } user ? Results.Ok(await store.NotificationsAsync(user,ct)) : Results.Unauthorized())
            .RequireAuthorization().WithTags("Notifications");
        api.MapPatch("/notifications/{id:guid}/read",async (Guid id,ClaimsPrincipal p,PostgresSawFlawStore store,CancellationToken ct) =>
        {
            if(User(p) is not { } user) return Results.Unauthorized();
            return await store.ReadNotificationAsync(id,user,ct) ? Results.Ok(new { id,read=true }) : Results.NotFound();
        }).RequireAuthorization().WithTags("Notifications");
        api.MapPost("/submissions/{id:guid}/media",async (Guid id,HttpRequest req,ClaimsPrincipal p,PostgresSawFlawStore store,
          IMediaValidator validator,MediaValidationOptions options,PrivateMediaStorageHolder holder,IConfiguration config,CancellationToken ct) =>
        {
            if(User(p) is not { } user) return Results.Unauthorized();
            if(!Key(req,out var key)) return Results.BadRequest(new { errorCode="missing_idempotency_key" });
            var version=await store.NextRephotoVersionAsync(id,user,ct);
            if(version is null) return Results.NotFound();
            if(holder.Storage is not { } storage) return Results.StatusCode(503);
            if(!req.HasFormContentType) return Results.BadRequest(new { errorCode="invalid_content_type" });
            IFormCollection form;
            try { form=await req.ReadFormAsync(ct); }
            catch(InvalidDataException) { return Results.BadRequest(new { errorCode="invalid_multipart" }); }
            var file=form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
            if(file is null || file.Length>options.MaxUploadBytes) return Results.BadRequest(new { errorCode="invalid_file" });
            using var buffer=new MemoryStream();
            await using(var stream=file.OpenReadStream()) await stream.CopyToAsync(buffer,ct);
            var bytes=buffer.ToArray();
            var validation=validator.Validate(file.ContentType,bytes,options);
            if(!validation.IsValid || validation.Metadata is not { } m) return Results.BadRequest(new { errorCode=validation.ErrorCode });
            var media=Guid.NewGuid();
            var storageKey=await storage.StageAndCommitAsync(id,version.Value,media,m.FileExtension,bytes,ct);
            try {
                int? attempts=int.TryParse(config["Worker:MaxAttempts"],out var n) && n>0 ? n : null;
                var result=await store.AddRephotoAsync(id,user,key,m.Sha256,version.Value,media,storageKey,m,attempts,ct);
                if(result.Status!=202) await storage.TryDeleteUncommittedAsync(storageKey,CancellationToken.None);
                return Response(result);
            } catch {
                await storage.TryDeleteUncommittedAsync(storageKey,CancellationToken.None);
                throw;
            }
        }).RequireAuthorization().DisableAntiforgery().WithTags("Submissions");
    }
}
internal sealed record ResolveRequest(string? Reason);
