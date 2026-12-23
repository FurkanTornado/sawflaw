#!/usr/bin/env python3
"""Disposable PostgreSQL/PostGIS + real API/worker integration checks. Build the solution first."""
import concurrent.futures
import importlib.util
import json
import os
from pathlib import Path
import signal
import socket
import subprocess
import tempfile
import threading
import time
import urllib.error
import urllib.request
import uuid
from datetime import datetime, timezone
from http.server import ThreadingHTTPServer

ROOT = Path(__file__).resolve().parents[3]
HERE = Path(__file__).resolve().parent

def port():
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]

def run(*args, **kw):
    return subprocess.run(args, check=True, text=True, capture_output=True, **kw).stdout.strip()

def main():
    db = "sawflaw_g09_test_" + uuid.uuid4().hex
    api_port, mock_port = port(), port()
    base = f"http://127.0.0.1:{api_port}"
    mock_base = f"http://127.0.0.1:{mock_port}"
    checks = 0
    processes = []
    server = None
    gate_entered, gate_release = threading.Event(), threading.Event()
    gated = set()
    def check(label, condition):
        nonlocal checks
        if not condition:
            raise AssertionError(label)
        checks += 1
        print("PASS", label, flush=True)
    def sql(statement):
        return run("psql", "-X", "-h", "localhost", "-d", db, "-v", "ON_ERROR_STOP=1", "-Atqc", statement)
    def request(method, path, body=None, token=None, key=None, raw=None, content_type=None):
        headers = {}
        if token: headers["Authorization"] = "Bearer " + token
        if key: headers["Idempotency-Key"] = key
        if body is not None:
            raw = json.dumps(body).encode()
            content_type = "application/json"
        if content_type: headers["Content-Type"] = content_type
        req = urllib.request.Request(base + path, data=raw, headers=headers, method=method)
        try:
            with urllib.request.urlopen(req, timeout=25) as response:
                data = response.read()
                return response.status, json.loads(data) if data and "json" in response.headers.get("Content-Type","") else data
        except urllib.error.HTTPError as e:
            data = e.read()
            try: data = json.loads(data)
            except ValueError: pass
            return e.code, data
    def wait(predicate, label, timeout=25):
        end = time.monotonic() + timeout
        while time.monotonic() < end:
            if predicate(): return
            time.sleep(.08)
        raise AssertionError("timeout: " + label)
    def ready():
        try: return request("GET", "/healthz")[0] == 200
        except OSError: return False
    spec = importlib.util.spec_from_file_location("fixture", HERE / "M01-W04-G08-P01-mock-services.py")
    fixture = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(fixture)
    original = fixture.STATE.analyze
    def delayed(req):
        if str(req.get("submissionId","")) in gated and req.get("mediaVersion") == 1:
            gate_entered.set()
            if not gate_release.wait(45): raise RuntimeError("test gate timeout")
        return original(req)
    fixture.STATE.analyze = delayed
    try:
        run("createdb", "-h", "localhost", db)
        with tempfile.TemporaryDirectory(prefix="sawflaw-g09-") as temp:
            env = os.environ.copy()
            user = run("psql", "-h", "localhost", "-d", "postgres", "-Atqc", "select current_user")
            env.update({"ConnectionStrings__SawFlaw":f"Host=localhost;Database={db};Username={user}",
                        "Authentication__SigningKey":uuid.uuid4().hex + uuid.uuid4().hex,
                        "Media__RootPath":str(Path(temp)/"media"), "Inference__BaseUrl":mock_base,
                        "Inference__InternalToken":fixture.INTERNAL_TOKEN,
                        "Worker__RequestTimeoutMs":"60000","Worker__LeaseDurationMs":"90000",
                        "ASPNETCORE_URLS":base, "DOTNET_ENVIRONMENT":"Development"})
            api = ROOT/"src/backend/SawFlaw.Api/bin/Debug/net10.0/SawFlaw.Api.dll"
            worker = ROOT/"src/backend/SawFlaw.Worker/bin/Debug/net10.0/SawFlaw.Worker.dll"
            run("dotnet",str(api),"--migrate",env=env)
            run("dotnet",str(api),"--migrate",env=env)
            server=ThreadingHTTPServer(("127.0.0.1",mock_port),fixture.Handler)
            threading.Thread(target=server.serve_forever,daemon=True).start()
            log=open(Path(temp)/"services.log","w+")
            def launch(dll):
                p=subprocess.Popen(["dotnet",str(dll)],env=env,stdout=log,stderr=log)
                processes.append(p)
                return p
            launch(api)
            wait(ready,"API startup")
            worker_process=launch(worker)
            password="Synthetic-G09-Password-2026!"
            tokens={}
            for name in ("owner","other","third","admin"):
                email=f"g09-{name}@example.test"
                check("register "+name,request("POST","/api/auth/register",{"email":email,"password":password})[0]==201)
                if name=="admin":
                    sql(f"INSERT INTO user_roles(user_id,role_name) SELECT id,'admin' FROM users WHERE email_normalized='{email.upper()}'")
                status,body=request("POST","/api/auth/login",{"email":email,"password":password})
                check("login "+name,status==200)
                tokens[name]=body["accessToken"]
            owner,other,admin=(tokens[k] for k in ("owner","other","admin"))
            status,openapi=request("GET","/openapi/v1.json")
            for path,method in [("/api/admin/review","get"),("/api/admin/submissions/{id}","get"),
                ("/api/admin/submissions/{id}/decision","patch"),("/api/admin/road-issues/{id}","patch"),
                ("/api/submissions/{id}/media","post"),("/api/notifications","get"),("/api/notifications/{id}/read","patch")]:
                check("OpenAPI "+path,status==200 and bool(openapi["paths"].get(path,{}).get(method,{}).get("security")))
            for token,expected in [(None,401),(owner,403),(other,403)]:
                check("admin list authorization "+str(expected),request("GET","/api/admin/review",token=token)[0]==expected)
                check("admin detail authorization "+str(expected),request("GET","/api/admin/submissions/"+str(uuid.uuid4()),token=token)[0]==expected)
                check("admin decision authorization "+str(expected),request("PATCH","/api/admin/submissions/"+str(uuid.uuid4())+"/decision",{"type":"reject","reason":"test"},token,"x")[0]==expected)
                check("resolve authorization "+str(expected),request("PATCH","/api/admin/road-issues/"+str(uuid.uuid4()),{"reason":"test"},token,"x")[0]==expected)
            for path,method,body in [("/api/notifications","GET",None),("/api/notifications/"+str(uuid.uuid4())+"/read","PATCH",None),
                ("/api/submissions/"+str(uuid.uuid4())+"/media","POST",None)]:
                check("member route requires login "+path,request(method,path,body)[0]==401)
            image=fixture_png = None
            # Reuse the synthetic PNG generator without executing the G08 suite.
            import struct,zlib
            def png(seed):
                def chunk(kind,data): return struct.pack(">I",len(data))+kind+data+struct.pack(">I",zlib.crc32(kind+data)&0xffffffff)
                pixels=b"".join(b"\0"+bytes((seed%256,100,130))*100 for _ in range(100))
                return b"\x89PNG\r\n\x1a\n"+chunk(b"IHDR",struct.pack(">IIBBBBB",100,100,8,2,0,0,0))+chunk(b"tEXt",b"Comment\0PRIVATE-EXIF-MARKER")+chunk(b"IDAT",zlib.compress(pixels))+chunk(b"IEND",b"")
            def upload(token,seed,lat=41.0082,lon=28.9784,sub=None,key=None):
                boundary="test"+uuid.uuid4().hex
                fields={} if sub else {"captureSource":"camera","locationSource":"gps","latitude":str(lat),"longitude":str(lon),
                    "accuracyMeters":"5","measuredAt":datetime.now(timezone.utc).isoformat()}
                data=b""
                for k,v in fields.items():
                    data+=f"--{boundary}\r\nContent-Disposition: form-data; name=\"{k}\"\r\n\r\n{v}\r\n".encode()
                data+=f"--{boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"test.png\"\r\nContent-Type: image/png\r\n\r\n".encode()+png(seed)+f"\r\n--{boundary}--\r\n".encode()
                return request("POST",f"/api/submissions/{sub}/media" if sub else "/api/submissions",token=token,
                  key=key or uuid.uuid4().hex,raw=data,content_type="multipart/form-data; boundary="+boundary)
            def submitted(token,seed,lat=41.0082,lon=28.9784):
                status,body=upload(token,seed,lat,lon)
                check("upload "+str(seed),status==202)
                sid=body["submissionId"]
                wait(lambda: sql(f"SELECT processing_status FROM submissions WHERE id='{sid}'")=="Succeeded","analysis "+sid)
                return sid
            def decision(sid,body,key=None):
                return request("PATCH",f"/api/admin/submissions/{sid}/decision",body,admin,key or uuid.uuid4().hex)
            sid=submitted(owner,1)
            status,detail=request("GET",f"/api/admin/submissions/{sid}",token=admin)
            check("detail media and detections",status==200 and detail["mediaVersions"][0]["analyses"][0]["detections"])
            check("review search pagination",request("GET",f"/api/admin/review?filter=review&search={sid}&page=1&pageSize=1",token=admin)[1]["total"]==1)
            check("reason mandatory",decision(sid,{"type":"reject","reason":" "})[0]==400)
            crop_id=sql(f"SELECT id FROM media_assets WHERE submission_id='{sid}' AND kind='public-crop'")
            check("unapproved crop hidden",request("GET","/api/reports/map")[1]==[] and
                  request("GET",f"/api/media/crops/{crop_id}")[0]==404)
            check("raw requires login",request("GET",f"/api/submissions/{sid}/media/1")[0]==401)
            check("admin raw access",request("GET",f"/api/submissions/{sid}/media/1",token=admin)[0]==200)
            check("other raw forbidden",request("GET",f"/api/submissions/{sid}/media/1",token=other)[0]==404)
            st,approved=request("POST",f"/api/admin/submissions/{sid}/approve",{"mediaVersion": 1, "reason":"privacy checked"},admin,"approve-one")
            check("approve",st==200)
            issue,report=approved["roadIssueId"],approved["reportId"]
            status,public=request("GET",f"/api/reports/{report}")
            check("public safe fields",status==200 and public["confirmingUsers"]==1 and public["density"]==1 and
                  not any(x in json.dumps(public).lower() for x in ("email","storage","exif","private","@")))
            crop_status,crop=request("GET","/api/media/crops/"+public["safeMediaAssetId"])
            check("clean public crop",crop_status==200 and b"PRIVATE-EXIF-MARKER" not in crop and b"Comment" not in crop)
            check("map active unique",len(request("GET","/api/reports/map")[1])==1)
            linked=submitted(other,2)
            matches=request("GET",f"/api/submissions/{linked}/matches",token=other)[1]
            check("candidate exists",bool(matches["candidates"]))
            version=matches["candidateListVersion"]
            match_body={"candidateListVersion":version,"decisionKind":"selected","selectedRoadIssueId":issue}
            check("other cannot decide",request("POST",f"/api/submissions/{linked}/match-decision",match_body,owner,"wrong")[0]==404)
            check("link via user",request("POST",f"/api/submissions/{linked}/match-decision",match_body,other,"match-one")[0]==200)
            check("repeat match",request("POST",f"/api/submissions/{linked}/match-decision",match_body,other,"match-one")[0]==200)
            check("distinct observers",request("GET",f"/api/reports/{report}")[1]["confirmingUsers"]==2)
            now=datetime.now(timezone.utc).isoformat()
            confirmation={"latitude":41.0082,"longitude":28.9784,"accuracyMeters":5,"measuredAt":now,"locationSource":"gps"}
            check("independent confirmation",request("POST",f"/api/road-issues/{issue}/confirmations",confirmation,other,"independent")[0]==200)
            reject={"type":"reject","reason":"synthetic review"}
            check("reject linked",decision(linked,reject,"reject-one")[0]==200)
            check("reject replay",decision(linked,reject,"reject-one")[0]==200)
            check("key conflict",decision(linked,{"type":"request_rephoto","reason":"different"},"reject-one")[0]==409)
            check("F03 independent preserved",request("GET",f"/api/reports/{report}")[1]["confirmingUsers"]==2)
            linked2=submitted(other,3)
            matches=request("GET",f"/api/submissions/{linked2}/matches",token=other)[1]
            check("second match",request("POST",f"/api/submissions/{linked2}/match-decision",
                {"candidateListVersion":matches["candidateListVersion"],"decisionKind":"selected","selectedRoadIssueId":issue},other,"match-two")[0]==200)
            check("unlink",decision(linked2,{"type":"unlink_issue","reason":"different pothole"},"unlink-one")[0]==200)
            check("unlink replay",decision(linked2,{"type":"unlink_issue","reason":"different pothole"},"unlink-one")[0]==200)
            third=tokens["third"]
            linked3=submitted(third,9)
            m=request("GET",f"/api/submissions/{linked3}/matches",token=third)[1]
            check("stale admin link rejected",decision(linked3,{"type":"link_issue","reason":"same","targetRoadIssueId":issue,
                "candidateListVersion":m["candidateListVersion"]+1})[0]==409)
            link={"type":"link_issue","reason":"same","targetRoadIssueId":issue,"candidateListVersion":m["candidateListVersion"]}
            check("admin link",decision(linked3,link,"admin-link")[0]==200)
            check("admin link replay",decision(linked3,link,"admin-link")[0]==200)
            check("linked counts once",request("GET",f"/api/reports/{report}")[1]["confirmingUsers"]==3)
            check("unlink removes sole contribution",decision(linked3,{"type":"unlink_issue","reason":"separate"})[0]==200 and
                  request("GET",f"/api/reports/{report}")[1]["confirmingUsers"]==2)
            check("upload without request denied",upload(owner,10,sub=sid)[0]==409)
            inbox=request("GET","/api/notifications",token=other)[1]
            check("inbox kinds",{"analysis-result","match-request"}.issubset({n["kind"] for n in inbox}))
            check("stale match invalid",any(n["kind"]=="match-request" and n["invalid"] for n in inbox))
            nid=inbox[0]["id"]
            check("other cannot read inbox",request("PATCH",f"/api/notifications/{nid}/read",token=owner)[0]==404)
            check("read and repeat",all(request("PATCH",f"/api/notifications/{nid}/read",token=other)[0]==200 for _ in range(2)))
            # Hold a real worker's old analysis while a new version is accepted.
            os.kill(worker_process.pid,signal.SIGSTOP)
            status,body=upload(owner,4,40.5,29.5)
            check("held upload",status==202)
            race=body["submissionId"]; gated.add(race)
            os.kill(worker_process.pid,signal.SIGCONT)
            check("old analysis entered",gate_entered.wait(15))
            retake={"type":"request_rephoto","reason":"blurry"}
            check("request retake",decision(race,retake,"retake-one")[0]==200)
            check("retake replay",decision(race,retake,"retake-one")[0]==200)
            check("wrong owner retake",upload(other,5,sub=race,key="wrong")[0]==404)
            check("new media",upload(owner,5,sub=race,key="new-media")[0]==202)
            check("new media replay",upload(owner,5,sub=race,key="new-media")[0]==200)
            check("new media conflict",upload(owner,6,sub=race,key="new-media")[0]==409)
            gate_release.set()
            wait(lambda: sql(f"SELECT processing_status FROM submissions WHERE id='{race}' AND current_media_version=2")=="Succeeded","new analysis")
            check("old media retained",sql(f"SELECT count(*) FROM media_assets WHERE submission_id='{race}' AND kind='original'")=="2")
            check("retake notification",any(n["kind"]=="retake-request" for n in request("GET","/api/notifications",token=owner)[1]))
            check("location correction",decision(race,{"type":"adjust_location","reason":"pin corrected","latitude":40.51,"longitude":29.51},"move")[0]==200)
            gate_entered.clear(); gate_release.clear()
            os.kill(worker_process.pid,signal.SIGSTOP)
            status,body=upload(owner,12,40.6,29.6)
            check("held rejection upload",status==202)
            rejected_id=body["submissionId"]; gated.add(rejected_id)
            os.kill(worker_process.pid,signal.SIGCONT)
            check("rejection analysis entered",gate_entered.wait(15))
            check("reject while processing",decision(rejected_id,{"type":"reject","reason":"invalid"})[0]==200)
            gate_release.set()
            wait(lambda: sql(f"SELECT status FROM jobs WHERE submission_id='{rejected_id}'")=="Succeeded","rejected job completed")
            check("old analysis cannot undo rejection",sql(f"SELECT publication_status||':'||processing_status FROM submissions WHERE id='{rejected_id}'")=="Rejected:Succeeded")
            # Concurrent admin rejection and user match decision.
            race2=submitted(other,7)
            m=request("GET",f"/api/submissions/{race2}/matches",token=other)[1]
            barrier=threading.Barrier(2)
            def concurrent_call(fn):
                barrier.wait()
                return fn()[0]
            with concurrent.futures.ThreadPoolExecutor(2) as pool:
                a=pool.submit(concurrent_call,lambda:decision(race2,{"type":"reject","reason":"race"},"race-reject"))
                b=pool.submit(concurrent_call,lambda:request("POST",f"/api/submissions/{race2}/match-decision",
                    {"candidateListVersion":m["candidateListVersion"],"decisionKind":"selected","selectedRoadIssueId":issue},other,"race-match"))
                results=[a.result(),b.result()]
            check("admin versus match serialized",results[0]==200 and results[1] in (200,409,422))
            check("rejected has no contribution",sql(f"SELECT count(*) FROM observation_submission_sources WHERE submission_id='{race2}'")=="0")
            pending=submitted(third,13)
            race3=submitted(other,8)
            m=request("GET",f"/api/submissions/{race3}/matches",token=other)[1]
            barrier=threading.Barrier(2)
            with concurrent.futures.ThreadPoolExecutor(2) as pool:
                a=pool.submit(concurrent_call,lambda:request("PATCH",f"/api/admin/road-issues/{issue}",{"reason":"fixed"},admin,"resolve"))
                b=pool.submit(concurrent_call,lambda:decision(race3,{"type":"link_issue","reason":"same","targetRoadIssueId":issue,
                    "candidateListVersion":m["candidateListVersion"]},"race-link"))
                results=[a.result(),b.result()]
            check("resolve versus link serialized",results[0]==200 and results[1] in (200,409))
            check("resolve replay",request("PATCH",f"/api/admin/road-issues/{issue}",{"reason":"fixed"},admin,"resolve")[0]==200)
            check("resolved hidden",request("GET",f"/api/reports/{report}")[0]==404 and request("GET","/api/reports/map")[1]==[])
            check("resolved retained",sql(f"SELECT status FROM road_issues WHERE id='{issue}'")=="Resolved")
            pending_inbox=request("GET","/api/notifications",token=third)[1]
            check("unanswered request invalid after candidate resolved",any(n["kind"]=="match-request" and
                  n["payload"].get("submissionId")==pending and n["invalid"] for n in pending_inbox))
            fresh=submitted(owner,11)
            st,new=request("POST",f"/api/admin/submissions/{fresh}/approve",{"mediaVersion": 1, "reason":"privacy checked"},admin,"new-issue")
            check("new occurrence separate",st==200 and new["roadIssueId"]!=issue)
            check("new density excludes resolved",request("GET",f"/api/reports/{new['reportId']}")[1]["density"]==1)
            check("resolved crop hidden",request("GET",f"/api/media/crops/{crop_id}")[0]==404)
            # Synthetic second active issue at the exact same point verifies distinct issue density.
            second_issue,second_report=str(uuid.uuid4()),str(uuid.uuid4())
            sql(f"INSERT INTO road_issues(id,location) SELECT '{second_issue}',location FROM road_issues WHERE id='{new['roadIssueId']}'; "
                f"INSERT INTO reports(id,road_issue_id,version,visibility,location,safe_media_asset_id,published_at) "
                f"SELECT '{second_report}','{second_issue}',1,'public',location,safe_media_asset_id,now() FROM reports WHERE id='{new['reportId']}'")
            check("density counts distinct active issues",request("GET",f"/api/reports/{new['reportId']}")[1]["density"]==2 and
                  request("GET",f"/api/reports/{second_report}")[1]["density"]==2)
            check("audit written",int(sql("SELECT count(*) FROM audit_logs WHERE actor_user_id IS NOT NULL"))>=6)
            # A decision that archives a RoadIssue must release every other submission linked to it.
            def approve(sub,key): return request("POST",f"/api/admin/submissions/{sub}/approve",{"mediaVersion": 1, "reason":"privacy checked"},admin,key)
            def inbox(token): return request("GET","/api/notifications",token=token)[1]
            def confirm(token,target,lat): return request("POST",f"/api/road-issues/{target}/confirmations",{"latitude":lat,"longitude":30.1,
                "accuracyMeters":5,"measuredAt":datetime.now(timezone.utc).isoformat(),"locationSource":"gps"},token,uuid.uuid4().hex)[0]
            def link_to(token,sub,target):
                listed=request("GET",f"/api/submissions/{sub}/matches",token=token)[1]
                return request("POST",f"/api/submissions/{sub}/match-decision",{"candidateListVersion":listed["candidateListVersion"],
                    "decisionKind":"selected","selectedRoadIssueId":target},token,uuid.uuid4().hex)[0]
            def returned(token,sub): return sum(n["payload"].get("outcome")=="ReturnedToReview" and n["payload"]["submissionId"]==sub for n in inbox(token))
            state="SELECT publication_status||':'||match_status||':'||(linked_road_issue_id IS NULL) FROM submissions WHERE id='%s'"
            for index,kind in enumerate(("reject","request_rephoto","unlink_issue")):
                lat=42.1+index
                creator=submitted(owner,20+index*3,lat,30.1)
                shared=approve(creator,f"shared-{kind}")[1]
                first=submitted(other,21+index*3,lat,30.1); second=submitted(third,22+index*3,lat,30.1)
                check(kind+" setup links",link_to(other,first,shared["roadIssueId"])==200 and link_to(third,second,shared["roadIssueId"])==200)
                check(kind+" setup published link",approve(first,f"first-{kind}")[0]==200)
                check(kind+" setup independent",confirm(other,shared["roadIssueId"],lat)==200)
                body={"type":kind,"reason":"creator only reason"}
                check(kind+" creator and replay",decision(creator,body,f"creator-{kind}")[0]==200 and decision(creator,body,f"creator-{kind}")[0]==200)
                check(kind+" shared issue hidden",request("GET",f"/api/reports/{shared['reportId']}")[0]==404)
                check(kind+" linked released",sql(state%first)==sql(state%second)=="Review:NotChecked:true")
                check(kind+" released crop private",sql(f"SELECT count(*) FROM media_assets WHERE submission_id='{first}' AND visibility='public-approved'")=="0")
                check(kind+" owners notified once",returned(other,first)==1 and returned(third,second)==1)
                check(kind+" reason not sent to others","creator only reason" not in json.dumps(inbox(other)+inbox(third)))
                check(kind+" release audited",sql(f"SELECT count(*) FROM audit_logs WHERE entity_id='{first}' AND action='linked_issue_archived'")=="1")
                check(kind+" independent evidence kept",sql(f"SELECT count(*) FROM observations WHERE road_issue_id='{shared['roadIssueId']}'")=="1")
                st,again=approve(first,f"again-{kind}")
                check(kind+" pothole returns on approval",st==200 and again["roadIssueId"]!=shared["roadIssueId"] and
                      request("GET",f"/api/reports/{again['reportId']}")[1]["confirmingUsers"]==1)
                check(kind+" second approval recorded",sql(f"SELECT count(*) FROM audit_logs WHERE entity_id='{first}' AND action LIKE 'approve-%'")=="2" and
                      sum(n["payload"].get("roadIssueId")==again["roadIssueId"] for n in inbox(other))==1)
                check(kind+" next one is asked to match",approve(second,f"second-{kind}")[0]==409 and
                      link_to(third,second,again["roadIssueId"])==200 and approve(second,f"second-ok-{kind}")[0]==200 and
                      request("GET",f"/api/reports/{again['reportId']}")[1]["confirmingUsers"]==2)
            # The first report's old observation survives when its owner also confirmed independently; publishing again must still work.
            solo=submitted(owner,40,46.1,30.1); old=approve(solo,"solo-one")[1]
            check("solo independent",confirm(owner,old["roadIssueId"],46.1)==200)
            check("solo unlink",decision(solo,{"type":"unlink_issue","reason":"separate"})[0]==200)
            st,body=approve(solo,"solo-two")
            if st==409: # the shown list changed, so the owner first confirms the empty list (ADR-008)
                check("solo empty list confirmed",request("POST",f"/api/submissions/{solo}/match-decision",
                    {"candidateListVersion":body["candidateListVersion"],"decisionKind":"none"},owner,"solo-none")[0]==200)
                st,body=approve(solo,"solo-three")
            check("solo published again",st==200)
            # ADR-009: an approval must never publish a photo version the admin has not seen.
            swapped=submitted(owner,50,47.1,30.1)
            check("approval needs reviewed version",request("POST",f"/api/admin/submissions/{swapped}/approve",{"reason":"x"},admin,"no-version")[0]==400)
            check("swap retake requested",decision(swapped,{"type":"request_rephoto","reason":"blurred"})[0]==200)
            check("swap new photo",upload(owner,51,sub=swapped)[0]==202)
            wait(lambda: sql(f"SELECT processing_status FROM submissions WHERE id='{swapped}' AND current_media_version=2")=="Succeeded","swap analysis")
            st,body=approve(swapped,"swap-old")
            check("unseen photo not published",st==409 and body["errorCode"]=="media_changed" and
                  sql(f"SELECT publication_status||':'||(SELECT count(*) FROM media_assets m WHERE m.submission_id=s.id AND m.visibility='public-approved') FROM submissions s WHERE id='{swapped}'")=="Review:0")
            check("seen photo published",request("POST",f"/api/admin/submissions/{swapped}/approve",{"reason":"seen","mediaVersion":2},admin,"swap-new")[0]==200)
            # Approving the current photo closes an open retake request; a late upload must not unpublish it.
            for kind in ("new","linked"):
                lat=48.1 if kind=="new" else 49.1
                if kind=="linked":
                    target=approve(submitted(owner,60,lat,30.1),"late-target")[1]
                late=submitted(other,61,lat,30.1)
                check(kind+" late retake requested",decision(late,{"type":"request_rephoto","reason":"blurred"})[0]==200)
                if kind=="linked":
                    listed=request("GET",f"/api/admin/submissions/{late}",token=admin)[1]
                    # Linking closes the request itself, so reopen it to reach the linked approval path.
                    check("linked late link",decision(late,{"type":"link_issue","reason":"same","targetRoadIssueId":target["roadIssueId"],
                        "candidateListVersion":listed["candidateListVersion"]})[0]==200)
                    sql(f"UPDATE submissions SET rephoto_requested=true WHERE id='{late}'")
                check(kind+" late approved",approve(late,"late-"+kind)[0]==200)
                check(kind+" late upload refused",upload(other,62,sub=late)[0]==409)
                check(kind+" late stays published",sql(f"SELECT publication_status||':'||rephoto_requested||':'||current_media_version FROM submissions WHERE id='{late}'")=="Published:false:1")
            # G09-P02 findings F01-F05.
            def approve_version(sub,version,key,reason="seen"): return request("POST",f"/api/admin/submissions/{sub}/approve",
                {"reason":reason,"mediaVersion":version},admin,key)
            def retakes(token,sub): return [n["invalid"] for n in inbox(token) if n["kind"]=="retake-request" and n["payload"]["submissionId"]==sub]
            def settled(sub,version): return lambda: sql(f"SELECT processing_status FROM submissions WHERE id='{sub}' AND current_media_version={version}")=="Succeeded"
            base_sub=submitted(owner,70,50.1,30.1); base_issue=approve(base_sub,"f-base")[1]
            again=submitted(other,71,50.1,30.1)
            check("F01 first photo has candidates",sql(f"SELECT match_status||':'||candidate_list_version FROM submissions WHERE id='{again}'")=="AwaitingUser:1")
            check("F05 request sent",decision(again,{"type":"request_rephoto","reason":"blurred"})[0]==200)
            check("F05 open request valid",retakes(other,again)==[False])
            check("F01 second photo",upload(other,72,sub=again)[0]==202)
            check("F05 used request invalid",retakes(other,again)==[True])
            wait(settled(again,2),"F01 second analysis")
            check("F01 new list for second photo",sql(f"SELECT match_status||':'||candidate_list_version FROM submissions WHERE id='{again}'")=="AwaitingUser:2")
            check("F01 second list answerable",link_to(other,again,base_issue["roadIssueId"])==200 and approve_version(again,2,"f01-ok")[0]==200)
            # Second photo analysed without neighbours, a neighbour appears before the approval.
            lone=submitted(other,73,51.1,30.1); first_near=submitted(owner,74,51.1,30.1)
            check("F01 neighbour",approve(first_near,"f01-near")[0]==200)
            check("F01 stale approval refreshes",approve(lone,"f01-stale")[0]==409)
            check("F01 later retake",decision(lone,{"type":"request_rephoto","reason":"blurred"})[0]==200)
            check("F01 neighbour removed",decision(first_near,{"type":"reject","reason":"x"})[0]==200)
            check("F01 later photo",upload(other,75,sub=lone)[0]==202)
            wait(settled(lone,2),"F01 later analysis")
            second_near=submitted(owner,76,51.1,30.1)
            check("F01 later neighbour",approve(second_near,"f01-near-2")[0]==200)
            st,body=approve_version(lone,2,"f01-late")
            check("F01 approval gate builds next list",st==409 and body["errorCode"]=="candidates_changed" and body["candidateListVersion"]==2)
            check("F05 approval closes request",decision(second_near,{"type":"request_rephoto","reason":"blurred"})[0]==200 and
                  approve(second_near,"f05-close")[0]==200 and retakes(owner,second_near)==[True])
            # F04: the key is bound to the reviewed content.
            check("F04 same request replays",approve_version(again,2,"f01-ok")[1].get("replayed") is True)
            check("F04 other version conflicts",approve_version(again,99,"f01-ok")[0]==409)
            check("F04 other reason conflicts",approve_version(again,2,"f01-ok","changed")[1].get("errorCode")=="idempotency_conflict")
            # F03: the published history of a resolved issue is locked; an unpublished linked submission can still be decided.
            waiting=submitted(third,77,50.1,30.1)
            check("F03 waiting linked",link_to(third,waiting,base_issue["roadIssueId"])==200)
            check("F03 resolve",request("PATCH",f"/api/admin/road-issues/{base_issue['roadIssueId']}",{"reason":"fixed"},admin,"f03-resolve")[0]==200)
            history=f"SELECT ri.status,ST_AsText(ri.location::geometry),ST_AsText(r.location::geometry),r.visibility,(SELECT count(*) FROM observations o WHERE o.road_issue_id=ri.id AND o.user_id<>(SELECT owner_user_id FROM submissions WHERE id='{waiting}')) FROM road_issues ri JOIN reports r ON r.road_issue_id=ri.id WHERE ri.id='{base_issue['roadIssueId']}'"
            saved=sql(history)
            for kind,extra in (("adjust_location",{"latitude":50.9,"longitude":30.9}),("unlink_issue",{}),("reject",{}),("request_rephoto",{})):
                for locked in (base_sub,again):
                    st,body=decision(locked,{"type":kind,"reason":"x",**extra})
                    check("F03 "+kind+" locked",st==409 and body["errorCode"]=="issue_resolved")
            check("F03 detail reports resolved",request("GET",f"/api/admin/submissions/{base_sub}",token=admin)[1]["caseStatus"]=="Resolved")
            check("F03 unpublished can leave",decision(waiting,{"type":"unlink_issue","reason":"new pothole"})[0]==200)
            check("F03 history unchanged",sql(history)==saved and saved.startswith("Resolved"))
            # F02: an expired lease of an old photo or of a decided submission must not change the current state.
            turned_down=submitted(owner,78,52.1,30.1); check("F02 reject",decision(turned_down,{"type":"reject","reason":"x"})[0]==200)
            retry=submitted(owner,79,53.1,30.1); check("F02 reject retry",decision(retry,{"type":"reject","reason":"x"})[0]==200)
            state_sql="SELECT string_agg(processing_status||publication_status||match_status||current_media_version,',' ORDER BY id) FROM submissions WHERE id IN ('%s','%s')"%(again,turned_down)
            before_state=sql(state_sql)
            for sub,bound in ((again,"attempt"),(turned_down,"attempt"),(retry,"attempt+1")):
                worker_process.kill(); worker_process.wait()
                sql(f"UPDATE jobs SET status='Processing',lease_owner='lost',lease_expires_at=now()-interval '1 minute',finished_at=NULL,max_attempts={bound} WHERE submission_id='{sub}' AND media_version=1 AND job_kind='analyze'")
                worker_process=launch(worker)
                wait(lambda: sql(f"SELECT count(*) FROM jobs WHERE submission_id='{sub}' AND media_version=1 AND status IN ('Processing','Queued')")=="0","F02 lease reclaimed")
            check("F02 current state kept",sql(state_sql)==before_state)
            # F06: same photo version, but the submission already left the analysis; a real interruption still goes to review.
            live=submitted(owner,80,54.1,30.1); check("F06 published",approve(live,"f06-live")[0]==200)
            asked=submitted(owner,81,55.1,30.1); check("F06 retake",decision(asked,{"type":"request_rephoto","reason":"x"})[0]==200)
            broken=submitted(owner,82,56.1,30.1)
            sql(f"UPDATE submissions SET processing_status='Processing',publication_status='Pending',match_status='NotChecked' WHERE id='{broken}'")
            one="SELECT processing_status||'|'||publication_status||'|'||match_status||'|'||rephoto_requested FROM submissions WHERE id='%s'"
            for sub,expected in ((live,sql(one%live)),(asked,sql(one%asked)),(broken,"Failed|Review|ManualReview|false")):
                worker_process.kill(); worker_process.wait()
                sql(f"UPDATE jobs SET status='Processing',lease_owner='lost',lease_expires_at=now()-interval '1 minute',finished_at=NULL,max_attempts=attempt WHERE submission_id='{sub}' AND job_kind='analyze'")
                worker_process=launch(worker)
                wait(lambda: sql(f"SELECT status FROM jobs WHERE submission_id='{sub}' AND job_kind='analyze'")=="Failed","F06 lease reclaimed")
                check("F06 expired lease result "+expected,sql(one%sub)==expected)
            # F08: closing and reopening a request leaves only the newest one answerable.
            check("F08 reopen",decision(asked,{"type":"reject","reason":"x"})[0]==200 and decision(asked,{"type":"request_rephoto","reason":"again"})[0]==200)
            check("F08 only newest request valid",retakes(owner,asked)==[False,True])
            # F07: an approval stored without its content cannot prove that a repeat is the same request.
            sql("UPDATE review_actions SET request_hash=NULL WHERE idempotency_key='f06-live'")
            check("F07 unknown content conflicts",approve_version(live,99,"f06-live","other")[1].get("errorCode")=="idempotency_conflict")
            check("F02 retry keeps rejection",sql(f"SELECT publication_status FROM submissions WHERE id='{retry}'")=="Rejected")
            check("F02 no false notification","lease_expired_review" not in json.dumps(inbox(owner)+inbox(other)))
            print(f"G09_RESULT {checks}/{checks}",flush=True)
            for p in processes: p.terminate()
            for p in processes: p.wait(timeout=10)
            processes.clear()
            log.close()
    finally:
        gate_release.set()
        for p in processes:
            p.kill()
            p.wait()
        if server: server.shutdown(); server.server_close()
        subprocess.run(["dropdb","-h","localhost","--if-exists",db],check=False)

if __name__=="__main__": main()
