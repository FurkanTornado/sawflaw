import 'package:flutter/material.dart';

import 'core/api/sawflaw_api_client.dart';
import 'core/navigation/sawflaw_screen.dart';
import 'core/services/sawflaw_report_draft.dart';
import 'core/theme/app_theme.dart';
import 'core/widgets/sawflaw_dependencies.dart';
import 'features/screens/sawflaw_screens.dart';

class SawFlawApp extends StatefulWidget {
  const SawFlawApp({super.key, this.api, this.draft});

  final SawFlawApi? api;
  final SawFlawReportDraft? draft;

  @override
  State<SawFlawApp> createState() => _SawFlawAppState();
}

class _SawFlawAppState extends State<SawFlawApp> {
  late final SawFlawApi _api = widget.api ?? SawFlawApiClient();
  late final SawFlawReportDraft _draft = widget.draft ?? SawFlawReportDraft();

  @override
  Widget build(BuildContext context) => SawFlawDependencies(
    api: _api,
    draft: _draft,
    child: MaterialApp(
      title: 'SawFlaw',
      debugShowCheckedModeBanner: false,
      theme: buildSawFlawTheme(),
      initialRoute: SawFlawScreen.home.route,
      onGenerateRoute: (settings) {
        final screen = SawFlawScreen.fromRoute(settings.name);
        return MaterialPageRoute<void>(
          settings: settings,
          builder: (_) =>
              SawFlawScreenView(screen: screen, arguments: settings.arguments),
        );
      },
    ),
  );
}
