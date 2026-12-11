import 'package:flutter/material.dart';

void main() {
  runApp(const SawFlawApp());
}

class SawFlawApp extends StatelessWidget {
  const SawFlawApp({super.key});

  @override
  Widget build(BuildContext context) {
    return MaterialApp(
      title: 'SawFlaw',
      theme: ThemeData(colorSchemeSeed: Colors.teal),
      home: Scaffold(
        appBar: AppBar(title: const Text('SawFlaw')),
        body: const Center(child: Text('Geliştirme iskeleti')),
      ),
    );
  }
}
