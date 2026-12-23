using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using System.Text;
using SawFlaw.Application;
using SawFlaw.Domain.Matching;
using Npgsql;

namespace SawFlaw.Infrastructure;

public sealed record ReviewDecision(string? Type, string? Reason, Guid? TargetRoadIssueId = null,
    double? Latitude = null, double? Longitude = null, int? CandidateListVersion = null);
public sealed record ReviewWrite(int Status, JsonElement Body);

public sealed partial class PostgresSawFlawStore
{
    private static async Task RecordSourceAsync(NpgsqlConnection c, NpgsqlTransaction t, Guid observation, Guid submission, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("INSERT INTO observation_submission_sources VALUES (@o,@s) ON CONFLICT DO NOTHING", c,t);
        cmd.Parameters.AddWithValue("o", observation); cmd.Parameters.AddWithValue("s", submission);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static NpgsqlCommand ReviewCommand(string sql, NpgsqlConnection c, NpgsqlTransaction? t, params (string, object)[] args)
    {
        var cmd = new NpgsqlCommand(sql,c,t);
        foreach (var (name,value) in args) cmd.Parameters.AddWithValue(name,value);
        return cmd;
    }

    public async Task<JsonElement> ReviewListAsync(string filter, string search, int page, int size, CancellationToken ct)
    {
        await using var c = await dataSource.OpenConnectionAsync(ct);
        await using var cmd = ReviewCommand("""
            WITH filtered AS (
              SELECT s.id, s.processing_status, s.publication_status, s.match_status,
                s.current_media_version, s.rephoto_requested, s.linked_road_issue_id,
                s.created_at, s.updated_at, ST_Y(s.location::geometry) latitude, ST_X(s.location::geometry) longitude,
                COALESCE(r.status,'New') case_status, u.email owner_email
              FROM submissions s JOIN users u ON u.id=s.owner_user_id
              LEFT JOIN road_issues r ON r.id=s.linked_road_issue_id
              WHERE (@filter='all' OR (@filter='review' AND s.publication_status='Review')
                OR (@filter='awaiting_or_manual' AND s.match_status IN ('AwaitingUser','ManualReview'))
                OR (@filter='rephoto' AND s.rephoto_requested)
                OR (@filter='published' AND s.publication_status='Published' AND r.status IN ('New','Investigating'))
                OR (@filter='rejected' AND s.publication_status='Rejected')
                OR (@filter='resolved' AND r.status='Resolved'))
                AND (@search='' OR s.id::text ILIKE '%'||@search||'%' OR u.email ILIKE '%'||@search||'%' )
            ), sliced AS (SELECT * FROM filtered ORDER BY created_at DESC,id LIMIT @size OFFSET @offset)
            SELECT jsonb_build_object('total',(SELECT count(*) FROM filtered),'page',@page,'pageSize',@size,
              'items',COALESCE((SELECT jsonb_agg(jsonb_build_object('id',id,'processingStatus',processing_status,
                'publicationStatus',publication_status,'matchStatus',match_status,'activeMediaVersion',current_media_version,
                'rephotoRequested',rephoto_requested,'linkedRoadIssueId',linked_road_issue_id,
                'createdAt',created_at,'updatedAt',updated_at,'latitude',latitude,'longitude',longitude,'caseStatus',case_status,'ownerEmail',owner_email)
                ORDER BY created_at DESC,id) FROM sliced),'[]'::jsonb))
            """,c,null,("filter",filter),("search",search),("size",size),("offset",(long)(page-1)*size),("page",page));
        return JsonSerializer.Deserialize<JsonElement>((string)(await cmd.ExecuteScalarAsync(ct))!);
    }

    public async Task<JsonElement?> ReviewDetailAsync(Guid id, CancellationToken ct)
    {
        await using var c = await dataSource.OpenConnectionAsync(ct);
        await using var cmd = ReviewCommand("""
            SELECT jsonb_build_object('id',s.id,'ownerUserId',s.owner_user_id,'ownerEmail',u.email,'createdAt',s.created_at,
             'updatedAt',s.updated_at,'processingStatus',s.processing_status,'publicationStatus',s.publication_status,
             'matchStatus',s.match_status,'activeMediaVersion',s.current_media_version,'rephotoRequested',s.rephoto_requested,
             'linkedRoadIssueId',s.linked_road_issue_id,'candidateListVersion',s.candidate_list_version,
             'caseStatus',COALESCE((SELECT li.status FROM road_issues li WHERE li.id=s.linked_road_issue_id),'New'),
             'location',jsonb_build_object('latitude',ST_Y(s.location::geometry),'longitude',ST_X(s.location::geometry),
              'source',s.location_source,'accuracyMeters',s.location_accuracy_m,'measuredAt',s.measured_at),
             'mediaVersions',COALESCE((SELECT jsonb_agg(jsonb_build_object('version',m.version,'mediaAssetId',m.id,
               'uploadedAt',m.created_at,'width',m.width,'height',m.height,
               'imageUrl','/api/submissions/'||s.id||'/media/'||m.version,
               'cropUrl',CASE WHEN EXISTS(SELECT 1 FROM media_assets cp WHERE cp.submission_id=s.id AND cp.version=m.version AND cp.kind='public-crop')
                 THEN '/api/submissions/'||s.id||'/media/'||m.version||'/crop' ELSE NULL END,
               'analyses',COALESCE((SELECT jsonb_agg(jsonb_build_object('id',a.id,'status',a.processing_status,
                 'modelVersion',a.model_version,'detections',COALESCE((SELECT jsonb_agg(jsonb_build_object('id',d.id,'detectionIndex',d.detection_index,
                    'confidence',d.confidence,'x',d.x,'y',d.y,'width',d.width,'height',d.height,'isPrimary',d.is_primary)
                    ORDER BY d.detection_index)
                    FROM detections d WHERE d.analysis_run_id=a.id),'[]'::jsonb)) ORDER BY a.attempt)
                 FROM analysis_runs a WHERE a.submission_id=s.id AND a.media_version=m.version),'[]'::jsonb)
              ) ORDER BY m.version) FROM media_assets m WHERE m.submission_id=s.id AND m.kind='original'),'[]'::jsonb),
             'candidates',COALESCE((SELECT jsonb_agg(jsonb_build_object('roadIssueId',ri.id,'version',ri.version,
               'status',ri.status,'latitude',ST_Y(ri.location::geometry),'longitude',ST_X(ri.location::geometry),
               'distanceMeters',mc.distance_m,'visualScore',mc.score) ORDER BY mc.position)
               FROM match_candidate_lists ml JOIN match_candidates mc ON mc.submission_id=ml.submission_id AND mc.list_version=ml.list_version
               JOIN road_issues ri ON ri.id=mc.road_issue_id
               WHERE ml.submission_id=s.id AND ml.list_version=s.candidate_list_version AND ri.status IN ('New','Investigating')),'[]'::jsonb),
             'auditLog',COALESCE((SELECT jsonb_agg(jsonb_build_object('id',a.id,'timestamp',a.created_at,
                'actorEmail',actor.email,'action',a.action,'reason',a.reason,'before',a.before_state,'after',a.after_state)
                ORDER BY a.created_at DESC) FROM audit_logs a LEFT JOIN users actor ON actor.id=a.actor_user_id
                 WHERE a.entity_type='Submission' AND a.entity_id=s.id),'[]'::jsonb))
            FROM submissions s JOIN users u ON u.id=s.owner_user_id WHERE s.id=@id
            """,c,null,("id",id));
        return await cmd.ExecuteScalarAsync(ct) is string json ? JsonSerializer.Deserialize<JsonElement>(json) : null;
    }

    public async Task<JsonElement> NotificationsAsync(Guid user, CancellationToken ct)
    {
        await using var c=await dataSource.OpenConnectionAsync(ct);
        await using var cmd=ReviewCommand("""
          SELECT COALESCE(jsonb_agg(jsonb_build_object('id',n.id,'kind',n.kind,'createdAt',n.created_at,
           'readAt',n.read_at,'payload',e.payload,'invalid',CASE WHEN n.kind='match-request'
             THEN s.id IS NULL OR s.match_status <> 'AwaitingUser' OR
              COALESCE((e.payload->>'candidateListVersion')::integer,-1) <> s.candidate_list_version
             WHEN n.kind='retake-request' THEN s.id IS NULL OR NOT s.rephoto_requested OR
              COALESCE((e.payload->>'mediaVersion')::integer,-1) <> s.current_media_version OR
              EXISTS(SELECT 1 FROM notifications newer JOIN outbox_events ne ON ne.id=newer.source_event_id
                WHERE newer.user_id=n.user_id AND newer.kind='retake-request' AND ne.aggregate_id=e.aggregate_id
                AND newer.created_at>n.created_at) ELSE false END)
           ORDER BY n.created_at DESC,n.id),'[]'::jsonb)
          FROM notifications n JOIN outbox_events e ON e.id=n.source_event_id
          LEFT JOIN submissions s ON e.aggregate_type='Submission' AND s.id=e.aggregate_id WHERE n.user_id=@user
          """,c,null,("user",user));
        var items=JsonNode.Parse((string)(await cmd.ExecuteScalarAsync(ct))!)!.AsArray();
        foreach(var item in items)
        {
            if(item is null || (string?)item["kind"]!="match-request" || (bool?)item["invalid"]==true) continue;
            if(!Guid.TryParse((string?)item["payload"]?["submissionId"],out var id)) { item["invalid"]=true; continue; }
            await using var state=ReviewCommand("""
              SELECT ST_Y(s.location::geometry),ST_X(s.location::geometry),s.location_accuracy_m,s.measured_at,
                s.location_source,ml.snapshot_fingerprint
              FROM submissions s JOIN match_candidate_lists ml ON ml.submission_id=s.id AND ml.list_version=s.candidate_list_version
              WHERE s.id=@id AND s.owner_user_id=@user AND s.location IS NOT NULL AND s.match_status='AwaitingUser'
              """,c,null,("id",id),("user",user));
            double lat=0,lon=0; double? accuracy=null; DateTimeOffset? measured=null; string? source=null, fingerprint=null;
            await using(var r=await state.ExecuteReaderAsync(ct))
            {
                if(await r.ReadAsync(ct))
                {
                    lat=r.GetDouble(0); lon=r.GetDouble(1); accuracy=r.IsDBNull(2)?null:r.GetDouble(2);
                    measured=r.IsDBNull(3)?null:r.GetFieldValue<DateTimeOffset>(3);
                    source=r.IsDBNull(4)?null:r.GetString(4); fingerprint=r.GetString(5);
                }
            }
            if(fingerprint is null) { item["invalid"]=true; continue; }
            var nearby=await _nearbyQuery.FindAsync(BuildSubmissionMeasurement(lat,lon,accuracy,measured,source),c,null,ct);
            item["invalid"]=CandidateSnapshot.ComputeFingerprint(nearby.Issues)!=fingerprint;
        }
        return JsonSerializer.SerializeToElement(items);
    }

    public async Task<bool> ReadNotificationAsync(Guid id,Guid user,CancellationToken ct)
    {
        await using var c=await dataSource.OpenConnectionAsync(ct);
        await using var cmd=ReviewCommand("UPDATE notifications SET read_at=COALESCE(read_at,now()) WHERE id=@id AND user_id=@user",c,null,("id",id),("user",user));
        return await cmd.ExecuteNonQueryAsync(ct)==1;
    }

    private static string RequestHash(object value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value))));
    private static ReviewWrite Result(int status, object body) => new(status,JsonSerializer.SerializeToElement(body));

    private static async Task RemoveSourceAsync(NpgsqlConnection c,NpgsqlTransaction t,Guid submission,CancellationToken ct)
    {
        await using var find=ReviewCommand("SELECT observation_id FROM observation_submission_sources WHERE submission_id=@s",c,t,("s",submission));
        var ids=new List<Guid>();
        await using(var r=await find.ExecuteReaderAsync(ct))
            while(await r.ReadAsync(ct)) ids.Add(r.GetGuid(0));
        await using var remove=ReviewCommand("""
          DELETE FROM observation_submission_sources WHERE submission_id=@s;
          UPDATE observations SET submission_id=NULL WHERE submission_id=@s
          """,c,t,("s",submission));
        await remove.ExecuteNonQueryAsync(ct);
        await using var cleanup=ReviewCommand("""
          DELETE FROM observations o WHERE o.id=ANY(@ids) AND NOT o.independently_confirmed AND o.submission_id IS NULL
          AND NOT EXISTS(SELECT 1 FROM observation_submission_sources x WHERE x.observation_id=o.id)
          AND o.observation_kind IN ('initial-report','photo-match')
          """,c,t,("ids",ids.ToArray()));
        await cleanup.ExecuteNonQueryAsync(ct);
    }

    // The published photo belongs to the creating submission, so its RoadIssue is archived with it.
    // Everyone else linked to that RoadIssue goes back to review instead of staying on a closed record.
    private static async Task ReleaseLinkedSubmissionsAsync(NpgsqlConnection c,NpgsqlTransaction t,Guid creator,Guid admin,string key,
      ReviewDecision d,CancellationToken ct)
    {
        await using var find=ReviewCommand("""
          SELECT s.id,s.owner_user_id,s.publication_status,s.match_status,s.linked_road_issue_id,s.current_media_version
          FROM submissions s JOIN road_issues ri ON ri.id=s.linked_road_issue_id
          WHERE ri.created_from_submission_id=@id AND ri.status IN ('New','Investigating') AND s.id<>@id
          ORDER BY s.id FOR UPDATE OF s
          """,c,t,("id",creator));
        var linked=new List<(Guid Id,Guid Owner,string Pub,string Match,Guid Issue,int Version)>();
        await using(var r=await find.ExecuteReaderAsync(ct))
            while(await r.ReadAsync(ct)) linked.Add((r.GetGuid(0),r.GetGuid(1),r.GetString(2),r.GetString(3),r.GetGuid(4),r.GetInt32(5)));
        foreach(var s in linked)
        {
            await RemoveSourceAsync(c,t,s.Id,ct);
            // NotChecked makes the approval gate search nearby issues again; the old list names the archived one.
            await using var release=ReviewCommand("""
              UPDATE media_assets SET visibility='private' WHERE submission_id=@id AND kind='public-crop' AND visibility='public-approved';
              UPDATE submissions SET publication_status='Review',match_status='NotChecked',linked_road_issue_id=NULL,updated_at=now()
              WHERE id=@id
              """,c,t,("id",s.Id));
            await release.ExecuteNonQueryAsync(ct);
            await WriteAuditLogAsync(c,t,$"linked-issue-archived:{admin:N}:{key}:{s.Id:N}",admin,"Submission",s.Id,"linked_issue_archived",
              d.Reason!.Trim(),new { pub=s.Pub,match=s.Match,linked=s.Issue },
              new { pub="Review",match="NotChecked",causedByDecision=d.Type,causedBySubmissionId=creator },ct);
            // The admin's reason is about somebody else's submission, so it is not sent to this owner.
            await EmitIdempotentNotificationAsync(c,t,s.Owner,$"linked-issue-archived:{admin:N}:{key}:{s.Id:N}",
              "analysis-result","analysis-result",s.Id,
              new { submissionId=s.Id,outcome="ReturnedToReview",mediaVersion=s.Version },ct);
        }
    }

    public async Task<ReviewWrite> DecideAsync(Guid id, Guid admin, string key, ReviewDecision d, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(d.Reason) || d.Reason.Trim().Length>500 ||
            d.Type is not ("reject" or "request_rephoto" or "link_issue" or "unlink_issue" or "adjust_location"))
            return Result(400,new { errorCode="invalid_decision" });
        if (d.Type=="adjust_location" && (d.Latitude is not >= -90 or > 90 || d.Longitude is not >= -180 or > 180))
            return Result(400,new { errorCode="invalid_location" });
        if (d.Type=="link_issue" && d.TargetRoadIssueId is null) return Result(400,new { errorCode="missing_target" });
        return await AdminWriteAsync(admin,key,new { id,d },async (c,t) =>
        {
            await using var load=ReviewCommand("""
              SELECT owner_user_id,publication_status,match_status,linked_road_issue_id,current_media_version
              FROM submissions WHERE id=@id FOR UPDATE
              """,c,t,("id",id));
            Guid owner; string pub,match; Guid? linked; int version;
            await using (var r=await load.ExecuteReaderAsync(ct))
            {
                if (!await r.ReadAsync(ct)) return Result(404,new { errorCode="not_found" });
                owner=r.GetGuid(0); pub=r.GetString(1); match=r.GetString(2);
                linked=r.IsDBNull(3)?null:r.GetGuid(3); version=r.GetInt32(4);
            }
            // A published submission of a resolved issue is that issue's history and must not change (K07).
            // An unpublished one can still be decided, otherwise it would stay in review forever.
            if (linked is not null && pub=="Published")
            {
                await using var closed=ReviewCommand("SELECT status='Resolved' FROM road_issues WHERE id=@issue",c,t,("issue",linked.Value));
                if (await closed.ExecuteScalarAsync(ct) is true) return Result(409,new { errorCode="issue_resolved" });
            }
            if ((d.Type=="reject" && pub=="Rejected") || (d.Type=="unlink_issue" && linked is null) ||
                (d.Type=="link_issue" && linked==d.TargetRoadIssueId))
                return Result(409,new { errorCode="unchanged_decision" });
            if (d.Type=="adjust_location")
            {
                await using var state=ReviewCommand("SELECT processing_status FROM submissions WHERE id=@id",c,t,("id",id));
                if((string)(await state.ExecuteScalarAsync(ct))! is "Queued" or "Processing")
                    return Result(409,new { errorCode="analysis_in_progress" });
            }
            if (d.Type=="request_rephoto")
            {
                await using var requested=ReviewCommand("SELECT rephoto_requested FROM submissions WHERE id=@id",c,t,("id",id));
                if((bool)(await requested.ExecuteScalarAsync(ct))!) return Result(409,new { errorCode="already_requested" });
            }
            if (d.Type=="link_issue")
            {
                var sub=await LoadSubmissionForUpdateAsync(c,t,id,ct);
                if(sub is null || !sub.Latitude.HasValue || !sub.Longitude.HasValue ||
                   d.CandidateListVersion != sub.CandidateListVersion || sub.CandidateListVersion<=0)
                    return Result(409,new { errorCode="stale_candidates" });
                var measurement=BuildSubmissionMeasurement(sub.Latitude.Value,sub.Longitude.Value,sub.AccuracyMeters,sub.MeasuredAt,sub.LocationSource);
                var nearby=await _nearbyQuery.FindAsync(measurement,c,t,ct);
                var expected=await ReadListFingerprintAsync(c,t,id,sub.CandidateListVersion,ct);
                await using var shown=ReviewCommand("""
                  SELECT EXISTS(SELECT 1 FROM match_candidates WHERE submission_id=@id AND list_version=@version AND road_issue_id=@target)
                  """,c,t,("id",id),("version",sub.CandidateListVersion),("target",d.TargetRoadIssueId!.Value));
                if(CandidateSnapshot.ComputeFingerprint(nearby.Issues)!=expected ||
                   !nearby.Issues.Any(x=>x.RoadIssueId.Value==d.TargetRoadIssueId) ||
                   !(bool)(await shown.ExecuteScalarAsync(ct))!)
                    return Result(409,new { errorCode="stale_candidates" });
                await using var target=ReviewCommand("""
                  SELECT EXISTS(SELECT 1 FROM road_issues ri JOIN reports r ON r.road_issue_id=ri.id
                  WHERE ri.id=@target AND ri.status IN ('New','Investigating') AND r.is_current AND r.visibility='public'
                  AND r.safe_media_asset_id IN (SELECT id FROM media_assets WHERE visibility='public-approved' AND kind='public-crop'))
                  """,c,t,("target",d.TargetRoadIssueId!.Value));
                if (!(bool)(await target.ExecuteScalarAsync(ct))!) return Result(409,new { errorCode="inactive_target" });
            }
            if (d.Type is "reject" or "unlink_issue" or "link_issue" or "request_rephoto")
            {
                await RemoveSourceAsync(c,t,id,ct);
                await ReleaseLinkedSubmissionsAsync(c,t,id,admin,key,d,ct);
                await using var hide=ReviewCommand("""
                  UPDATE reports SET visibility='private' WHERE road_issue_id IN
                    (SELECT id FROM road_issues WHERE created_from_submission_id=@id) AND is_current;
                  UPDATE road_issues SET status='Archived',version=version+1,updated_at=now()
                    WHERE created_from_submission_id=@id AND status IN ('New','Investigating');
                  UPDATE road_issues SET created_from_submission_id=NULL WHERE created_from_submission_id=@id AND status='Archived';
                  UPDATE media_assets SET visibility='private' WHERE submission_id=@id AND kind='public-crop'
                    AND visibility='public-approved'
                  """,c,t,("id",id));
                await hide.ExecuteNonQueryAsync(ct);
            }
            string update=d.Type switch {
                "reject"=>"publication_status='Rejected',rephoto_requested=false,linked_road_issue_id=NULL,match_status='NotChecked'",
                "request_rephoto"=>"publication_status='Review',rephoto_requested=true,linked_road_issue_id=NULL,match_status='NotChecked'",
                "unlink_issue"=>"publication_status='Review',linked_road_issue_id=NULL,match_status='ConfirmedDifferent'",
                "link_issue"=>"publication_status='Review',rephoto_requested=false,linked_road_issue_id=@target,match_status='LinkedExisting'",
                _=>"location=ST_SetSRID(ST_MakePoint(@lon,@lat),4326)::geography,location_source='pin'"
            };
            await using var change=ReviewCommand("UPDATE submissions SET "+update+",updated_at=now() WHERE id=@id",c,t,("id",id));
            if (d.Type=="link_issue") change.Parameters.AddWithValue("target",d.TargetRoadIssueId!.Value);
            if (d.Type=="adjust_location") {
                change.Parameters.AddWithValue("lat",d.Latitude!.Value); change.Parameters.AddWithValue("lon",d.Longitude!.Value);
            }
            await change.ExecuteNonQueryAsync(ct);
            if (d.Type=="link_issue")
            {
                await InsertSubmissionObservationIdempotentAsync(c,t,d.TargetRoadIssueId!.Value,owner,id,
                  $"admin-link:{id:N}:{key}","photo-match",null,null,DateTimeOffset.UtcNow,0,ct);
            }
            if (d.Type=="adjust_location")
            {
                await using var move=ReviewCommand("""
                  UPDATE road_issues SET location=ST_SetSRID(ST_MakePoint(@lon,@lat),4326)::geography,version=version+1,updated_at=now()
                  WHERE created_from_submission_id=@id AND status IN ('New','Investigating');
                  UPDATE road_issues SET created_from_submission_id=NULL WHERE created_from_submission_id=@id AND status='Archived';
                  UPDATE reports SET location=ST_SetSRID(ST_MakePoint(@lon,@lat),4326)::geography
                  WHERE road_issue_id IN (SELECT id FROM road_issues WHERE created_from_submission_id=@id) AND is_current
                  """,c,t,("id",id),("lon",d.Longitude!.Value),("lat",d.Latitude!.Value));
                await move.ExecuteNonQueryAsync(ct);
            }
            await WriteAuditLogAsync(c,t,$"admin-decision:{admin:N}:{key}",admin,"Submission",id,d.Type!,d.Reason!.Trim(),
              new { pub,match,linked },d,ct);
            await EmitIdempotentNotificationAsync(c,t,owner,$"admin-decision:{admin:N}:{key}",
              d.Type=="request_rephoto"?"retake-request":"analysis-result",
              d.Type=="request_rephoto"?"retake-request":"analysis-result",id,
              new { submissionId=id, action=d.Type, reason=d.Reason, mediaVersion=version },ct);
            return Result(200,new { submissionId=id, action=d.Type });
        },ct);
    }

    public async Task<ReviewWrite> ResolveAsync(Guid id, Guid admin,string key,string? reason,CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length>500) return Result(400,new { errorCode="reason_required" });
        return await AdminWriteAsync(admin,key,new { id,reason,action="resolve" },async(c,t) =>
        {
            await using var update=ReviewCommand("""
              UPDATE road_issues SET status='Resolved',resolved_at=now(),updated_at=now(),version=version+1
              WHERE id=@id AND status IN ('New','Investigating') RETURNING id
              """,c,t,("id",id));
            if (await update.ExecuteScalarAsync(ct) is not Guid) return Result(409,new { errorCode="not_active" });
            await WriteAuditLogAsync(c,t,$"admin-resolve:{admin:N}:{key}",admin,"RoadIssue",id,"resolve",reason,
              null,new { status="Resolved" },ct);
            await using var owners=ReviewCommand("""
              SELECT DISTINCT s.owner_user_id,s.id FROM submissions s WHERE s.linked_road_issue_id=@id
              """,c,t,("id",id));
            var recipients=new List<(Guid,Guid)>();
            await using (var r=await owners.ExecuteReaderAsync(ct))
                while(await r.ReadAsync(ct)) recipients.Add((r.GetGuid(0),r.GetGuid(1)));
            foreach(var (user,sub) in recipients)
                await EmitIdempotentNotificationAsync(c,t,user,$"resolved:{id:N}:{sub:N}","analysis-result","analysis-result",sub,
                    new { submissionId=sub,roadIssueId=id,outcome="Resolved" },ct);
            return Result(200,new { roadIssueId=id,status="Resolved" });
        },ct);
    }

    private async Task<ReviewWrite> AdminWriteAsync(Guid admin,string key,object request,
      Func<NpgsqlConnection,NpgsqlTransaction,Task<ReviewWrite>> apply,CancellationToken ct)
    {
        await using var c=await dataSource.OpenConnectionAsync(ct);
        await using var t=await c.BeginTransactionAsync(ct);
        await AcquireFinalWriteLockAsync(c,t,ct);
        var hash=RequestHash(request);
        await using var lookup=ReviewCommand("SELECT request_hash,response::text FROM admin_commands WHERE admin_id=@a AND key=@k",c,t,("a",admin),("k",key));
        await using (var r=await lookup.ExecuteReaderAsync(ct))
            if(await r.ReadAsync(ct))
                return r.GetString(0)==hash ? new ReviewWrite(200,JsonSerializer.Deserialize<JsonElement>(r.GetString(1))) : Result(409,new { errorCode="idempotency_conflict" });
        var result=await apply(c,t);
        if(result.Status!=200) return result;
        await using var save=ReviewCommand("INSERT INTO admin_commands VALUES (@a,@k,@h,@r::jsonb)",c,t,
            ("a",admin),("k",key),("h",hash),("r",result.Body.GetRawText()));
        await save.ExecuteNonQueryAsync(ct);
        await t.CommitAsync(ct);
        return result;
    }

    public async Task<int?> NextRephotoVersionAsync(Guid id,Guid user,CancellationToken ct)
    {
        await using var c=await dataSource.OpenConnectionAsync(ct);
        await using var cmd=ReviewCommand("SELECT current_media_version+1 FROM submissions WHERE id=@id AND owner_user_id=@u",c,null,("id",id),("u",user));
        return await cmd.ExecuteScalarAsync(ct) as int?;
    }

    public async Task<ReviewWrite> AddRephotoAsync(Guid id,Guid user,string key,string hash,int version,Guid mediaId,
      string storageKey,ValidatedImageMetadata m,int? attempts,CancellationToken ct)
    {
        await using var c=await dataSource.OpenConnectionAsync(ct);
        await using var t=await c.BeginTransactionAsync(ct);
        await AcquireFinalWriteLockAsync(c,t,ct);
        await using var lookup=ReviewCommand("SELECT owner_user_id,current_media_version,rephoto_requested FROM submissions WHERE id=@id FOR UPDATE",c,t,("id",id));
        int current; bool requested;
        await using(var r=await lookup.ExecuteReaderAsync(ct)) {
            if(!await r.ReadAsync(ct) || r.GetGuid(0)!=user) return Result(404,new { errorCode="not_found" });
            current=r.GetInt32(1); requested=r.GetBoolean(2);
        }
        await using var old=ReviewCommand("SELECT request_hash,media_version,job_id FROM rephoto_uploads WHERE submission_id=@id AND key=@k",c,t,("id",id),("k",key));
        await using(var r=await old.ExecuteReaderAsync(ct))
            if(await r.ReadAsync(ct)) return r.GetString(0)==hash
              ? Result(200,new { submissionId=id,mediaVersion=r.GetInt32(1),jobId=r.GetGuid(2),replayed=true })
              : Result(409,new { errorCode="idempotency_conflict" });
        if(!requested || current+1!=version) return Result(409,new { errorCode="rephoto_not_requested" });
        var job=Guid.NewGuid();
        await using var insert=ReviewCommand("""
          INSERT INTO media_assets(id,submission_id,version,kind,visibility,storage_key,sha256,byte_length,content_type,width,height)
          VALUES (@m,@id,@v,'original','private',@storage,@sha,@len,@type,@w,@h);
          INSERT INTO jobs(id,submission_id,media_version,job_kind,idempotency_key,status,attempt,max_attempts)
          VALUES (@job,@id,@v,'analyze',@jk,'Queued',0,@attempts);
          INSERT INTO rephoto_uploads VALUES (@id,@k,@hash,@v,@job);
          UPDATE submissions SET current_media_version=@v,processing_status='Queued',publication_status='Pending',
            match_status='NotChecked',rephoto_requested=false,candidate_list_version=0,updated_at=now() WHERE id=@id
          """,c,t,("m",mediaId),("id",id),("v",version),("storage",storageKey),("sha",m.Sha256),
          ("len",m.ByteLength),("type",m.ContentType),("w",m.Width),("h",m.Height),("job",job),
          ("jk",$"analyze:{id:N}:v{version}"),("k",key),("hash",hash));
        insert.Parameters.AddWithValue("attempts",NpgsqlTypes.NpgsqlDbType.Integer,(object?)attempts ?? DBNull.Value);
        await insert.ExecuteNonQueryAsync(ct);
        await t.CommitAsync(ct);
        return Result(202,new { submissionId=id,mediaVersion=version,jobId=job,replayed=false });
    }
}
