import 'package:flutter/material.dart';
import 'package:flutter_map/flutter_map.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:plugin_platform_interface/plugin_platform_interface.dart';
import 'package:sawflaw/core/api/sawflaw_api_client.dart';
import 'package:sawflaw/core/services/sawflaw_report_draft.dart';
import 'package:sawflaw/core/theme/app_theme.dart';
import 'package:sawflaw/core/widgets/figma_widgets.dart';
import 'package:sawflaw/core/widgets/sawflaw_dependencies.dart';
import 'package:sawflaw/core/widgets/sawflaw_map.dart';
import 'package:sawflaw/features/screens/sawflaw_screens.dart';
import 'package:url_launcher_platform_interface/link.dart';
import 'package:url_launcher_platform_interface/url_launcher_platform_interface.dart';

import 'sawflaw_navigation_test.dart' show FakePhotoPicker, FakeSawFlawApi;

class _LinkRecorder extends UrlLauncherPlatform
    with MockPlatformInterfaceMixin {
  final opened = <String>[];
  @override
  LinkDelegate? get linkDelegate => null;
  @override
  Future<bool> launchUrl(String url, LaunchOptions options) async {
    opened.add(url);
    return true;
  }
}

void main() {
  testWidgets('map attribution opens the licence page', (tester) async {
    final links = _LinkRecorder();
    final original = UrlLauncherPlatform.instance;
    UrlLauncherPlatform.instance = links;
    addTearDown(() => UrlLauncherPlatform.instance = original);
    await tester.pumpWidget(
      const MaterialApp(home: SawFlawMap(config: SawFlawConfig())),
    );
    await tester.tap(find.textContaining('OpenStreetMap', findRichText: true));
    await tester.pump();
    expect(links.opened, ['https://www.openstreetmap.org/copyright']);
  });

  Future<void> pumpScreen(
    WidgetTester tester,
    SawFlawApi api,
    Widget screen,
  ) async {
    await tester.binding.setSurfaceSize(const Size(393, 852));
    addTearDown(() => tester.binding.setSurfaceSize(null));
    await tester.pumpWidget(
      SawFlawDependencies(
        api: api,
        draft: SawFlawReportDraft(photoPicker: FakePhotoPicker()),
        child: MaterialApp(
          theme: buildSawFlawTheme(),
          home: screen,
          onGenerateRoute: (settings) => MaterialPageRoute<void>(
            builder: (_) => Text('route ${settings.name}'),
          ),
        ),
      ),
    );
    await tester.pumpAndSettle();
  }

  const mapScreen = MapScreen(kind: MapKind.active);
  final detailButton = find.byKey(
    const ValueKey('action-Seçili Çukurun Detayı'),
  );

  for (final (title, api) in [
    ('Henüz yayımlanmış kayıt yok', FakeSawFlawApi(reports: const [])),
    (
      'Harita alınamadı',
      FakeSawFlawApi(mapError: const SawFlawApiException('Sunucu yok.')),
    ),
  ]) {
    testWidgets('"$title" box leaves the map visible and pannable', (
      tester,
    ) async {
      await pumpScreen(tester, api, mapScreen);

      final box = find.ancestor(
        of: find.text(title),
        matching: find.byType(FigmaInfoBox),
      );
      final mapHeight = tester.getSize(find.byType(SawFlawMap)).height;
      expect(tester.getSize(box).height, lessThan(100));
      expect(tester.getSize(box).height, lessThan(mapHeight / 3));

      MapCamera camera() =>
          MapCamera.of(tester.element(find.byType(SimpleAttributionLayer)));
      final before = camera().center;
      // Kutunun üstünden başlayan kaydırma da haritaya ulaşmalı.
      await tester.dragFrom(tester.getCenter(box), const Offset(0, -120));
      await tester.pumpAndSettle();
      expect(camera().center.latitude, isNot(closeTo(before.latitude, 0.1)));
    });
  }

  testWidgets('connection failure is explained without raw exception text', (
    tester,
  ) async {
    await pumpScreen(
      tester,
      FakeSawFlawApi(mapError: Exception('SocketException')),
      mapScreen,
    );
    expect(find.textContaining('Sunucuya ulaşılamadı'), findsOneWidget);
    expect(find.textContaining('SocketException'), findsNothing);
  });

  testWidgets('detail button is disabled until a report is selected', (
    tester,
  ) async {
    await pumpScreen(
      tester,
      FakeSawFlawApi(reports: [_report(39, 35)]),
      mapScreen,
    );

    expect(tester.widget<InkWell>(detailButton).onTap, isNull);
    final primary = find.byKey(
      const ValueKey('action-Yakındaki Çukurları Gör'),
    );
    expect(
      tester.getTopLeft(detailButton).dy - tester.getBottomLeft(primary).dy,
      greaterThanOrEqualTo(8),
    );

    await tester.tap(find.byIcon(Icons.location_on));
    await tester.pumpAndSettle();
    expect(tester.widget<InkWell>(detailButton).onTap, isNotNull);
    await tester.tap(detailButton);
    await tester.pumpAndSettle();
    expect(find.textContaining('route '), findsOneWidget);
  });

  testWidgets('home map shows no marker without reports', (tester) async {
    await pumpScreen(
      tester,
      FakeSawFlawApi(reports: const []),
      const HomeScreen(),
    );

    expect(find.byType(SawFlawMap), findsOneWidget);
    expect(find.byIcon(Icons.location_on), findsNothing);
    expect(find.text('0 yayımlanmış kayıt'), findsOneWidget);
  });

  testWidgets('home map fits every real report and opens the full map', (
    tester,
  ) async {
    await pumpScreen(
      tester,
      FakeSawFlawApi(reports: [_report(41.0, 28.9), _report(37.0, 35.3)]),
      const HomeScreen(),
    );

    final mapRect = tester.getRect(find.byType(SawFlawMap));
    final markers = find.byIcon(Icons.location_on);
    expect(markers, findsNWidgets(2));
    for (var i = 0; i < 2; i++) {
      final rect = tester.getRect(markers.at(i));
      expect(mapRect.contains(rect.topLeft), isTrue);
      expect(mapRect.contains(rect.bottomRight), isTrue);
    }

    await tester.tap(find.byKey(const ValueKey('home-map')));
    await tester.pumpAndSettle();
    expect(find.textContaining('route '), findsOneWidget);
  });
}

PublicReport _report(double latitude, double longitude) => PublicReport(
  id: 'report-$latitude',
  roadIssueId: 'issue-$latitude',
  latitude: latitude,
  longitude: longitude,
  publishedAt: DateTime.utc(2026, 12, 22),
);
