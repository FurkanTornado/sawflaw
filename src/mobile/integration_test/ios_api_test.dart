import 'dart:convert';
import 'dart:io';
import 'dart:ui' as ui;

import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:image_picker/image_picker.dart';
import 'package:integration_test/integration_test.dart';
import 'package:sawflaw/core/api/sawflaw_api_client.dart';
import 'package:sawflaw/core/services/sawflaw_report_draft.dart';

class _Session implements AccessTokenStore {
  String? token;
  DateTime? expiry;
  @override
  Future<String?> readToken() async => token;
  @override
  Future<DateTime?> readExpiry() async => expiry;
  @override
  Future<void> write(String token, DateTime expiresAt) async {
    this.token = token;
    expiry = expiresAt;
  }

  @override
  Future<void> clear() async {
    token = null;
    expiry = null;
  }
}

void main() {
  IntegrationTestWidgetsFlutterBinding.ensureInitialized();
  testWidgets(
    'iOS real API: upload, matches, inbox, retake and GPS confirmation',
    (tester) async {
      await tester.runAsync(() async {
        const base = String.fromEnvironment('SAWFLAW_API_BASE_URL');
        const password = String.fromEnvironment('SAWFLAW_TEST_PASSWORD');
        expect(base, isNotEmpty);
        expect(password, isNotEmpty);
        final ownerStore = _Session(),
            otherStore = _Session(),
            adminStore = _Session();
        SawFlawApiClient client(_Session store) => SawFlawApiClient(
          config: const SawFlawConfig(apiBaseUrl: base, tileUrlTemplate: ''),
          tokenStore: store,
        );
        final owner = client(ownerStore),
            other = client(otherStore),
            admin = client(adminStore);
        final suffix = DateTime.now().microsecondsSinceEpoch;
        final email = 'ios-owner-$suffix@example.test',
            otherEmail = 'ios-other-$suffix@example.test';
        await owner.register(email, password);
        await owner.signIn(email, password);
        await other.register(otherEmail, password);
        await other.signIn(otherEmail, password);
        await admin.signIn('ios-admin@example.test', password);
        final keys = WriteKeys();
        Future<Map<String, dynamic>> adminPost(
          String path,
          Map<String, Object?> body, {
          bool patch = false,
        }) async {
          final headers = {
            'authorization': 'Bearer ${adminStore.token}',
            'content-type': 'application/json',
            'Idempotency-Key': keys.forOperation(path),
          };
          final response = patch
              ? await http.patch(
                  Uri.parse('$base$path'),
                  headers: headers,
                  body: jsonEncode(body),
                )
              : await http.post(
                  Uri.parse('$base$path'),
                  headers: headers,
                  body: jsonEncode(body),
                );
          expect(
            response.statusCode,
            200,
            reason: 'admin $path: ${response.body}',
          );
          return jsonDecode(response.body) as Map<String, dynamic>;
        }

        Future<void> waitFor(Future<bool> Function() condition) async {
          final deadline = DateTime.now().add(const Duration(seconds: 45));
          while (DateTime.now().isBefore(deadline)) {
            if (await condition()) return;
            await Future<void>.delayed(const Duration(milliseconds: 400));
          }
          fail('Analysis timed out');
        }

        final gps = await DeviceSawFlawLocationProvider().currentPosition();
        final measurement = GpsMeasurement(
          gps.latitude,
          gps.longitude,
          gps.accuracy,
          gps.timestamp,
        );
        final recorder = ui.PictureRecorder();
        final canvas = ui.Canvas(recorder);
        canvas.drawColor(const ui.Color(0xff708090), ui.BlendMode.src);
        final image = await recorder.endRecording().toImage(128, 128);
        final png = await image.toByteData(format: ui.ImageByteFormat.png);
        image.dispose();
        final dir = await Directory.systemTemp.createTemp(
          'sawflaw-ios-synthetic-',
        );
        try {
          final file = await File(
            '${dir.path}/synthetic.png',
          ).writeAsBytes(png!.buffer.asUint8List());
          final photo = XFile(file.path);
          Future<String> upload(SawFlawApiClient api, String key) async {
            final receipt = await api.uploadPhoto(
              photo: photo,
              idempotencyKey: key,
              captureSource: 'camera',
              locationSource: 'gps',
              latitude: gps.latitude,
              longitude: gps.longitude,
              accuracyMeters: gps.accuracy,
              measuredAt: gps.timestamp,
            );
            await waitFor(
              () async =>
                  (await api.getMySubmission(
                    receipt.submissionId,
                  )).processingStatus ==
                  'Succeeded',
            );
            return receipt.submissionId;
          }

          final first = await upload(owner, 'first-$suffix');
          final approved = await adminPost(
            '/api/admin/submissions/$first/approve',
            {'mediaVersion': 1, 'reason': 'synthetic privacy checked'},
          );
          final issue = approved['roadIssueId'] as String;
          final second = await upload(other, 'second-$suffix');
          final matches = await other.getMatches(second);
          expect(matches.candidates.map((c) => c.roadIssueId), contains(issue));
          await other.decideMatch(
            second,
            matches.version,
            issue,
            'select-$suffix',
          );
          final third = await upload(other, 'third-$suffix');
          final otherMatches = await other.getMatches(third);
          expect(otherMatches.candidates, isNotEmpty);
          await other.decideMatch(
            third,
            otherMatches.version,
            null,
            'none-$suffix',
          );
          final fourth = await upload(owner, 'fourth-$suffix');
          await adminPost('/api/admin/submissions/$fourth/decision', {
            'type': 'request_rephoto',
            'reason': 'synthetic retake',
          }, patch: true);
          final notifications = await owner.getNotifications();
          final retake = notifications.firstWhere(
            (n) => n.kind == 'retake-request' && n.submissionId == fourth,
          );
          await owner.readNotification(retake.id);
          await owner.uploadRephoto(fourth, photo, 'retake-$suffix');

          // AC-11: finish an old analysis after a replacement has been uploaded.
          const control = String.fromEnvironment('SAWFLAW_CHECK_URL');
          expect(
            (await http.get(Uri.parse('$control/_hold-next'))).statusCode,
            200,
          );
          late String raced;
          try {
            final receipt = await owner.uploadPhoto(
              photo: photo,
              idempotencyKey: 'retake-race-$suffix',
              captureSource: 'gallery',
              locationSource: 'pin',
              latitude: gps.latitude + .04,
              longitude: gps.longitude,
            );
            raced = receipt.submissionId;
            await waitFor(
              () async =>
                  (await http.get(
                    Uri.parse('$control/_hold-state'),
                  )).statusCode ==
                  200,
            );
            await adminPost('/api/admin/submissions/$raced/decision', {
              'type': 'request_rephoto',
              'reason': 'synthetic race retake',
            }, patch: true);
            await owner.uploadRephoto(raced, photo, 'retake-race-new-$suffix');
          } finally {
            await http.get(Uri.parse('$control/_release'));
          }
          await waitFor(
            () async =>
                (await owner.getMySubmission(raced)).processingStatus ==
                'Succeeded',
          );
          expect((await owner.getMySubmission(raced)).currentMediaVersion, 2);
          final detailResponse = await http.get(
            Uri.parse('$base/api/admin/submissions/$raced'),
            headers: {'authorization': 'Bearer ${adminStore.token}'},
          );
          expect(detailResponse.statusCode, 200);
          final detail =
              jsonDecode(detailResponse.body) as Map<String, dynamic>;
          final media = detail['mediaVersions'] as List;
          expect(media.map((m) => m['version']), containsAll([1, 2]));
          expect(
            (media.firstWhere((m) => m['version'] == 1)['analyses'] as List),
            isNotEmpty,
          );
          expect(
            (media.firstWhere((m) => m['version'] == 2)['analyses'] as List),
            isNotEmpty,
          );
          final inbox = await other.getNotifications();
          expect(inbox.any((n) => n.kind == 'match-request'), isTrue);
          final nearby = await other.getNearby(
            gps.latitude,
            gps.longitude,
            gps.accuracy,
            gps.timestamp,
          );
          expect(nearby.map((i) => i.roadIssueId), contains(issue));
          // A separate user confirms without a photo.
          final thirdStore = _Session();
          final thirdUser = client(thirdStore);
          final thirdEmail = 'ios-confirm-$suffix@example.test';
          await thirdUser.register(thirdEmail, password);
          await thirdUser.signIn(thirdEmail, password);
          final live = await DeviceSawFlawLocationProvider().currentPosition();
          await thirdUser.confirmIssue(
            issue,
            GpsMeasurement(
              live.latitude,
              live.longitude,
              live.accuracy,
              live.timestamp,
            ),
            'confirm-$suffix',
          );
          final report = await owner.getPublicReport(
            approved['reportId'] as String,
          );
          expect(report.confirmingUsers, greaterThanOrEqualTo(2));
          expect(report.density, greaterThanOrEqualTo(1));
          expect(measurement.accuracy.isFinite, isTrue);

          // AC-10: stale and distant measurements cannot add a contribution.
          for (final invalid in [
            GpsMeasurement(
              live.latitude,
              live.longitude,
              live.accuracy,
              DateTime.now().subtract(const Duration(days: 1)),
            ),
            GpsMeasurement(
              live.latitude + 1,
              live.longitude,
              live.accuracy,
              DateTime.now(),
            ),
          ]) {
            await expectLater(
              thirdUser.confirmIssue(
                issue,
                invalid,
                'invalid-$suffix-${invalid.latitude}',
              ),
              throwsA(
                isA<SawFlawApiException>().having(
                  (e) => e.statusCode,
                  'status',
                  422,
                ),
              ),
            );
          }

          // AC-05: the worker continues processing while a user leaves a match open.
          final waiting = await upload(other, 'waiting-$suffix');
          final old = await other.getMatches(waiting);
          expect(old.matchStatus, 'AwaitingUser');
          final queued = await Future.wait(
            List.generate(14, (i) => upload(owner, 'queue-$suffix-$i')),
          );
          expect(queued, hasLength(14));
          expect(
            (await other.getMySubmission(waiting)).matchStatus,
            'AwaitingUser',
          );
          const checkUrl = String.fromEnvironment('SAWFLAW_CHECK_URL');
          expect(checkUrl, isNotEmpty);
          final leaseCheck = await http.get(
            Uri.parse('$checkUrl/_check-waiting/$waiting'),
          );
          expect(
            leaseCheck.statusCode,
            200,
            reason: 'Bekleyen başvurunun etkin worker işi olmamalı.',
          );

          // AC-03 and AC-12: resolving the candidate invalidates the old decision.
          await adminPost('/api/admin/road-issues/$issue', {
            'reason': 'synthetic resolved',
          }, patch: true);
          await expectLater(
            other.decideMatch(waiting, old.version, issue, 'stale-$suffix'),
            throwsA(
              isA<SawFlawApiException>().having(
                (e) => e.statusCode,
                'status',
                409,
              ),
            ),
          );
          final refreshed = await other.getMatches(waiting);
          expect(refreshed.version, greaterThan(old.version));
          expect(refreshed.candidates, isEmpty);
          expect(refreshed.requiresEmptyConfirmation, isTrue);
          await other.decideMatch(
            waiting,
            refreshed.version,
            null,
            'empty-$suffix',
          );
          final replacement = await adminPost(
            '/api/admin/submissions/$waiting/approve',
            {'mediaVersion': 1, 'reason': 'synthetic new issue'},
          );
          expect(replacement['roadIssueId'], isNot(issue));
          final active = await owner.getPublicReports();
          expect(active.any((r) => r.roadIssueId == issue), isFalse);
          expect(
            active.any((r) => r.roadIssueId == replacement['roadIssueId']),
            isTrue,
          );

          // AC-02: three simultaneous submissions at a new point share one issue.
          final participants = [owner, other, thirdUser];
          final ids = await Future.wait(
            participants.asMap().entries.map((entry) async {
              final receipt = await entry.value.uploadPhoto(
                photo: photo,
                idempotencyKey: 'race-$suffix-${entry.key}',
                captureSource: 'gallery',
                locationSource: 'pin',
                latitude: gps.latitude + .02,
                longitude: gps.longitude,
              );
              await waitFor(
                () async =>
                    (await entry.value.getMySubmission(
                      receipt.submissionId,
                    )).processingStatus ==
                    'Succeeded',
              );
              return receipt.submissionId;
            }),
          );
          final outcomes = await Future.wait(
            ids.map((id) async {
              final response = await http.post(
                Uri.parse('$base/api/admin/submissions/$id/approve'),
                headers: {
                  'authorization': 'Bearer ${adminStore.token}',
                  'content-type': 'application/json',
                  'Idempotency-Key': 'race-approve-$id',
                },
                body: jsonEncode({
                  'mediaVersion': 1,
                  'reason': 'synthetic race',
                }),
              );
              return (
                response.statusCode,
                jsonDecode(response.body) as Map<String, dynamic>,
              );
            }),
          );
          expect(outcomes.where((o) => o.$1 == 200), hasLength(1));
          expect(outcomes.where((o) => o.$1 == 409), hasLength(2));
          final winner = outcomes.firstWhere((o) => o.$1 == 200).$2;
          final sharedIssue = winner['roadIssueId'] as String;
          for (var i = 0; i < ids.length; i++) {
            if (outcomes[i].$1 == 200) continue;
            final candidates = await participants[i].getMatches(ids[i]);
            expect(
              candidates.candidates.map((c) => c.roadIssueId),
              contains(sharedIssue),
            );
            await participants[i].decideMatch(
              ids[i],
              candidates.version,
              sharedIssue,
              'race-select-$suffix-$i',
            );
            await adminPost('/api/admin/submissions/${ids[i]}/approve', {
              'mediaVersion': 1,
              'reason': 'synthetic linked crop',
            });
          }
          final shared = await owner.getPublicReport(
            winner['reportId'] as String,
          );
          expect(shared.confirmingUsers, 3);
        } finally {
          await dir.delete(recursive: true);
        }
      });
    },
    timeout: const Timeout(Duration(minutes: 5)),
  );
}
