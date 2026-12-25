import 'dart:convert';
import 'dart:io';
import 'dart:ui' as ui;

import 'package:flutter/material.dart';
import 'package:flutter/rendering.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:image/image.dart' as img;
import 'package:image_picker/image_picker.dart';
import 'package:integration_test/integration_test.dart';
import 'package:sawflaw/app.dart';
import 'package:sawflaw/core/api/sawflaw_api_client.dart';
import 'package:sawflaw/core/navigation/sawflaw_screen.dart';
import 'package:sawflaw/core/services/sawflaw_report_draft.dart';

class _MemorySession implements AccessTokenStore {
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

class _SyntheticPicker implements SawFlawPhotoPicker {
  _SyntheticPicker(this.file);
  final String file;
  @override
  Future<XFile?> pick(SawFlawPhotoSource source) async => XFile(file);
}

void main() {
  IntegrationTestWidgetsFlutterBinding.ensureInitialized();
  testWidgets(
    'U01–U07 gerçek API ile ekran akışları',
    (t) async {
      const base = String.fromEnvironment('SAWFLAW_API_BASE_URL');
      const password = String.fromEnvironment('SAWFLAW_TEST_PASSWORD');
      const capture = String.fromEnvironment('SAWFLAW_CAPTURE_URL');
      final captureKey = GlobalKey();
      expect(base, isNotEmpty);
      final config = SawFlawConfig(apiBaseUrl: base, tileUrlTemplate: '');
      final appApi = SawFlawApiClient(config: config);
      final external = SawFlawApiClient(
        config: config,
        tokenStore: _MemorySession(),
      );
      final suffix = DateTime.now().microsecondsSinceEpoch;
      final email = 'ui-user-$suffix@example.test';
      late Directory dir;
      late String photo;
      await t.runAsync(() async {
        if (capture.isNotEmpty) {
          final permission = await http.get(
            Uri.parse('$capture/_grant-location'),
          );
          expect(permission.statusCode, 200);
        }
        await appApi.signOut();
        await external.register(email, password);
        await external.signIn(email, password);
        dir = await Directory.systemTemp.createTemp('sawflaw-ui-synthetic-');
        final recorder = ui.PictureRecorder();
        final canvas = ui.Canvas(recorder);
        canvas.drawColor(const ui.Color(0xff747a80), ui.BlendMode.src);
        canvas.drawOval(
          const ui.Rect.fromLTWH(70, 65, 125, 70),
          ui.Paint()..color = const ui.Color(0xff30343a),
        );
        final image = await recorder.endRecording().toImage(256, 200);
        final png = await image.toByteData(format: ui.ImageByteFormat.png);
        image.dispose();
        final jpeg = img.encodeJpg(img.decodePng(png!.buffer.asUint8List())!);
        // Synthetic GPS EXIF, 41.02 N / 29.04 E, inserted into the generated JPEG.
        final exif = base64Decode(
          '/9j/4QCIRXhpZgAASUkqAAgAAAABACWIBAABAAAAGgAAAAAAAAAEAAEAAgACAAAATgAAAAIABQADAAAAUAAAAAMAAgACAAAARQAAAAQABQADAAAAaAAAAAAAAAApAAAAAQAAAAEAAAABAAAADAAAAAEAAAAdAAAAAQAAAAIAAAABAAAAGAAAAAEAAAD/2Q==',
        );
        photo = '${dir.path}/synthetic.jpg';
        await File(photo).writeAsBytes([
          0xff,
          0xd8,
          ...exif.sublist(2, exif.length - 2),
          ...jpeg.skip(2),
        ]);
      });

      Future<void> waitFor(Finder finder) async {
        for (int i = 0; i < 150; i++) {
          await t.pump(const Duration(milliseconds: 200));
          if (finder.evaluate().isNotEmpty) return;
        }
        fail('Ekran öğesi bulunamadı: $finder');
      }

      Future<void> tap(Finder finder) async {
        await waitFor(finder);
        await t.ensureVisible(finder.first);
        await t.pump(const Duration(milliseconds: 350));
        await t.tap(finder.first);
        await t.pump(const Duration(milliseconds: 350));
      }

      Future<void> shot(String name) async {
        if (capture.isEmpty) return;
        await t.pump(const Duration(milliseconds: 600));
        await t.runAsync(() async {
          final boundary =
              captureKey.currentContext!.findRenderObject()!
                  as RenderRepaintBoundary;
          final image = await boundary.toImage(pixelRatio: 2);
          final bytes = await image.toByteData(format: ui.ImageByteFormat.png);
          image.dispose();
          final response = await http.post(
            Uri.parse('$capture/$name'),
            headers: {'content-type': 'image/png'},
            body: bytes!.buffer.asUint8List(),
          );
          expect(response.statusCode, 200);
        });
      }

      void open(SawFlawScreen screen, [Object? args]) {
        t
            .state<NavigatorState>(find.byType(Navigator).first)
            .pushNamed(screen.route, arguments: args);
      }

      Future<void> login(String address) async {
        open(SawFlawScreen.signIn);
        await waitFor(find.text('Tekrar hoş geldin'));
        final fields = find.byType(TextField);
        await t.enterText(fields.at(0), address);
        await t.enterText(fields.at(1), password);
        await tap(find.byTooltip('Şifreyi göster'));
        await tap(find.text('Giriş yap'));
        await waitFor(find.byKey(const ValueKey('tab-home')));
      }

      Future<void> logout() async {
        await tap(find.byKey(const ValueKey('tab-profile')));
        await tap(find.text('Oturumu kapat'));
        await waitFor(find.text('Ziyaretçi'));
      }

      Future<void> upload() async {
        await tap(find.byKey(const ValueKey('tab-report')));
        await tap(find.text('Galeriden seç'));
        await tap(find.text('Fotoğrafı kullan'));
        await tap(find.text('Konumu Doğrula'));
        await waitFor(find.textContaining('Fotoğrafın konumu (EXIF)'));
        await shot('gallery-exif');
        await tap(find.byKey(const ValueKey('confirm-location')));
        await tap(find.text('Fotoğrafı gönder'));
        await waitFor(find.text('Fotoğrafın alındı'));
        await shot('upload-received');
        t
            .state<NavigatorState>(find.byType(Navigator).first)
            .popUntil((r) => r.isFirst);
        await t.pump(const Duration(milliseconds: 500));
      }

      Future<OwnedSubmission> latest() async {
        return (await external.getMySubmissions()).first;
      }

      Future<void> processed(String id) async {
        await t.runAsync(() async {
          for (int i = 0; i < 120; i++) {
            if ((await external.getMySubmission(id)).processingStatus ==
                'Succeeded') {
              return;
            }
            await Future<void>.delayed(const Duration(milliseconds: 400));
          }
          fail('Analiz zaman aşımı');
        });
      }

      try {
        await t.pumpWidget(
          RepaintBoundary(
            key: captureKey,
            child: SawFlawApp(
              api: appApi,
              draft: SawFlawReportDraft(photoPicker: _SyntheticPicker(photo)),
            ),
          ),
        );
        await waitFor(find.text('Yakınındaki yol bildirimleri'));
        await shot('home');
        await t.drag(
          find.text('Yakınındaki yol bildirimleri'),
          const Offset(-250, 0),
        );
        await waitFor(find.byKey(const ValueKey('tab-map')));
        await tap(find.byKey(const ValueKey('tab-map')));
        await shot('map');
        await login(email);
        expect(find.byKey(const ValueKey('tab-admin')), findsNothing);
        await t.runAsync(() async {
          try {
            await external.getReviewQueue(1);
            fail('Normal kullanıcı yönetici listesini okuyabildi');
          } on SawFlawApiException catch (e) {
            expect(e.statusCode, 403);
          }
        });
        await shot('user-tabs');
        await upload();
        final first = (await t.runAsync(latest))!;
        await processed(first.id);
        await logout();
        await login('ios-admin@example.test');
        await tap(find.byKey(const ValueKey('tab-admin')));
        await waitFor(find.textContaining('Başvuru #'));
        await shot('admin-queue');
        await tap(find.textContaining('Başvuru #'));
        await waitFor(find.byType(CheckboxListTile));
        await shot('admin-detail');
        await tap(find.byType(CheckboxListTile));
        await t.enterText(
          find.byType(TextField),
          'Sentetik kırpım kontrol edildi',
        );
        await tap(find.text('Kararı gönder'));
        await waitFor(find.byKey(const ValueKey('tab-admin')));
        await logout();
        await login(email);
        await logout();
        final secondEmail = 'ui-second-$suffix@example.test';
        await t.runAsync(() => external.register(secondEmail, password));
        await login(secondEmail);
        await t.runAsync(() => external.signIn(secondEmail, password));
        open(SawFlawScreen.nearbyIssues);
        await t.pump(const Duration(seconds: 3));
        await shot('nearby');
        await tap(find.text('Ben de gördüm'));
        await shot('confirm');
        await tap(find.text('Evet, aynı çukuru gördüm'));
        await waitFor(find.text('Gözlemin eklendi'));
        t
            .state<NavigatorState>(find.byType(Navigator).first)
            .popUntil((r) => r.isFirst);
        await t.pump(const Duration(milliseconds: 500));
        await upload();
        final second = (await t.runAsync(latest))!;
        await processed(second.id);
        open(SawFlawScreen.matchingDecision, second.id);
        await waitFor(find.text('Bu çukuru seç'));
        await shot('match');
        await tap(find.text('Bu çukuru seç'));
        await tap(find.text('Seçilen çukuru onayla'));
        await waitFor(find.byKey(const ValueKey('tab-home')));
        await logout();
        await login('ios-admin@example.test');
        await tap(find.byKey(const ValueKey('tab-admin')));
        await waitFor(find.textContaining('Başvuru #'));
        await tap(find.textContaining('Başvuru #'));
        await tap(find.text('Yeni fotoğraf iste'));
        await t.enterText(
          find.byType(TextField),
          'Sentetik yeniden fotoğraf isteği',
        );
        await shot('admin-retake');
        await tap(find.text('Kararı gönder'));
        await waitFor(find.byKey(const ValueKey('tab-admin')));
        await logout();
        await login(secondEmail);
        // Restart the widget tree while retaining the real secure session.
        await t.pumpWidget(const SizedBox());
        await t.pump(const Duration(milliseconds: 500));
        await t.pumpWidget(
          RepaintBoundary(
            key: captureKey,
            child: SawFlawApp(
              api: SawFlawApiClient(config: config),
              draft: SawFlawReportDraft(photoPicker: _SyntheticPicker(photo)),
            ),
          ),
        );
        await tap(find.byKey(const ValueKey('tab-history')));
        await waitFor(find.textContaining('Yeni fotoğraf'));
        await shot('inbox-reopened');
        open(SawFlawScreen.rephotoRequired, second.id);
        await tap(find.text('Galeriden seç'));
        await shot('retake');
        await tap(find.text('Yeni fotoğrafı gönder'));
        await waitFor(find.byKey(const ValueKey('tab-history')));
        await processed(second.id);
        open(SawFlawScreen.matchingDecision, second.id);
        await tap(find.text('Hiçbiri'));
        await waitFor(find.byKey(const ValueKey('tab-history')));
        await logout();
        await login('ios-admin@example.test');
        await tap(find.byKey(const ValueKey('tab-admin')));
        await tap(find.textContaining('Başvuru #'));
        await tap(find.text('Reddet'));
        await t.enterText(
          find.byType(TextField),
          'Sentetik başvuru reddedildi',
        );
        await shot('admin-reject');
        await tap(find.text('Kararı gönder'));
        await waitFor(find.byKey(const ValueKey('tab-admin')));
        await t.runAsync(() async {
          expect(
            (await external.getMySubmission(second.id)).publicationStatus,
            'Rejected',
          );
        });
      } finally {
        await t.runAsync(() async {
          await appApi.signOut();
          await dir.delete(recursive: true);
        });
      }
    },
    timeout: const Timeout(Duration(minutes: 12)),
  );
}
