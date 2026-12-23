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
        } finally {
          await dir.delete(recursive: true);
        }
      });
    },
    timeout: const Timeout(Duration(minutes: 5)),
  );
}
