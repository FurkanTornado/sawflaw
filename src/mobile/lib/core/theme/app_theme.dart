import 'package:flutter/material.dart';

abstract final class SawFlawColors {
  static const homeCanvas = Color(0xFFF7F9FC);
  static const pageCanvas = Color(0xFFF6F8FC);
  static const navy = Color(0xFF13243F);
  static const ink = Color(0xFF101822);
  static const blue = Color(0xFF176BF2);
  static const muted = Color(0xFF63738B);
  static const mutedAlt = Color(0xFF64748B);
  static const paleBlue = Color(0xFFEAF2FF);
  static const outline = Color(0xFFE3EAF3);
  static const divider = Color(0xFFE4EAF2);
  static const mapCanvas = Color(0xFFEAF0EE);
  static const mapRoad = Color(0xFFD1DFE3);
  static const amber = Color(0xFFB8791C);
  static const paleAmber = Color(0xFFFFF6E8);
  static const green = Color(0xFF0D956A);
  static const paleGreen = Color(0xFFE8F8F1);
  static const white = Colors.white;
}

abstract final class SawFlawSpace {
  static const gutter = 22.0;
  static const small = 8.0;
  static const medium = 14.0;
  static const section = 24.0;
  static const cardRadius = 16.0;
}

ThemeData buildSawFlawTheme() {
  final base = ThemeData(
    useMaterial3: false,
    fontFamily: 'Inter',
    colorScheme: ColorScheme.fromSeed(
      seedColor: SawFlawColors.blue,
      primary: SawFlawColors.blue,
      surface: SawFlawColors.white,
      error: const Color(0xFFB93838),
    ),
    scaffoldBackgroundColor: SawFlawColors.homeCanvas,
    visualDensity: VisualDensity.standard,
  );

  return base.copyWith(
    textTheme: base.textTheme.apply(
      fontFamily: 'Inter',
      bodyColor: SawFlawColors.navy,
      displayColor: SawFlawColors.navy,
    ),
    textSelectionTheme: const TextSelectionThemeData(
      cursorColor: SawFlawColors.blue,
      selectionColor: SawFlawColors.paleBlue,
      selectionHandleColor: SawFlawColors.blue,
    ),
    inputDecorationTheme: InputDecorationTheme(
      filled: true,
      fillColor: SawFlawColors.white,
      hintStyle: const TextStyle(
        color: SawFlawColors.muted,
        fontSize: 12,
        fontWeight: FontWeight.w400,
      ),
      contentPadding: const EdgeInsets.symmetric(horizontal: 16, vertical: 15),
      border: OutlineInputBorder(
        borderRadius: BorderRadius.circular(12),
        borderSide: const BorderSide(color: SawFlawColors.outline),
      ),
      enabledBorder: OutlineInputBorder(
        borderRadius: BorderRadius.circular(12),
        borderSide: const BorderSide(color: SawFlawColors.outline),
      ),
      focusedBorder: OutlineInputBorder(
        borderRadius: BorderRadius.circular(12),
        borderSide: const BorderSide(color: SawFlawColors.blue, width: 1.2),
      ),
    ),
    splashColor: SawFlawColors.paleBlue,
    highlightColor: SawFlawColors.paleBlue,
  );
}
