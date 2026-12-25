import 'package:flutter/widgets.dart';

import '../api/sawflaw_api_client.dart';
import '../services/sawflaw_report_draft.dart';

class SawFlawDependencies extends InheritedWidget {
  const SawFlawDependencies({
    super.key,
    required this.api,
    required this.draft,
    this.sessionChanges,
    required super.child,
  });

  final SawFlawApi api;
  final SawFlawReportDraft draft;
  final ValueNotifier<int>? sessionChanges;

  void notifySessionChanged() {
    final changes = sessionChanges;
    if (changes != null) changes.value++;
  }

  static SawFlawDependencies of(BuildContext context) {
    final value = context
        .dependOnInheritedWidgetOfExactType<SawFlawDependencies>();
    assert(value != null, 'SawFlawDependencies is missing above this widget.');
    return value!;
  }

  @override
  bool updateShouldNotify(SawFlawDependencies oldWidget) =>
      api != oldWidget.api ||
      draft != oldWidget.draft ||
      sessionChanges != oldWidget.sessionChanges;
}
