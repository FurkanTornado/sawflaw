import 'dart:math' as math;

import 'package:flutter/material.dart';
import 'package:flutter_svg/flutter_svg.dart';

import '../navigation/sawflaw_screen.dart';
import '../theme/app_theme.dart';

typedef ScreenNavigator = void Function(BuildContext context, SawFlawScreen screen);

const String _assetRoot = 'assets/figma/';

Widget figmaAsset(
  String file, {
  double? width,
  double? height,
  BoxFit fit = BoxFit.contain,
  Alignment alignment = Alignment.center,
}) {
  final path = '$_assetRoot$file';
  if (file.endsWith('.svg')) {
    return SvgPicture.asset(
      path,
      width: width,
      height: height,
      fit: fit,
      alignment: alignment,
      placeholderBuilder: (_) => SizedBox(width: width, height: height),
    );
  }
  return Image.asset(
    path,
    width: width,
    height: height,
    fit: fit,
    alignment: alignment,
      errorBuilder: (context, error, stackTrace) => SizedBox(width: width, height: height),
  );
}

class FigmaPage extends StatelessWidget {
  const FigmaPage({
    super.key,
    required this.title,
    this.subtitle,
    this.children = const [],
    this.childSpacings = const [],
    this.actions = const [],
    this.showBack = true,
    this.bottomNavigation = false,
    this.activeTab,
    this.backgroundColor,
    this.onBack,
    this.scrollable = true,
    this.bodyGap = 24,
  });

  final String title;
  final String? subtitle;
  final List<Widget> children;
  final List<double> childSpacings;
  final List<Widget> actions;
  final bool showBack;
  final bool bottomNavigation;
  final SawFlawTab? activeTab;
  final Color? backgroundColor;
  final VoidCallback? onBack;
  final bool scrollable;
  final double bodyGap;

  @override
  Widget build(BuildContext context) {
    final topInset = MediaQuery.viewPaddingOf(context).top;
    final topGap = math.max(10.0, 73.0 - topInset);
    return Scaffold(
      backgroundColor: backgroundColor ?? SawFlawColors.pageCanvas,
      body: SafeArea(
        child: Column(
          children: [
            SizedBox(height: topGap),
            Padding(
              padding: const EdgeInsets.symmetric(horizontal: SawFlawSpace.gutter),
              child: Row(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  if (showBack) ...[
                    GestureDetector(
                      key: const ValueKey('back'),
                      onTap: onBack ?? () => Navigator.maybePop(context),
                      child: const SizedBox(
                        width: 30,
                        height: 30,
                        child: Align(
                          alignment: Alignment.centerLeft,
                          child: Icon(Icons.chevron_left, size: 25, color: SawFlawColors.navy),
                        ),
                      ),
                    ),
                    const SizedBox(width: 6),
                  ],
                  Expanded(
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Text(
                          title,
                          style: const TextStyle(
                            fontSize: 20,
                            height: 1.2,
                            fontWeight: FontWeight.w700,
                            color: SawFlawColors.navy,
                          ),
                        ),
                        if (subtitle != null) ...[
                          const SizedBox(height: 6),
                          Text(
                            subtitle!,
                            style: const TextStyle(
                              fontSize: 12,
                              height: 1.35,
                              color: SawFlawColors.muted,
                              fontWeight: FontWeight.w400,
                            ),
                          ),
                        ],
                      ],
                    ),
                  ),
                  ...actions,
                ],
              ),
            ),
            SizedBox(height: bodyGap),
            Expanded(
              child: scrollable
                  ? SingleChildScrollView(
                      padding: const EdgeInsets.fromLTRB(
                        SawFlawSpace.gutter,
                        0,
                        SawFlawSpace.gutter,
                        24,
                      ),
                      child: _ChildrenColumn(spacings: childSpacings, children: children),
                    )
                  : Padding(
                      padding: const EdgeInsets.fromLTRB(
                        SawFlawSpace.gutter,
                        0,
                        SawFlawSpace.gutter,
                        18,
                      ),
                      child: _ChildrenColumn(spacings: childSpacings, children: children),
                    ),
            ),
          ],
        ),
      ),
      bottomNavigationBar: bottomNavigation
          ? FigmaBottomNavigation(activeTab: activeTab)
          : null,
    );
  }
}

class _ChildrenColumn extends StatelessWidget {
  const _ChildrenColumn({required this.children, this.spacings = const []});

  final List<Widget> children;
  final List<double> spacings;

  @override
  Widget build(BuildContext context) => Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          for (var i = 0; i < children.length; i++) ...[
            if (i > 0) SizedBox(height: i - 1 < spacings.length ? spacings[i - 1] : 14),
            children[i],
          ],
        ],
      );
}

class SawFlawBrandHeader extends StatelessWidget {
  const SawFlawBrandHeader({
    super.key,
    required this.onNotifications,
    required this.onSettings,
    this.hasUnread = false,
  });

  final bool hasUnread;
  final VoidCallback onNotifications;
  final VoidCallback onSettings;

  @override
  Widget build(BuildContext context) {
    return Padding(
      padding: const EdgeInsets.symmetric(horizontal: SawFlawSpace.gutter),
      child: Row(
        children: [
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                RichText(
                  text: const TextSpan(
                    style: TextStyle(fontFamily: 'Inter', fontSize: 25, height: 1.05, fontWeight: FontWeight.w700),
                    children: [
                      TextSpan(text: 'Saw', style: TextStyle(color: SawFlawColors.navy)),
                      TextSpan(text: 'Flaw', style: TextStyle(color: SawFlawColors.blue)),
                    ],
                  ),
                ),
                const SizedBox(height: 6),
                const Text(
                  'Yol durumu ve bildirimler',
                  style: TextStyle(fontSize: 12, color: SawFlawColors.muted),
                ),
              ],
            ),
          ),
          _IconSquare(
            key: const ValueKey('home-notifications'),
            onTap: onNotifications,
            child: Stack(
              clipBehavior: Clip.none,
              children: [
                figmaAsset('6aaedebf647d4a59.svg', width: 19, height: 19),
                if (hasUnread)
                  Positioned(
                    key: const ValueKey('home-unread'),
                    right: -2,
                    top: -2,
                    child: figmaAsset('50408592ebf2cfc8.svg', width: 7, height: 7),
                  ),
              ],
            ),
          ),
          const SizedBox(width: 6),
          _IconSquare(
            key: const ValueKey('home-settings'),
            onTap: onSettings,
            child: figmaAsset('4198e2ce0bb181c1.svg', width: 20, height: 20),
          ),
        ],
      ),
    );
  }
}

class _IconSquare extends StatelessWidget {
  const _IconSquare({super.key, required this.onTap, required this.child});

  final VoidCallback onTap;
  final Widget child;

  @override
  Widget build(BuildContext context) => Material(
        color: SawFlawColors.white,
        borderRadius: BorderRadius.circular(16),
        child: InkWell(
          onTap: onTap,
          borderRadius: BorderRadius.circular(16),
          child: SizedBox(width: 32, height: 32, child: Center(child: child)),
        ),
      );
}

class FigmaSectionTitle extends StatelessWidget {
  const FigmaSectionTitle(this.title, {super.key, this.trailing});

  final String title;
  final Widget? trailing;

  @override
  Widget build(BuildContext context) => Row(
        children: [
          Expanded(
            child: Text(
              title,
              style: const TextStyle(fontSize: 19, fontWeight: FontWeight.w700, color: SawFlawColors.navy),
            ),
          ),
          ?trailing,
        ],
      );
}

class FigmaCard extends StatelessWidget {
  const FigmaCard({super.key, required this.child, this.padding = const EdgeInsets.all(16), this.color = SawFlawColors.white, this.borderColor});

  final Widget child;
  final EdgeInsetsGeometry padding;
  final Color color;
  final Color? borderColor;

  @override
  Widget build(BuildContext context) => Container(
        padding: padding,
        decoration: BoxDecoration(
          color: color,
          borderRadius: BorderRadius.circular(SawFlawSpace.cardRadius),
          border: borderColor == null ? null : Border.all(color: borderColor!),
        ),
        child: child,
      );
}

class FigmaPrimaryButton extends StatelessWidget {
  const FigmaPrimaryButton({super.key, required this.label, required this.onPressed, this.icon, this.height = 50});

  final String label;
  final VoidCallback? onPressed;
  final Widget? icon;
  final double height;

  @override
  Widget build(BuildContext context) => SizedBox(
        height: height,
        child: Material(
          color: onPressed == null ? SawFlawColors.muted : SawFlawColors.blue,
          borderRadius: BorderRadius.circular(12),
          child: InkWell(
            key: ValueKey('action-$label'),
            onTap: onPressed,
            borderRadius: BorderRadius.circular(12),
            child: Row(
              mainAxisAlignment: MainAxisAlignment.center,
              children: [
                if (icon != null) ...[icon!, const SizedBox(width: 8)],
                Flexible(
                  child: Text(
                    label,
                    maxLines: 1,
                    overflow: TextOverflow.ellipsis,
                    textAlign: TextAlign.center,
                    style: const TextStyle(fontSize: 14, fontWeight: FontWeight.w600, color: Colors.white),
                  ),
                ),
              ],
            ),
          ),
        ),
      );
}

class FigmaSecondaryButton extends StatelessWidget {
  const FigmaSecondaryButton({super.key, required this.label, required this.onPressed, this.height = 50, this.filled = false});

  final String label;

  /// `null` ise düğme pasif görünür ve dokunmaya yanıt vermez.
  final VoidCallback? onPressed;
  final double height;
  final bool filled;

  @override
  Widget build(BuildContext context) => Semantics(
        button: true,
        enabled: onPressed != null,
        child: SizedBox(
          height: height,
          child: Material(
            color: filled ? SawFlawColors.paleBlue : SawFlawColors.white,
            borderRadius: BorderRadius.circular(12),
            child: InkWell(
              key: ValueKey('action-$label'),
              onTap: onPressed,
              borderRadius: BorderRadius.circular(12),
              child: Container(
                alignment: Alignment.center,
                decoration: BoxDecoration(
                  borderRadius: BorderRadius.circular(12),
                  border: filled ? null : Border.all(color: SawFlawColors.outline),
                ),
                child: Text(
                  label,
                  textAlign: TextAlign.center,
                  style: TextStyle(
                    fontSize: 14,
                    fontWeight: FontWeight.w600,
                    color: onPressed == null ? SawFlawColors.muted.withValues(alpha: .5) : SawFlawColors.blue,
                  ),
                ),
              ),
            ),
          ),
        ),
      );
}

class FigmaInfoBox extends StatelessWidget {
  const FigmaInfoBox({super.key, required this.title, required this.message, this.icon = Icons.info_outline, this.color = SawFlawColors.paleBlue, this.padding = const EdgeInsets.all(15)});

  final String title;
  final String message;
  final IconData icon;
  final Color color;
  final EdgeInsetsGeometry padding;

  @override
  Widget build(BuildContext context) => Container(
        padding: padding,
        decoration: BoxDecoration(color: color, borderRadius: BorderRadius.circular(14)),
        child: Row(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Icon(icon, size: 19, color: SawFlawColors.blue),
            const SizedBox(width: 10),
            Expanded(
              child: Column(
                mainAxisSize: MainAxisSize.min,
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text(title, style: const TextStyle(fontSize: 13, fontWeight: FontWeight.w600, color: SawFlawColors.navy)),
                  const SizedBox(height: 5),
                  Text(message, style: const TextStyle(fontSize: 12, height: 1.35, color: SawFlawColors.muted)),
                ],
              ),
            ),
          ],
        ),
      );
}

class FigmaStatusChip extends StatelessWidget {
  const FigmaStatusChip(this.label, {super.key, this.background = SawFlawColors.paleBlue, this.foreground = SawFlawColors.blue});

  final String label;
  final Color background;
  final Color foreground;

  @override
  Widget build(BuildContext context) => Container(
        padding: const EdgeInsets.symmetric(horizontal: 9, vertical: 5),
        decoration: BoxDecoration(color: background, borderRadius: BorderRadius.circular(10)),
        child: Text(label, style: TextStyle(fontSize: 10, fontWeight: FontWeight.w600, color: foreground)),
      );
}

class FigmaPhoto extends StatelessWidget {
  const FigmaPhoto({super.key, this.width, this.height, this.radius = 12});

  final double? width;
  final double? height;
  final double radius;

  @override
  Widget build(BuildContext context) => ClipRRect(
        borderRadius: BorderRadius.circular(radius),
        child: figmaAsset('01eb0439ee1adb09.png', width: width, height: height, fit: BoxFit.cover),
      );
}

class FigmaMapPreview extends StatelessWidget {
  const FigmaMapPreview({super.key, this.height = 170, this.withPins = true});

  final double height;
  final bool withPins;

  @override
  Widget build(BuildContext context) => ClipRRect(
        borderRadius: BorderRadius.circular(11),
        child: LayoutBuilder(
          builder: (context, constraints) {
            final w = constraints.maxWidth;
            final h = constraints.maxHeight;
            return Stack(
              fit: StackFit.expand,
              children: [
                const ColoredBox(color: SawFlawColors.mapCanvas),
                CustomPaint(painter: const _MapGridPainter()),
                if (withPins) ...[
                  Positioned(left: w * .20, top: h * .45, child: const _MapPinMark(color: Color(0xFFB86C18))),
                  Positioned(left: w * .56, top: h * .60, child: const _MapPinMark(color: Color(0xFFCC3F49))),
                  Positioned(left: w * .77, top: h * .30, child: const _MapPinMark(color: Color(0xFFB86C18))),
                  Positioned(left: w * .85, top: h * .78, child: const _MapPinMark(color: Color(0xFFCC3F49))),
                ],
              ],
            );
          },
        ),
      );
}

class _MapGridPainter extends CustomPainter {
  const _MapGridPainter();

  @override
  void paint(Canvas canvas, Size size) {
    final road = Paint()..color = Colors.white;
    final river = Paint()
      ..color = const Color(0xFFC9E7F0)
      ..strokeWidth = 17;
    canvas.drawLine(Offset(size.width * .48, -10), Offset(size.width * .72, size.height + 10), river);
    for (var i = 0; i < 6; i++) {
      final y = size.height * (i / 5);
      canvas.drawRect(Rect.fromLTWH(0, y, size.width, 7), road);
    }
    for (var i = 0; i < 7; i++) {
      final x = size.width * (i / 6);
      canvas.drawRect(Rect.fromLTWH(x, 0, 6, size.height), road);
    }
    final park = Paint()..color = const Color(0xFFD8EBD7);
    canvas.drawRRect(
      RRect.fromRectAndRadius(Rect.fromLTWH(size.width * .67, 4, size.width * .27, size.height * .28), const Radius.circular(12)),
      park,
    );
    canvas.drawRRect(
      RRect.fromRectAndRadius(Rect.fromLTWH(size.width * .06, size.height * .65, size.width * .26, size.height * .22), const Radius.circular(12)),
      park,
    );
  }

  @override
  bool shouldRepaint(covariant CustomPainter oldDelegate) => false;
}

class _MapPinMark extends StatelessWidget {
  const _MapPinMark({required this.color});

  final Color color;

  @override
  Widget build(BuildContext context) => Container(
        width: 19,
        height: 19,
        alignment: Alignment.center,
        decoration: const BoxDecoration(color: Colors.white, shape: BoxShape.circle),
        child: Container(width: 11, height: 11, decoration: BoxDecoration(color: color, shape: BoxShape.circle)),
      );
}

class FigmaSchematicMap extends StatelessWidget {
  const FigmaSchematicMap({super.key, this.height = 320, this.expand = false, this.selected = true, this.heatmap = false});

  final double height;
  final bool expand;
  final bool selected;
  final bool heatmap;

  @override
  Widget build(BuildContext context) => ClipRRect(
        borderRadius: BorderRadius.circular(14),
        child: LayoutBuilder(builder: (context, constraints) {
          final mapHeight = expand ? constraints.maxHeight : height;
          final mapWidth = constraints.maxWidth;
          final map = Stack(
            fit: StackFit.expand,
            children: [
              const ColoredBox(color: SawFlawColors.mapCanvas),
              CustomPaint(painter: const _MapGridPainter()),
              if (heatmap)
                for (var i = 0; i < 3; i++)
                  Positioned(
                    left: mapWidth * (.20 + i * .19),
                    top: mapHeight * (.18 + i * .19),
                    child: figmaAsset(
                      i == 0 ? 'a3b12fd4d41e4d14.svg' : i == 1 ? '652d6316bc68ffb2.svg' : 'c06dd20ce39d0f97.svg',
                      width: 60,
                      height: 60,
                    ),
                  ),
              Positioned(
                left: mapWidth * .40,
                top: mapHeight * .43,
                child: figmaAsset('424e95cea6265380.svg', width: 52, height: 52),
              ),
              if (selected)
                Positioned(
                  left: mapWidth * .46,
                  top: mapHeight * .49,
                  child: figmaAsset('9bb11c75365eff5a.svg', width: 22, height: 22),
                ),
            ],
          );
          return expand ? map : SizedBox(height: height, child: map);
        }),
      );
}

class TabNavigationScope extends InheritedWidget {
  const TabNavigationScope({
    super.key,
    required this.select,
    required this.isAdmin,
    required super.child,
  });
  final ValueChanged<SawFlawTab> select;
  final bool isAdmin;

  static TabNavigationScope? maybeOf(BuildContext context) =>
      context.dependOnInheritedWidgetOfExactType<TabNavigationScope>();

  @override
  bool updateShouldNotify(TabNavigationScope oldWidget) =>
      select != oldWidget.select || isAdmin != oldWidget.isAdmin;
}

class FigmaBottomNavigation extends StatelessWidget {
  const FigmaBottomNavigation({super.key, required this.activeTab, this.shellBar = false});

  final SawFlawTab? activeTab;
  final bool shellBar;

  static const _paths = {
    SawFlawTab.home: '3b67d140479a7979.svg',
    SawFlawTab.map: '0a6b65456584326c.svg',
    SawFlawTab.history: 'a58721b4c909e913.svg',
    SawFlawTab.profile: '0bd64be43ac318aa.svg',
  };

  @override
  Widget build(BuildContext context) {
    final scope = TabNavigationScope.maybeOf(context);
    if (scope != null && !shellBar) return const SizedBox.shrink();
    return Container(
      decoration: const BoxDecoration(
        color: SawFlawColors.white,
        border: Border(top: BorderSide(color: SawFlawColors.divider)),
      ),
      child: SafeArea(
        top: false,
        child: SizedBox(
          height: 72.0,
          child: Row(
            children: [
              _BottomTabItem(label: 'Ana Sayfa', tab: SawFlawTab.home, active: activeTab, asset: _paths[SawFlawTab.home]!, route: SawFlawScreen.home),
              _BottomTabItem(label: 'Harita', tab: SawFlawTab.map, active: activeTab, asset: _paths[SawFlawTab.map]!, route: SawFlawScreen.activeMap),
              Expanded(
                child: Column(
                  children: [
                    SizedBox(
                      width: 56,
                      height: 56,
                      child: Material(
                        color: SawFlawColors.blue,
                        shape: const CircleBorder(),
                        child: InkWell(
                          key: const ValueKey('tab-report'),
                          customBorder: const CircleBorder(),
                          onTap: () => Navigator.pushNamed(context, SawFlawScreen.photoSource.route),
                          child: Center(child: figmaAsset('3a7cfc70fbfddd62.svg', width: 28, height: 28)),
                        ),
                      ),
                    ),
                    const SizedBox(height: 4),
                    const Text('Bildir', style: TextStyle(fontSize: 10, height: 1, color: SawFlawColors.muted)),
                  ],
                ),
              ),
              _BottomTabItem(label: 'Geçmiş', tab: SawFlawTab.history, active: activeTab, asset: _paths[SawFlawTab.history]!, route: SawFlawScreen.notificationsAll),
              _BottomTabItem(label: 'Profil', tab: SawFlawTab.profile, active: activeTab, asset: _paths[SawFlawTab.profile]!, route: SawFlawScreen.profile),
              if (scope?.isAdmin ?? false)
                _BottomTabItem(label: 'Yönetim', tab: SawFlawTab.admin, active: activeTab, asset: '', route: SawFlawScreen.home),
            ],
          ),
        ),
      ),
    );
  }
}

class _BottomTabItem extends StatelessWidget {
  const _BottomTabItem({required this.label, required this.tab, required this.active, required this.asset, required this.route});

  final String label;
  final SawFlawTab tab;
  final SawFlawTab? active;
  final String asset;
  final SawFlawScreen route;

  @override
  Widget build(BuildContext context) {
    final selected = tab == active;
    final icon = selected && tab == SawFlawTab.profile
        ? '658af0fe066561c9.svg'
        : selected && tab == SawFlawTab.home
            ? 'c3908b7f0923036c.svg'
            : selected && tab == SawFlawTab.history
                ? '606e9f9e6f3aa7b4.svg'
                : asset;
    return Expanded(
      child: InkWell(
        key: ValueKey('tab-${tab.name}'),
        onTap: () {
          final scope = TabNavigationScope.maybeOf(context);
          if (scope != null) {
            scope.select(tab);
          } else if (!selected) {
            Navigator.pushNamed(context, route.route);
          }
        },
        child: Padding(
          padding: const EdgeInsets.only(top: 7),
          child: Column(
            children: [
              if (tab == SawFlawTab.admin)
                Icon(Icons.admin_panel_settings_outlined, size: 23,
                  color: selected ? SawFlawColors.blue : SawFlawColors.muted)
              else
                figmaAsset(icon, width: 23, height: 23),
              const SizedBox(height: 7),
              Text(
                label,
                textAlign: TextAlign.center,
                style: TextStyle(fontSize: 10, height: 1, color: selected ? SawFlawColors.blue : SawFlawColors.muted, fontWeight: selected ? FontWeight.w600 : FontWeight.w500),
              ),
            ],
          ),
        ),
      ),
    );
  }
}

class FigmaStat extends StatelessWidget {
  const FigmaStat({super.key, required this.label, required this.value, this.valueColor = SawFlawColors.navy});

  final String label;
  final String value;
  final Color valueColor;

  @override
  Widget build(BuildContext context) => Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(label.toUpperCase(), style: const TextStyle(fontSize: 9, letterSpacing: .4, color: SawFlawColors.muted)),
          const SizedBox(height: 5),
          Text(value, style: TextStyle(fontSize: 14, fontWeight: FontWeight.w600, color: valueColor)),
        ],
      );
}

class FigmaSearchField extends StatelessWidget {
  const FigmaSearchField({super.key, this.hint = '⌕  Adres veya yer ara'});

  final String hint;

  @override
  Widget build(BuildContext context) => Container(
        height: 48,
        padding: const EdgeInsets.symmetric(horizontal: 15),
        alignment: Alignment.centerLeft,
        decoration: BoxDecoration(color: SawFlawColors.white, borderRadius: BorderRadius.circular(12)),
        child: Text(hint, style: const TextStyle(fontSize: 12, color: SawFlawColors.muted)),
      );
}

class FigmaBullet extends StatelessWidget {
  const FigmaBullet(this.text, {super.key, this.color = SawFlawColors.blue});

  final String text;
  final Color color;

  @override
  Widget build(BuildContext context) => Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Padding(padding: const EdgeInsets.only(top: 4), child: Icon(Icons.circle, size: 7, color: color)),
          const SizedBox(width: 9),
          Expanded(child: Text(text, style: const TextStyle(fontSize: 12, height: 1.4, color: SawFlawColors.muted))),
        ],
      );
}
