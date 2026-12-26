import 'dart:async';
import 'dart:convert';
import 'dart:typed_data';

import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:image_picker/image_picker.dart';
import 'package:latlong2/latlong.dart';
import 'package:sawflaw/app.dart';
import 'package:sawflaw/core/api/admin_api.dart';
import 'package:sawflaw/core/api/friendly_http_client.dart';
import 'package:sawflaw/core/api/sawflaw_api_client.dart';
import 'package:sawflaw/core/services/sawflaw_report_draft.dart';
import 'package:sawflaw/core/widgets/sawflaw_map.dart';
import 'package:sawflaw/features/screens/sawflaw_screens.dart';

import 'sawflaw_navigation_test.dart' show FakeSawFlawApi, FakePhotoPicker;

class _AdminApi extends FakeSawFlawApi implements AdminSawFlawApi {
  _AdminApi({required super.signedIn, this.admin = true});
  bool admin;
  int version = 1;
  bool conflict = false;
  final writes = <(String, int, String, String)>[];
  @override
  Future<bool> hasAdminSession() async => signedIn && admin;
  @override
  Future<List<AdminReviewItem>> getReviewQueue(int page) async => [
    AdminReviewItem('12345678-abcd', 'Review', version, 'test@example.test'),
  ];
  @override
  Future<AdminReviewDetail> getReviewDetail(String id) async =>
      AdminReviewDetail(
        AdminReviewItem(id, 'Review', version, 'test@example.test'),
        'Succeeded',
        'NoCandidate',
        41,
        29,
        '/image',
        '/crop',
        const [AdminDetection(10, 10, 20, 20, .91, true)],
      );
  @override
  Future<Uint8List> getReviewMedia(String path) async => base64Decode(
    'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII=',
  );
  @override
  Future<void> approveReview(
    String id,
    int mediaVersion,
    String reason,
    String key,
  ) async {
    writes.add(('approve', mediaVersion, reason, key));
    if (conflict) {
      conflict = false;
      version++;
      throw const SawFlawApiException('media_changed', statusCode: 409);
    }
  }

  @override
  Future<void> decideReview(
    String id,
    String type,
    String reason,
    String key,
  ) async {
    writes.add((type, version, reason, key));
  }
}

// 40x20 pixels with EXIF orientation 6. The orientation is the byte at
// [_orientationOffset], so tests can derive the other cases.
const _orientationOffset = 49;
const _rotatedJpeg =
    '/9j/4AAQSkZJRgABAQAAAQABAAD/4QAiRXhpZgAATU0AKgAAAAgAAQESAAMAAAABAAYAAAAA'
    'AAD/2wBDABsSFBcUERsXFhceHBsgKEIrKCUlKFE6PTBCYFVlZF9VXVtqeJmBanGQc1tdhbWG'
    'kJ6jq62rZ4C8ybqmx5moq6T/2wBDARweHigjKE4rK06kbl1upKSkpKSkpKSkpKSkpKSkpKSk'
    'pKSkpKSkpKSkpKSkpKSkpKSkpKSkpKSkpKSkpKSkpKT/wAARCAAUACgDASIAAhEBAxEB/8QA'
    'FQABAQAAAAAAAAAAAAAAAAAAAAT/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/8QAFAEBAAAAAAAA'
    'AAAAAAAAAAAAAP/EABQRAQAAAAAAAAAAAAAAAAAAAAD/2gAMAwEAAhEDEQA/AJAAAAAAAAAA'
    'AAf/2Q==';

class _RotatedPhotoApi extends _AdminApi {
  _RotatedPhotoApi(this.orientation) : super(signedIn: true);
  final int orientation;
  @override
  Future<Uint8List> getReviewMedia(String path) async =>
      base64Decode(_rotatedJpeg)..[_orientationOffset] = orientation;
}

class _InboxApi extends FakeSawFlawApi {
  _InboxApi() : super(signedIn: true);
  List<InboxNotification> items = [];
  @override
  Future<List<InboxNotification>> getNotifications() async => items;
}

class _Store implements AccessTokenStore {
  String? token;
  DateTime? expiry;
  @override
  Future<String?> readToken() async => token;
  @override
  Future<DateTime?> readExpiry() async => expiry;
  @override
  Future<void> clear() async {
    token = null;
    expiry = null;
  }

  @override
  Future<void> write(String token, DateTime expiresAt) async {
    this.token = token;
    expiry = expiresAt;
  }
}

void main() {
  testWidgets('U01/U02 tabs preserve state, bar stays fixed, map owns swipes', (
    t,
  ) async {
    await t.binding.setSurfaceSize(const Size(393, 852));
    addTearDown(() => t.binding.setSurfaceSize(null));
    await t.pumpWidget(SawFlawApp(api: FakeSawFlawApi()));
    await t.pumpAndSettle();
    final bar = find.byKey(const ValueKey('tab-profile'));
    final position = t.getTopLeft(bar);
    await t.drag(
      find.text('Yakınındaki yol bildirimleri'),
      const Offset(-250, 0),
    );
    await t.pumpAndSettle();
    expect(find.text('Aktif çukurlar'), findsWidgets);
    expect(t.getTopLeft(bar), position);
    await t.drag(find.byType(SawFlawMap).first, const Offset(-200, 0));
    await t.pumpAndSettle();
    expect(find.text('Aktif çukurlar'), findsWidgets);
    await t.tap(bar);
    await t.pumpAndSettle();
    await t.tap(find.byKey(const ValueKey('tab-map')));
    await t.pumpAndSettle();
    expect(find.byType(MapScreen), findsOneWidget);
    expect(find.byType(SawFlawTabShell), findsOneWidget);
  });

  testWidgets('U03 password visibility toggles for login and registration', (
    t,
  ) async {
    for (final signUp in [false, true]) {
      await t.pumpWidget(SawFlawApp(api: FakeSawFlawApi()));
      // Use the same app dependency scope for both forms.
      await t.pumpWidget(MaterialApp(home: AuthScreen(signUp: signUp)));
      await t.pumpAndSettle();
      final field = find.widgetWithText(TextField, '••••••••');
      expect(t.widget<TextField>(field).obscureText, isTrue);
      await t.tap(find.byTooltip('Şifreyi göster'));
      await t.pump();
      expect(t.widget<TextField>(field).obscureText, isFalse);
      await t.tap(find.byTooltip('Şifreyi gizle'));
      await t.pump();
      expect(t.widget<TextField>(field).obscureText, isTrue);
    }
  });

  testWidgets(
    'U04/U05 admin queue, conflict requires renewed privacy and version',
    (t) async {
      final api = _AdminApi(signedIn: true)..conflict = true;
      await t.binding.setSurfaceSize(const Size(393, 1000));
      addTearDown(() => t.binding.setSurfaceSize(null));
      await t.pumpWidget(SawFlawApp(api: api));
      await t.pumpAndSettle();
      await t.tap(find.byKey(const ValueKey('tab-admin')));
      await t.pumpAndSettle();
      await t.tap(find.textContaining('Başvuru #'));
      await t.pumpAndSettle();
      await t.ensureVisible(find.byType(CheckboxListTile));
      await t.tap(find.byType(CheckboxListTile));
      await t.enterText(find.byType(TextField), 'Gizlilik kontrol edildi');
      await t.ensureVisible(find.text('Kararı gönder'));
      await t.tap(find.text('Kararı gönder'));
      await t.pumpAndSettle();
      expect(api.writes.single.$2, 1);
      expect(
        t.widget<CheckboxListTile>(find.byType(CheckboxListTile)).value,
        isFalse,
      );
      expect(find.textContaining('Güncel fotoğrafı yeniden'), findsOneWidget);
      await t.ensureVisible(find.byType(CheckboxListTile));
      await t.tap(find.byType(CheckboxListTile));
      await t.ensureVisible(find.text('Kararı gönder'));
      await t.tap(find.text('Kararı gönder'));
      await t.pumpAndSettle();
      expect(api.writes.last.$2, 2);
      expect(api.writes.first.$4, isNot(api.writes.last.$4));
      for (final action in ['Reddet', 'Yeni fotoğraf iste']) {
        await t.tap(find.textContaining('Başvuru #'));
        await t.pumpAndSettle();
        await t.ensureVisible(find.text(action));
        await t.tap(find.text(action));
        await t.enterText(find.byType(TextField), 'İnceleme gerekçesi');
        await t.ensureVisible(find.text('Kararı gönder'));
        await t.tap(find.text('Kararı gönder'));
        await t.pumpAndSettle();
      }
      expect(api.writes.map((w) => w.$1), [
        'approve',
        'approve',
        'reject',
        'request_rephoto',
      ]);
    },
  );

  testWidgets('returning to a tab or the app loads new notifications', (
    t,
  ) async {
    final api = _InboxApi();
    final dot = find.byKey(const ValueKey('home-unread'));
    await t.pumpWidget(SawFlawApp(api: api));
    await t.pumpAndSettle();
    expect(dot, findsNothing);

    await t.tap(find.byKey(const ValueKey('tab-history')));
    await t.pumpAndSettle();
    api.items = [
      const InboxNotification('n1', 'analysis-result', {}, false, null),
    ];
    await t.tap(find.byKey(const ValueKey('tab-home')));
    await t.pumpAndSettle();
    expect(dot, findsOneWidget);

    api.items = [];
    t.binding.handleAppLifecycleStateChanged(AppLifecycleState.paused);
    t.binding.handleAppLifecycleStateChanged(AppLifecycleState.resumed);
    await t.pumpAndSettle();
    expect(dot, findsNothing);
  });

  test('network failures become short Turkish messages', () async {
    Future<String> failure(Future<http.Response> Function() answer) async {
      final client = FriendlyHttpClient(
        MockClient((_) => answer()),
        requestTimeout: const Duration(milliseconds: 20),
      );
      try {
        await client.get(Uri.parse('https://example.test'));
        return 'ok';
      } catch (error) {
        return '$error';
      }
    }

    expect(await failure(() async => http.Response('', 200)), 'ok');
    expect(
      await failure(() => throw http.ClientException('Connection refused')),
      startsWith('Sunucuya bağlanılamadı'),
    );
    expect(
      await failure(() => Completer<http.Response>().future),
      startsWith('Sunucu zamanında yanıt vermedi'),
    );
  });

  testWidgets('sign-in offers test accounts only when configured', (t) async {
    const accounts = TestAccounts(
      userEmail: 'user@example.test',
      adminEmail: 'admin@example.test',
      password: 'example-password',
    );
    Future<void> open(Widget screen) async {
      await t.pumpWidget(const SizedBox());
      await t.pumpWidget(MaterialApp(home: screen));
      await t.pumpAndSettle();
    }

    await open(const AuthScreen(signUp: false));
    expect(find.text('Test hesabı seç'), findsNothing);
    await open(const AuthScreen(signUp: true, testAccounts: accounts));
    expect(find.text('Test hesabı seç'), findsNothing);

    await open(const AuthScreen(signUp: false, testAccounts: accounts));
    for (final (label, email) in accounts.choices) {
      await t.tap(find.widgetWithText(ActionChip, label));
      await t.pump();
      final fields = t.widgetList<TextField>(find.byType(TextField)).toList();
      expect(fields.first.controller!.text, email);
      expect(fields.last.controller!.text, accounts.password);
      expect(fields.last.obscureText, isTrue);
    }
  });

  for (final (orientation, shown) in const [
    (1, Size(40, 20)),
    (3, Size(40, 20)),
    (6, Size(20, 40)),
    (8, Size(20, 40)),
  ]) {
    testWidgets('admin review draws boxes on EXIF orientation $orientation', (
      t,
    ) async {
      await t.pumpWidget(SawFlawApp(api: _RotatedPhotoApi(orientation)));
      await t.pumpAndSettle();
      await t.tap(find.byKey(const ValueKey('tab-admin')));
      await t.pumpAndSettle();
      await t.tap(find.textContaining('Başvuru #'));
      await t.pumpAndSettle();
      final canvas = find.byWidgetPredicate(
        (w) =>
            w is CustomPaint &&
            w.foregroundPainter.runtimeType.toString() == '_DetectionPainter',
      );
      final photo = find.descendant(of: canvas, matching: find.byType(Image));
      await t.runAsync(
        () => precacheImage(t.widget<Image>(photo).image, t.element(photo)),
      );
      await t.pumpAndSettle();
      expect(t.getSize(canvas), shown);
      expect(
        t.renderObject(canvas),
        paints..rect(rect: const Rect.fromLTWH(10, 10, 20, 20)),
      );
    });
  }

  testWidgets('U04 non-admin and sign-out hide management', (t) async {
    final api = _AdminApi(signedIn: true, admin: false);
    await t.pumpWidget(SawFlawApp(api: api));
    await t.pumpAndSettle();
    expect(find.byKey(const ValueKey('tab-admin')), findsNothing);
    api.admin = true;
    await t.pumpWidget(const SizedBox());
    await t.pumpWidget(SawFlawApp(api: api));
    await t.pumpAndSettle();
    expect(find.byKey(const ValueKey('tab-admin')), findsOneWidget);
    await t.tap(find.byKey(const ValueKey('tab-profile')));
    await t.pumpAndSettle();
    await t.ensureVisible(find.text('Oturumu kapat'));
    await t.tap(find.text('Oturumu kapat'));
    await t.pumpAndSettle();
    expect(find.byKey(const ValueKey('tab-admin')), findsNothing);
  });

  test(
    'U06 reads synthetic GPS EXIF, confirms as exif or moves to pin',
    () async {
      final bytes = base64Decode(
        '/9j/4QCIRXhpZgAASUkqAAgAAAABACWIBAABAAAAGgAAAAAAAAAEAAEAAgACAAAATgAAAAIABQADAAAAUAAAAAMAAgACAAAAVwAAAAQABQADAAAAaAAAAAAAAAApAAAAAQAAAAEAAAABAAAADAAAAAEAAAAdAAAAAQAAAAIAAAABAAAAGAAAAAEAAAD/2Q==',
      );
      final photo = XFile.fromData(bytes, name: 'synthetic.jpg');
      final point = await readPhotoLocation(photo);
      expect(point!.latitude, closeTo(41 + 1 / 60 + 12 / 3600, .00001));
      expect(point.longitude, closeTo(-(29 + 2 / 60 + 24 / 3600), .00001));
      final draft = SawFlawReportDraft(
        photoPicker: FakePhotoPicker(),
        photoLocationReader: (_) async => point,
      );
      await draft.pickPhoto(SawFlawPhotoSource.gallery);
      expect(draft.locationSource, 'exif');
      expect(draft.selectedPoint, point);
      draft.chooseManualPin(const LatLng(40, 28));
      expect(draft.locationSource, 'pin');
      expect(
        await readPhotoLocation(XFile.fromData(Uint8List.fromList([1, 2, 3]))),
        isNull,
      );
    },
  );

  test(
    'U05 admin HTTP sends version, reason, key and preserves server denial',
    () async {
      final store = _Store()
        ..token =
            'x.${base64Url.encode(utf8.encode('{"role":["user","admin"]}')).replaceAll('=', '')}.y'
        ..expiry = DateTime.now().add(const Duration(hours: 1));
      final requests = <http.Request>[];
      final client = SawFlawApiClient(
        config: const SawFlawConfig(apiBaseUrl: 'http://localhost'),
        tokenStore: store,
        httpClient: MockClient((request) async {
          requests.add(request);
          return http.Response('{"errorCode":"media_changed"}', 409);
        }),
      );
      expect(await client.hasAdminSession(), isTrue);
      await expectLater(
        client.approveReview('abc', 3, 'gerekçe', 'key'),
        throwsA(
          isA<SawFlawApiException>().having((e) => e.statusCode, 'status', 409),
        ),
      );
      expect(requests.single.headers['Idempotency-Key'], 'key');
      expect(jsonDecode(requests.single.body), {
        'reason': 'gerekçe',
        'mediaVersion': 3,
      });
    },
  );

  testWidgets('U07 main tabs and detail screens do not throw', (t) async {
    await t.pumpWidget(SawFlawApp(api: FakeSawFlawApi()));
    await t.pumpAndSettle();
    for (final tab in ['map', 'history', 'profile', 'home']) {
      await t.tap(find.byKey(ValueKey('tab-$tab')));
      await t.pumpAndSettle();
      expect(t.takeException(), isNull);
    }
  });
}
