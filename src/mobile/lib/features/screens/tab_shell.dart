part of 'sawflaw_screens.dart';

class SawFlawTabShell extends StatefulWidget {
  const SawFlawTabShell({super.key});

  @override
  State<SawFlawTabShell> createState() => _SawFlawTabShellState();
}

class _SawFlawTabShellState extends State<SawFlawTabShell>
    with SingleTickerProviderStateMixin {
  SawFlawTab _tab = SawFlawTab.home;
  bool _admin = false;
  int _roleRequest = 0;
  int _sessionEpoch = 0;
  double _direction = 1;
  double _drag = 0;
  final _visited = <SawFlawTab>{SawFlawTab.home};
  ValueNotifier<int>? _changes;
  late final AnimationController _animation = AnimationController(
    vsync: this,
    duration: const Duration(milliseconds: 260),
    value: 1,
  );

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    final changes = SawFlawDependencies.of(context).sessionChanges;
    if (changes != _changes) {
      _changes?.removeListener(_sessionChanged);
      _changes = changes;
      _changes?.addListener(_sessionChanged);
      _refreshRole();
    } else if (_roleRequest == 0) {
      _refreshRole();
    }
  }

  void _sessionChanged() {
    setState(() {
      _sessionEpoch++;
      _admin = false;
      _visited.remove(SawFlawTab.admin);
      if (_tab == SawFlawTab.admin) _tab = SawFlawTab.home;
    });
    _refreshRole();
  }

  Future<void> _refreshRole() async {
    final request = ++_roleRequest;
    final api = SawFlawDependencies.of(context).api;
    bool admin = false;
    try {
      if (api is AdminSawFlawApi) {
        admin = await (api as AdminSawFlawApi).hasAdminSession();
      }
    } catch (_) {
      admin = false;
    }
    if (!mounted || request != _roleRequest || admin == _admin) return;
    setState(() => _admin = admin);
  }

  List<SawFlawTab> get _tabs => [
    SawFlawTab.home,
    SawFlawTab.map,
    SawFlawTab.history,
    SawFlawTab.profile,
    if (_admin) SawFlawTab.admin,
  ];

  void _select(SawFlawTab tab) {
    if (tab == _tab || !_tabs.contains(tab)) return;
    setState(() {
      _direction = tab.index > _tab.index ? 1 : -1;
      _tab = tab;
      _visited.add(tab);
    });
    _animation.forward(from: 0);
  }

  @override
  void dispose() {
    _changes?.removeListener(_sessionChanged);
    _animation.dispose();
    super.dispose();
  }

  Widget _page(SawFlawTab tab) => switch (tab) {
    SawFlawTab.home => const HomeScreen(),
    SawFlawTab.map => const MapScreen(kind: MapKind.active),
    SawFlawTab.history => const NotificationsScreen(mode: NotificationMode.all),
    SawFlawTab.profile => const ProfileScreen(),
    SawFlawTab.admin => const AdminQueueScreen(),
  };

  @override
  Widget build(BuildContext context) => TabNavigationScope(
    select: _select,
    isAdmin: _admin,
    child: Scaffold(
      body: GestureDetector(
        onHorizontalDragStart: _tab == SawFlawTab.map ? null : (_) => _drag = 0,
        onHorizontalDragUpdate: _tab == SawFlawTab.map
            ? null
            : (d) => _drag += d.delta.dx,
        onHorizontalDragEnd: _tab == SawFlawTab.map
            ? null
            : (_) {
                if (_drag.abs() < 45) return;
                final next = _tabs.indexOf(_tab) + (_drag < 0 ? 1 : -1);
                if (next >= 0 && next < _tabs.length) _select(_tabs[next]);
              },
        child: AnimatedBuilder(
          animation: _animation,
          builder: (context, child) {
            final progress = Curves.easeOutCubic.transform(_animation.value);
            return ClipRect(
              child: Transform.translate(
                offset: Offset(
                  _direction *
                      (1 - progress) *
                      MediaQuery.sizeOf(context).width,
                  0,
                ),
                child: child,
              ),
            );
          },
          child: IndexedStack(
            key: ValueKey(_sessionEpoch),
            index: _tabs.indexOf(_tab),
            children: [
              for (final tab in _tabs)
                KeyedSubtree(
                  key: ValueKey(tab),
                  child: _visited.contains(tab)
                      ? _page(tab)
                      : const SizedBox.shrink(),
                ),
            ],
          ),
        ),
      ),
      bottomNavigationBar: FigmaBottomNavigation(
        activeTab: _tab,
        shellBar: true,
      ),
    ),
  );
}
