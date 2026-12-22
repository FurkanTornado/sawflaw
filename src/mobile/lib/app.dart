import 'package:flutter/material.dart';

import 'core/navigation/sawflaw_screen.dart';
import 'core/theme/app_theme.dart';
import 'features/screens/sawflaw_screens.dart';

class SawFlawApp extends StatelessWidget {
  const SawFlawApp({super.key});

  @override
  Widget build(BuildContext context) => MaterialApp(
        title: 'SawFlaw',
        debugShowCheckedModeBanner: false,
        theme: buildSawFlawTheme(),
        initialRoute: SawFlawScreen.home.route,
        onGenerateRoute: (settings) {
          final screen = SawFlawScreen.fromRoute(settings.name);
          return MaterialPageRoute<void>(
            settings: settings,
            builder: (_) => SawFlawScreenView(screen: screen),
          );
        },
      );
}
