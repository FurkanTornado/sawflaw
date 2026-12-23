import 'dart:convert';

import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:image_picker/image_picker.dart';
import 'package:sawflaw/core/api/sawflaw_api_client.dart';
import 'package:sawflaw/core/navigation/sawflaw_screen.dart';
import 'package:sawflaw/core/services/sawflaw_report_draft.dart';
import 'package:sawflaw/core/widgets/sawflaw_dependencies.dart';
import 'package:sawflaw/features/screens/sawflaw_screens.dart';

import 'sawflaw_navigation_test.dart'
    show FakeSawFlawApi, FakePhotoPicker, FixedLocationProvider;

class FlowApi extends FakeSawFlawApi {
  int loads = 0;
  final decisions = <(int, String?)>[];
  final confirmations = <(GpsMeasurement, String)>[];
  int rephotos = 0;
  int reads = 0;
  bool stale = false;
  bool failConfirmation = false;
  @override
  Future<MatchList> getMatches(String id) async {
    loads++;
    if (stale && loads > 1) return const MatchList(2, true, [], 'AwaitingUser');
    return const MatchList(1, false, [
      MatchCandidate(roadIssueId: 'issue-1', latitude: 41, longitude: 29),
    ], 'AwaitingUser');
  }

  @override
  Future<PublicReport> getPublicReport(String reportId) async => PublicReport(
    id: reportId,
    roadIssueId: 'issue-1',
    latitude: 41,
    longitude: 29,
    publishedAt: DateTime(2026, 12, 24),
    safeMediaAssetId: 'photo-1',
  );

  @override
  Future<void> decideMatch(
    String id,
    int version,
    String? issue,
    String key,
  ) async {
    decisions.add((version, issue));
    if (stale && version == 1) {
      throw const SawFlawApiException('stale', statusCode: 409);
    }
  }

  @override
  Future<List<InboxNotification>> getNotifications() async => [
    const InboxNotification(
      'n1',
      'match-request',
      {'submissionId': 's1'},
      true,
      null,
    ),
    const InboxNotification(
      'n2',
      'analysis-result',
      {'submissionId': 's2', 'outcome': 'ReturnedToReview'},
      false,
      null,
    ),
    const InboxNotification(
      'n3',
      'retake-request',
      {'submissionId': 's3'},
      false,
      null,
    ),
  ];
  @override
  Future<void> readNotification(String id) async {
    reads++;
  }

  @override
  Future<void> uploadRephoto(String id, XFile photo, String key) async {
    rephotos++;
  }

  @override
  Future<void> confirmIssue(
    String id,
    GpsMeasurement measurement,
    String key,
  ) async {
    confirmations.add((measurement, key));
    if (failConfirmation && confirmations.length == 1) {
      throw http.ClientException('offline');
    }
  }
}

class MemoryToken implements AccessTokenStore {
  @override
  Future<String?> readToken() async => 'test';
  @override
  Future<DateTime?> readExpiry() async =>
      DateTime.now().add(const Duration(hours: 1));
  @override
  Future<void> clear() async {}
  @override
  Future<void> write(String token, DateTime expiresAt) async {}
}

void main() {
  Future<void> pumpFlow(WidgetTester tester, FlowApi api, Widget screen) async {
    await tester.binding.setSurfaceSize(const Size(393, 852));
    addTearDown(() => tester.binding.setSurfaceSize(null));
    await tester.pumpWidget(
      SawFlawDependencies(
        api: api,
        draft: SawFlawReportDraft(
          photoPicker: FakePhotoPicker(),
          locationProvider: FixedLocationProvider(),
        ),
        child: MaterialApp(
          home: screen,
          onGenerateRoute: (settings) => MaterialPageRoute<void>(
            builder: (_) => SawFlawScreenView(
              screen: SawFlawScreen.fromRoute(settings.name),
              arguments: settings.arguments,
            ),
          ),
        ),
      ),
    );
    await tester.pumpAndSettle();
  }

  testWidgets(
    'stale list reloads and empty list requires a second explicit decision',
    (tester) async {
      final api = FlowApi()..stale = true;
      await pumpFlow(
        tester,
        api,
        const MatchingDecisionScreen(submissionId: 's1'),
      );
      await tester.ensureVisible(find.text('Hiçbiri'));
      await tester.tap(find.text('Hiçbiri'));
      await tester.pumpAndSettle();
      expect(api.decisions, [(1, null)]);
      expect(find.text('Güncel aday yok'), findsOneWidget);
      await tester.ensureVisible(find.text('Yeni kayıt için onayla'));
      await tester.tap(find.text('Yeni kayıt için onayla'));
      await tester.pumpAndSettle();
      expect(api.decisions, [(1, null), (2, null)]);
    },
  );

  test('closed retake request explains that no photo is needed', () {
    InboxNotification item(bool invalid) => InboxNotification.fromJson({
      'id': 'n1',
      'kind': 'retake-request',
      'payload': {'submissionId': 's1', 'mediaVersion': 1},
      'invalid': invalid,
    });
    expect(item(true).description, contains('fotoğraf isteği kapandı'));
    expect(item(false).description, startsWith('Yeni fotoğraf isteniyor.'));
  });

  testWidgets(
    'invalid notification cannot open a decision; returned review is explained',
    (tester) async {
      final api = FlowApi();
      await pumpFlow(tester, api, const InboxScreen());
      expect(find.text('Yanıtlanamaz'), findsOneWidget);
      expect(
        find.text('Bağlı olduğun kayıt kapandı, başvurun yeniden inceleniyor.'),
        findsOneWidget,
      );
      await tester.tap(find.text('Eşleşme onayın gerekiyor'));
      await tester.pumpAndSettle();
      expect(find.byType(AlertDialog), findsOneWidget);
      expect(api.decisions, isEmpty);
      expect(api.reads, 1);
      expect(
        const InboxNotification(
          'n',
          'analysis-result',
          {'outcome': 'FutureOutcome'},
          false,
          null,
        ).description,
        'Başvurunun analiz durumu güncellendi.',
      );
    },
  );

  testWidgets('rephoto is uploaded only after selecting and submitting', (
    tester,
  ) async {
    final api = FlowApi();
    await pumpFlow(tester, api, const RephotoScreen(submissionId: 's1'));
    expect(api.rephotos, 0);
    await tester.tap(find.text('Galeriden seç'));
    await tester.pumpAndSettle();
    await tester.ensureVisible(find.text('Yeni fotoğrafı gönder'));
    await tester.tap(find.text('Yeni fotoğrafı gönder'));
    await tester.pumpAndSettle();
    expect(api.rephotos, 1);
  });

  Finder crop(String id) => find.byWidgetPredicate(
    (widget) =>
        widget is Image &&
        widget.image is NetworkImage &&
        (widget.image as NetworkImage).url.endsWith('/api/media/crops/$id'),
  );

  testWidgets('approved photo is shown before confirming a pothole', (
    tester,
  ) async {
    await pumpFlow(tester, FlowApi(), const IssueDetailScreen(reportId: 'r1'));
    expect(crop('photo-1'), findsOneWidget);
    await tester.ensureVisible(find.text('Ben de gördüm'));
    await tester.tap(find.text('Ben de gördüm'));
    await tester.pumpAndSettle();
    expect(find.text('Evet, aynı çukuru gördüm'), findsOneWidget);
    expect(crop('photo-1'), findsOneWidget);
  });

  testWidgets('confirmation retries with the same key and GPS measurement', (
    tester,
  ) async {
    final api = FlowApi()..failConfirmation = true;
    await pumpFlow(
      tester,
      api,
      const ConfirmContributionScreen(
        issue: NearbyIssue('i1', 'r1', 41, 29, 10, 1, true),
      ),
    );
    await tester.tap(find.text('Evet, aynı çukuru gördüm'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Evet, aynı çukuru gördüm'));
    await tester.pumpAndSettle();
    expect(api.confirmations.length, 2);
    expect(api.confirmations[0].$2, api.confirmations[1].$2);
    expect(api.confirmations[0].$1, same(api.confirmations[1].$1));
  });

  for (final (code, message) in [
    ('proximity_too_far', 'yeterince yakın'),
    ('proximity_stale', 'ölçümü eski'),
    ('proximity_too_inaccurate', 'yeterince hassas değil'),
    ('proximity_not_live_gps', 'canlı GPS'),
  ]) {
    test('location failure $code is translated', () async {
      final client = SawFlawApiClient(
        config: const SawFlawConfig(apiBaseUrl: 'http://localhost'),
        tokenStore: MemoryToken(),
        httpClient: MockClient((request) async {
          expect(request.url.path, '/api/road-issues/i1/confirmations');
          expect(request.headers['Idempotency-Key'], 'key');
          expect(jsonDecode(request.body)['locationSource'], 'gps');
          return http.Response(jsonEncode({'errorCode': code}), 422);
        }),
      );
      await expectLater(
        client.confirmIssue(
          'i1',
          GpsMeasurement(41, 29, 5, DateTime.now()),
          'key',
        ),
        throwsA(
          isA<SawFlawApiException>().having(
            (e) => e.message,
            'message',
            contains(message),
          ),
        ),
      );
    });
  }
}
