import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:sawflaw/app.dart';
import 'package:sawflaw/core/navigation/sawflaw_screen.dart';
import 'package:sawflaw/core/theme/app_theme.dart';
import 'package:sawflaw/features/screens/sawflaw_screens.dart';

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();

  testWidgets('main photo report flow follows the Rev3 route links', (tester) async {
    await tester.binding.setSurfaceSize(const Size(393, 852));
    await tester.pumpWidget(const SawFlawApp());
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

    await tester.tap(find.text('Konumu Doğrula'));
    await tester.pumpAndSettle();
    expect(find.text('Konum seç'), findsOneWidget);

    await tester.tap(find.byKey(const ValueKey('confirm-location')));
    await tester.pumpAndSettle();
    expect(find.text('Gönderim özeti'), findsOneWidget);

    await tester.tap(find.text('Fotoğrafı gönder'));
    await tester.pumpAndSettle();
    expect(find.text('Fotoğrafın alındı'), findsOneWidget);
    await tester.binding.setSurfaceSize(null);
  });

  testWidgets('all Rev3 mobile frames have a Flutter page implementation', (tester) async {
    await tester.binding.setSurfaceSize(const Size(393, 852));
    for (final screen in SawFlawScreen.values) {
      await tester.pumpWidget(MaterialApp(
        theme: buildSawFlawTheme(),
        home: SawFlawScreenView(screen: screen),
      ));
      await tester.pumpAndSettle();
      expect(find.byType(Scaffold), findsWidgets, reason: '${screen.label} should render a scaffold');
      final exception = tester.takeException();
      expect(exception, isNull, reason: '${screen.label} should not throw while rendering');
    }
    await tester.binding.setSurfaceSize(null);
  });

  testWidgets('location marker opens the mock permission error state', (tester) async {
    await tester.binding.setSurfaceSize(const Size(393, 852));
    await tester.pumpWidget(const SawFlawApp());
    await tester.pumpAndSettle();
    await tester.tap(find.byKey(const ValueKey('tab-report')));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Kamera ile çek'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Fotoğrafı kullan'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Konumu Doğrula'));
    await tester.pumpAndSettle();
    await tester.tap(find.byKey(const ValueKey('location-grid-pin')));
    await tester.pumpAndSettle();
    expect(find.text('Konum izni verilmedi'), findsOneWidget);
    await tester.binding.setSurfaceSize(null);
  });
}
