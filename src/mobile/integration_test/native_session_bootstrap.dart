import 'dart:io';

import 'package:flutter/material.dart';
import 'package:sawflaw/app.dart';
import 'package:sawflaw/core/api/sawflaw_api_client.dart';

// Only the native lifecycle test builds this entry point.
Future<void> main() async {
  WidgetsFlutterBinding.ensureInitialized();
  const email = String.fromEnvironment('SAWFLAW_LIFECYCLE_EMAIL');
  const password = String.fromEnvironment('SAWFLAW_TEST_PASSWORD');
  const runId = String.fromEnvironment('SAWFLAW_LIFECYCLE_RUN');
  if (email.isEmpty || password.isEmpty || runId.isEmpty) {
    throw StateError('Lifecycle test configuration is missing.');
  }
  final marker = File('${Directory.systemTemp.path}/sawflaw-lifecycle-$runId');
  final api = SawFlawApiClient();
  if (!await marker.exists()) {
    await api.signOut();
    await api.signIn(email, password);
    await marker.writeAsString('initialized');
  }
  runApp(SawFlawApp(api: api));
}
