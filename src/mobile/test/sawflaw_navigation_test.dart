import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:geolocator/geolocator.dart';
import 'package:image_picker/image_picker.dart';
import 'package:latlong2/latlong.dart';
import 'package:sawflaw/app.dart';
import 'package:sawflaw/core/api/sawflaw_api_client.dart';
import 'package:sawflaw/core/navigation/sawflaw_screen.dart';
import 'package:sawflaw/core/services/sawflaw_report_draft.dart';
import 'package:sawflaw/core/theme/app_theme.dart';
import 'package:sawflaw/core/widgets/sawflaw_dependencies.dart';
import 'package:sawflaw/features/screens/sawflaw_screens.dart';

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();

  testWidgets(
    'photo reporting route selects a local photo, pin, then uploads',
    (tester) async {
      await tester.binding.setSurfaceSize(const Size(393, 852));
      final api = FakeSawFlawApi();
      await tester.pumpWidget(
        SawFlawApp(
          api: api,
          draft: SawFlawReportDraft(photoPicker: FakePhotoPicker()),
        ),
      );
      await tester.pumpAndSettle();

      expect(find.text('Yakınındaki yol bildirimleri'), findsOneWidget);
      await tester.tap(find.byKey(const ValueKey('tab-report')));
      await tester.pumpAndSettle();
      expect(find.text('Fotoğraf ekle'), findsOneWidget);

      await tester.tap(find.text('Kamera ile çek'));
      await tester.pumpAndSettle();
      expect(find.text('Fotoğrafı kontrol et'), findsOneWidget);

      await tester.tap(find.text('Fotoğrafı kullan'));
      await tester.pumpAndSettle();
      expect(find.text('Gönderimi hazırla'), findsOneWidget);

      await tester.ensureVisible(find.text('Konumu Doğrula'));
      await tester.tap(find.text('Konumu Doğrula'));
      await tester.pumpAndSettle();
      expect(find.text('Konum seç'), findsOneWidget);
      await tester.tap(find.byKey(const ValueKey('location-grid-pin')));
      await tester.pumpAndSettle();
      expect(find.textContaining('Elle seçilen pin'), findsOneWidget);

      await tester.ensureVisible(
        find.byKey(const ValueKey('confirm-location')),
      );
      await tester.tap(find.byKey(const ValueKey('confirm-location')));
      await tester.pumpAndSettle();
      expect(find.text('Gönderim özeti'), findsOneWidget);

      await tester.tap(find.text('Fotoğrafı gönder'));
      await tester.pumpAndSettle();
      expect(find.text('Fotoğrafın alındı'), findsOneWidget);
      expect(api.uploadCalled, isTrue);
      expect(api.uploadedLocationSource, 'pin');
      await tester.binding.setSurfaceSize(null);
    },
  );

  testWidgets('all Rev3 mobile frames have a Flutter page implementation', (
    tester,
  ) async {
    await tester.binding.setSurfaceSize(const Size(393, 852));
    final api = FakeSawFlawApi();
    final draft = SawFlawReportDraft(
      photoPicker: FakePhotoPicker(),
      locationProvider: FakeLocationProvider(),
    );
    for (final screen in SawFlawScreen.values) {
      await tester.pumpWidget(
        SawFlawDependencies(
          api: api,
          draft: draft,
          child: MaterialApp(
            theme: buildSawFlawTheme(),
            home: SawFlawScreenView(screen: screen),
          ),
        ),
      );
      await tester.pumpAndSettle();
      expect(
        find.byType(Scaffold),
        findsWidgets,
        reason: '${screen.label} should render a scaffold',
      );
      final exception = tester.takeException();
      expect(
        exception,
        isNull,
        reason: '${screen.label} should not throw while rendering',
      );
    }
    await tester.binding.setSurfaceSize(null);
  });

  testWidgets(
    'register screen calls the real registration interface and signs in',
    (tester) async {
      await tester.binding.setSurfaceSize(const Size(393, 852));
      final api = FakeSawFlawApi(signedIn: false);
      await tester.pumpWidget(
        SawFlawDependencies(
          api: api,
          draft: SawFlawReportDraft(photoPicker: FakePhotoPicker()),
          child: MaterialApp(
            theme: buildSawFlawTheme(),
            home: const AuthScreen(signUp: true),
          ),
        ),
      );
      await tester.enterText(
        find.widgetWithText(TextField, 'Adını yaz'),
        'Test Kullanıcı',
      );
      await tester.enterText(
        find.widgetWithText(TextField, 'ornek@eposta.com'),
        'test@example.com',
      );
      await tester.enterText(
        find.widgetWithText(TextField, '••••••••'),
        'very-secure-test-password',
      );
      await tester.tap(find.text('Hesap oluştur').last);
      await tester.pumpAndSettle();
      expect(api.registerCalled, isTrue);
      expect(api.signInCalled, isTrue);
      await tester.binding.setSurfaceSize(null);
    },
  );

  test(
    'gallery photo requires a manual pin and keeps a stable retry key',
    () async {
      final draft = SawFlawReportDraft(
        photoPicker: FakePhotoPicker(),
        locationProvider: FakeLocationProvider(),
      );
      await draft.pickPhoto(SawFlawPhotoSource.gallery);

      expect(draft.capturedAt, isNull);
      expect(draft.selectedPoint, isNull);
      await expectLater(
        draft.useDeviceLocation(),
        throwsA(isA<SawFlawLocationException>()),
      );

      draft.chooseManualPin(const LatLng(40.1, 29.0));
      final key = draft.idempotencyKey;
      expect(draft.isManualPin, isTrue);
      expect(draft.locationSource, 'pin');
      expect(draft.idempotencyKey, key);
      draft.chooseManualPin(const LatLng(40.2, 29.1));
      expect(draft.idempotencyKey, isNot(key));
    },
  );

  testWidgets('location button only moves the map for a gallery photo', (
    tester,
  ) async {
    await tester.binding.setSurfaceSize(const Size(393, 1000));
    addTearDown(() => tester.binding.setSurfaceSize(null));
    final draft = SawFlawReportDraft(
      photoPicker: FakePhotoPicker(),
      locationProvider: FixedLocationProvider(),
      photoLocationReader: (_) async => null,
    );
    await draft.pickPhoto(SawFlawPhotoSource.gallery);
    await tester.pumpWidget(
      SawFlawDependencies(
        api: FakeSawFlawApi(),
        draft: draft,
        child: const MaterialApp(home: LocationSelectScreen()),
      ),
    );
    await tester.pump();
    await tester.tap(find.byIcon(Icons.my_location));
    await tester.pump();
    await tester.pump();
    expect(draft.selectedPoint, isNull);
    expect(find.textContaining('Harita bulunduğun yerde'), findsOneWidget);

    await tester.tap(find.byKey(const ValueKey('location-grid-pin')));
    await tester.pump();
    expect(draft.selectedPoint!.latitude, closeTo(40.1, 0.001));
    expect(draft.selectedPoint!.longitude, closeTo(29.0, 0.001));
    expect(draft.locationSource, 'pin');
  });

  test('camera photo located by the device is reported as gps', () async {
    final draft = SawFlawReportDraft(
      photoPicker: FakePhotoPicker(),
      locationProvider: FixedLocationProvider(),
      photoLocationReader: (_) async => null,
    );
    await draft.pickPhoto(SawFlawPhotoSource.camera);
    await draft.useDeviceLocation();
    expect(draft.locationSource, 'gps');

    draft.chooseManualPin(const LatLng(40.1, 29.0));
    expect(draft.locationSource, 'pin');
  });
}

class FixedLocationProvider implements SawFlawLocationProvider {
  @override
  Future<Position> currentPosition() async => Position(
    latitude: 40.1,
    longitude: 29.0,
    timestamp: DateTime.utc(2026, 12, 23),
    accuracy: 5,
    altitude: 0,
    altitudeAccuracy: 0,
    heading: 0,
    headingAccuracy: 0,
    speed: 0,
    speedAccuracy: 0,
  );
}

class FakePhotoPicker implements SawFlawPhotoPicker {
  @override
  Future<XFile?> pick(SawFlawPhotoSource source) async =>
      XFile('assets/figma/01eb0439ee1adb09.png');
}

class FakeLocationProvider implements SawFlawLocationProvider {
  @override
  Future<Position> currentPosition() async =>
      throw StateError('GPS should not be used for a gallery photo.');
}

class FakeSawFlawApi implements SawFlawApi {
  FakeSawFlawApi({this.signedIn = true, this.reports, this.mapError});

  /// `null` ise tek kayıtlık varsayılan liste döner.
  final List<PublicReport>? reports;
  final Object? mapError;

  bool signedIn;
  bool registerCalled = false;
  bool signInCalled = false;
  bool uploadCalled = false;
  String? uploadedLocationSource;

  @override
  Future<MatchList> getMatches(String submissionId) async =>
      const MatchList(1, false, [], 'NotChecked');
  @override
  Future<void> decideMatch(
    String submissionId,
    int version,
    String? roadIssueId,
    String key,
  ) async {}
  @override
  Future<List<InboxNotification>> getNotifications() async => [];
  @override
  Future<void> readNotification(String id) async {}
  @override
  Future<void> uploadRephoto(
    String submissionId,
    XFile photo,
    String key,
  ) async {}
  @override
  Future<List<NearbyIssue>> getNearby(
    double latitude,
    double longitude,
    double accuracy,
    DateTime measuredAt,
  ) async => [];
  @override
  Future<void> confirmIssue(
    String id,
    GpsMeasurement measurement,
    String key,
  ) async {}

  @override
  SawFlawConfig get config => const SawFlawConfig(tileUrlTemplate: '');

  @override
  Future<List<OwnedSubmission>> getMySubmissions() async => [
    OwnedSubmission(
      id: 'submission-1234',
      processingStatus: 'Queued',
      publicationStatus: 'Pending',
      matchStatus: 'NotChecked',
      currentMediaVersion: 1,
      createdAt: DateTime.utc(2026, 12, 22),
    ),
  ];

  @override
  Future<OwnedSubmission> getMySubmission(String submissionId) async =>
      (await getMySubmissions()).first;

  @override
  Future<List<PublicReport>> getPublicReports() async {
    if (mapError != null) throw mapError!;
    return reports ??
        [
          PublicReport(
            id: 'report-1234',
            roadIssueId: 'issue-1234',
            latitude: 40.1,
            longitude: 29.0,
            publishedAt: DateTime.utc(2026, 12, 22),
          ),
        ];
  }

  @override
  Future<PublicReport> getPublicReport(String reportId) async =>
      (await getPublicReports()).first;

  @override
  Future<bool> hasSession() async => signedIn;

  @override
  Future<void> register(String email, String password) async {
    registerCalled = true;
  }

  @override
  Future<void> signIn(String email, String password) async {
    signInCalled = true;
    signedIn = true;
  }

  @override
  Future<void> signOut() async {
    signedIn = false;
  }

  @override
  Future<UploadReceipt> uploadPhoto({
    required XFile photo,
    required String idempotencyKey,
    required String captureSource,
    required String locationSource,
    required double latitude,
    required double longitude,
    double? accuracyMeters,
    DateTime? capturedAt,
    DateTime? measuredAt,
  }) async {
    uploadCalled = true;
    uploadedLocationSource = locationSource;
    return const UploadReceipt(
      submissionId: 'submission-1234',
      processingStatus: 'Queued',
      publicationStatus: 'Pending',
      matchStatus: 'NotChecked',
    );
  }
}
