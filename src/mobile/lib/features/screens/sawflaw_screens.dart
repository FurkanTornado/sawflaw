import 'dart:io';

import 'package:flutter_map/flutter_map.dart';
import 'package:flutter/material.dart';
import 'package:image_picker/image_picker.dart';
import 'package:latlong2/latlong.dart';

import '../../core/api/sawflaw_api_client.dart';
import '../../core/mock/sawflaw_mock_repository.dart';
import '../../core/navigation/sawflaw_screen.dart';
import '../../core/services/sawflaw_report_draft.dart';
import '../../core/theme/app_theme.dart';
import '../../core/widgets/figma_widgets.dart';
import '../../core/widgets/sawflaw_map.dart';
import '../../core/widgets/sawflaw_dependencies.dart';

const _mock = SyntheticSawFlawRepository();

void _go(BuildContext context, SawFlawScreen screen) =>
    Navigator.pushNamed(context, screen.route);

double _rev3ScreenScale(BuildContext context) =>
    (MediaQuery.sizeOf(context).width / 393).clamp(1.0, 1.03).toDouble();

bool _isPublished(OwnedSubmission item) =>
    item.publicationStatus.toLowerCase() == 'published';

String _publicationLabel(String value) => switch (value.toLowerCase()) {
  'published' => 'Yayımlandı',
  'review' => 'İnceleme',
  'rejected' => 'Uygun bulunmadı',
  'pending' => 'İnceleme bekliyor',
  _ => value,
};

String _submissionStatus(OwnedSubmission item) {
  if (item.matchStatus.toLowerCase() == 'awaitinguser') {
    return 'Eşleşme onayı bekliyor';
  }
  if (item.processingStatus.toLowerCase() == 'failed') {
    return 'İşlenemedi';
  }
  return switch (item.processingStatus.toLowerCase()) {
    'queued' || 'processing' => 'Değerlendiriliyor',
    'succeeded' => _publicationLabel(item.publicationStatus),
    _ => item.processingStatus,
  };
}

String _shortId(String value) =>
    value.length <= 8 ? value : value.substring(0, 8);

String _shortDate(DateTime value) =>
    '${value.toLocal().day.toString().padLeft(2, '0')}.${value.toLocal().month.toString().padLeft(2, '0')}.${value.toLocal().year}';

class SawFlawScreenView extends StatelessWidget {
  const SawFlawScreenView({super.key, required this.screen, this.arguments});

  final SawFlawScreen screen;
  final Object? arguments;

  @override
  Widget build(BuildContext context) => switch (screen) {
    SawFlawScreen.home => const HomeScreen(),
    SawFlawScreen.photoSource => const PhotoSourceScreen(),
    SawFlawScreen.photoPreview => const PhotoPreviewScreen(),
    SawFlawScreen.submissionPrep => const SubmissionPrepScreen(),
    SawFlawScreen.analysisResult => const AnalysisResultScreen(),
    SawFlawScreen.noDetection => const NoDetectionScreen(),
    SawFlawScreen.locationSelect => const LocationSelectScreen(),
    SawFlawScreen.locationPermissionError => const LocationPermissionScreen(),
    SawFlawScreen.photoReceived => PhotoReceivedScreen(
      receipt: arguments is UploadReceipt ? arguments as UploadReceipt : null,
    ),
    SawFlawScreen.asyncError => const AsyncErrorScreen(),
    SawFlawScreen.howItWorksOverlay => const HowItWorksOverlayScreen(),
    SawFlawScreen.howItWorks => const HowItWorksScreen(),
    SawFlawScreen.submissionSummary => const SubmissionSummaryScreen(),
    SawFlawScreen.profile => const ProfileScreen(),
    SawFlawScreen.notificationsAll => const NotificationsScreen(
      mode: NotificationMode.all,
    ),
    SawFlawScreen.notificationReviewDetail => NotificationDetailScreen(
      review: true,
      submissionId: arguments is String ? arguments as String : null,
    ),
    SawFlawScreen.notificationReceivedDetail => NotificationDetailScreen(
      review: false,
      submissionId: arguments is String ? arguments as String : null,
    ),
    SawFlawScreen.notificationsReceived => const NotificationsScreen(
      mode: NotificationMode.received,
    ),
    SawFlawScreen.notificationsReview => const NotificationsScreen(
      mode: NotificationMode.review,
    ),
    SawFlawScreen.signIn => const AuthScreen(signUp: false),
    SawFlawScreen.signUp => const AuthScreen(signUp: true),
    SawFlawScreen.activeMap => const MapScreen(kind: MapKind.active),
    SawFlawScreen.nearbyIssues => const NearbyIssuesScreen(),
    SawFlawScreen.issueDetail => IssueDetailScreen(
      reportId: arguments is String ? arguments as String : null,
    ),
    SawFlawScreen.confirmContribution => const ConfirmContributionScreen(),
    SawFlawScreen.matchingDecision => const MatchingDecisionScreen(),
    SawFlawScreen.contributionAdded => const ContributionAddedScreen(),
    SawFlawScreen.inbox => const InboxScreen(),
    SawFlawScreen.settings => const SettingsScreen(),
    SawFlawScreen.differentIssue => const DifferentIssueScreen(),
    SawFlawScreen.rephotoRequired => const SubmissionStatusScreen(
      kind: SubmissionStatusKind.rephoto,
    ),
    SawFlawScreen.notEligible => const SubmissionStatusScreen(
      kind: SubmissionStatusKind.notEligible,
    ),
    SawFlawScreen.published => const SubmissionStatusScreen(
      kind: SubmissionStatusKind.published,
    ),
    SawFlawScreen.processingFailed => const SubmissionStatusScreen(
      kind: SubmissionStatusKind.failed,
    ),
    SawFlawScreen.matchPending => const SubmissionStatusScreen(
      kind: SubmissionStatusKind.matchPending,
    ),
    SawFlawScreen.resolved => const SubmissionStatusScreen(
      kind: SubmissionStatusKind.resolved,
    ),
    SawFlawScreen.densityMap => const MapScreen(kind: MapKind.density),
    SawFlawScreen.contributionsMap => const MapScreen(
      kind: MapKind.contributions,
    ),
  };
}

class HomeScreen extends StatelessWidget {
  const HomeScreen({super.key});

  @override
  Widget build(BuildContext context) => Scaffold(
    backgroundColor: SawFlawColors.homeCanvas,
    body: SafeArea(
      child: Column(
        children: [
          SizedBox(
            height: (75 - MediaQuery.viewPaddingOf(context).top)
                .clamp(16.0, 75.0)
                .toDouble(),
          ),
          SawFlawBrandHeader(
            onNotifications: () => _go(context, SawFlawScreen.notificationsAll),
            onSettings: () => _go(context, SawFlawScreen.settings),
          ),
          const SizedBox(height: 47),
          Expanded(
            child: ListView(
              padding: const EdgeInsets.fromLTRB(22, 0, 22, 20),
              children: [
                const Text(
                  'Yakınındaki yol bildirimleri',
                  style: TextStyle(
                    fontSize: 19,
                    fontWeight: FontWeight.w700,
                    color: SawFlawColors.navy,
                  ),
                ),
                const SizedBox(height: 4),
                const Text(
                  'Güncel sorunlara haritadan göz at.',
                  style: TextStyle(fontSize: 12, color: SawFlawColors.muted),
                ),
                const SizedBox(height: 24),
                _HomeMapCard(
                  onOpen: () => _go(context, SawFlawScreen.activeMap),
                ),
                const SizedBox(height: 22),
                Row(
                  children: [
                    const Expanded(
                      child: Text(
                        'Son bildirimler',
                        style: TextStyle(
                          fontSize: 19,
                          fontWeight: FontWeight.w700,
                          color: SawFlawColors.navy,
                        ),
                      ),
                    ),
                    _TextPill(
                      label: 'Tümünü gör ›',
                      onTap: () => _go(context, SawFlawScreen.notificationsAll),
                    ),
                  ],
                ),
                const SizedBox(height: 12),
                _HomeSubmissionList(
                  onOpenAll: () => _go(context, SawFlawScreen.notificationsAll),
                ),
              ],
            ),
          ),
        ],
      ),
    ),
    bottomNavigationBar: const FigmaBottomNavigation(
      activeTab: SawFlawTab.home,
    ),
  );
}

class _HomeMapCard extends StatefulWidget {
  const _HomeMapCard({required this.onOpen});
  final VoidCallback onOpen;

  @override
  State<_HomeMapCard> createState() => _HomeMapCardState();
}

class _HomeMapCardState extends State<_HomeMapCard> {
  Future<List<PublicReport>>? _reportsFuture;

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    _reportsFuture ??= SawFlawDependencies.of(context).api.getPublicReports();
  }

  @override
  Widget build(BuildContext context) => FigmaCard(
    padding: const EdgeInsets.fromLTRB(14, 12, 14, 14),
    child: Column(
      children: [
        Row(
          children: [
            const Expanded(
              child: Text(
                'Bölgedeki bildirimler',
                style: TextStyle(
                  fontSize: 13,
                  fontWeight: FontWeight.w700,
                  color: SawFlawColors.navy,
                ),
              ),
            ),
            _TextPill(label: 'Haritayı aç', onTap: widget.onOpen),
          ],
        ),
        const SizedBox(height: 12),
        FutureBuilder<List<PublicReport>>(
          future: _reportsFuture,
          builder: (context, snapshot) {
            final label = snapshot.connectionState != ConnectionState.done
                ? 'Harita yükleniyor'
                : snapshot.hasError
                ? 'Harita verisi alınamadı'
                : '${snapshot.data!.length} yayımlanmış kayıt';
            final reports = snapshot.data ?? const <PublicReport>[];
            return Column(
              children: [
                ClipRRect(
                  borderRadius: BorderRadius.circular(9),
                  child: SizedBox(
                    width: double.infinity,
                    height: 165,
                    // Küçük harita kaydırmayı yakalarsa ana sayfa kaymaz; bu
                    // yüzden dokununca büyük haritayı açan bir önizlemedir.
                    child: GestureDetector(
                      key: const ValueKey('home-map'),
                      behavior: HitTestBehavior.opaque,
                      onTap: widget.onOpen,
                      child: IgnorePointer(
                        child: SawFlawMap(
                          // Başlangıç kamerası yalnız ilk kurulumda uygulanır;
                          // kayıtlar gelince harita yeniden kurulur.
                          key: ValueKey(reports.isEmpty),
                          config: SawFlawDependencies.of(context).api.config,
                          initialZoom: 4.4,
                          reports: reports,
                          fitReports: true,
                        ),
                      ),
                    ),
                  ),
                ),
                const SizedBox(height: 18),
                Row(
                  children: [
                    const Icon(
                      Icons.circle,
                      size: 9,
                      color: SawFlawColors.muted,
                    ),
                    const SizedBox(width: 8),
                    Text(
                      label,
                      style: const TextStyle(
                        fontSize: 11,
                        color: SawFlawColors.muted,
                      ),
                    ),
                  ],
                ),
              ],
            );
          },
        ),
      ],
    ),
  );
}

class _TextPill extends StatelessWidget {
  const _TextPill({required this.label, required this.onTap});
  final String label;
  final VoidCallback onTap;
  @override
  Widget build(BuildContext context) => Material(
    color: SawFlawColors.paleBlue,
    borderRadius: BorderRadius.circular(12),
    child: InkWell(
      onTap: onTap,
      borderRadius: BorderRadius.circular(12),
      child: Padding(
        padding: const EdgeInsets.symmetric(horizontal: 11, vertical: 7),
        child: Text(
          label,
          style: const TextStyle(
            fontSize: 11,
            fontWeight: FontWeight.w600,
            color: SawFlawColors.blue,
          ),
        ),
      ),
    ),
  );
}

class _HomeSubmissionTile extends StatelessWidget {
  const _HomeSubmissionTile({required this.item, required this.onTap});
  final OwnedSubmission item;
  final VoidCallback onTap;
  @override
  Widget build(BuildContext context) => Material(
    color: Colors.white,
    borderRadius: BorderRadius.circular(16),
    child: InkWell(
      onTap: onTap,
      borderRadius: BorderRadius.circular(16),
      child: Padding(
        padding: const EdgeInsets.all(12),
        child: Row(
          children: [
            const FigmaPhoto(width: 64, height: 64, radius: 11),
            const SizedBox(width: 12),
            Expanded(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text(
                    'Gönderim #${item.id.substring(0, item.id.length.clamp(0, 8))}',
                    maxLines: 1,
                    overflow: TextOverflow.ellipsis,
                    style: const TextStyle(
                      fontSize: 13,
                      fontWeight: FontWeight.w700,
                      color: SawFlawColors.navy,
                    ),
                  ),
                  const SizedBox(height: 6),
                  Text(
                    _submissionStatus(item),
                    style: const TextStyle(
                      fontSize: 11,
                      color: SawFlawColors.muted,
                    ),
                  ),
                  const SizedBox(height: 5),
                  FigmaStatusChip(
                    _publicationLabel(item.publicationStatus),
                    background: _isPublished(item)
                        ? SawFlawColors.paleGreen
                        : SawFlawColors.paleBlue,
                    foreground: _isPublished(item)
                        ? SawFlawColors.green
                        : SawFlawColors.blue,
                  ),
                ],
              ),
            ),
            const Icon(
              Icons.chevron_right,
              color: SawFlawColors.muted,
              size: 22,
            ),
          ],
        ),
      ),
    ),
  );
}

class _HomeSubmissionList extends StatefulWidget {
  const _HomeSubmissionList({required this.onOpenAll});
  final VoidCallback onOpenAll;

  @override
  State<_HomeSubmissionList> createState() => _HomeSubmissionListState();
}

class _HomeSubmissionListState extends State<_HomeSubmissionList> {
  Future<List<OwnedSubmission>?>? _future;

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    _future ??= _load();
  }

  Future<List<OwnedSubmission>?> _load() async {
    final api = SawFlawDependencies.of(context).api;
    if (!await api.hasSession()) return null;
    return api.getMySubmissions();
  }

  @override
  Widget build(BuildContext context) => FutureBuilder<List<OwnedSubmission>?>(
    future: _future,
    builder: (context, snapshot) {
      if (snapshot.connectionState != ConnectionState.done) {
        return const Padding(
          padding: EdgeInsets.symmetric(vertical: 18),
          child: Center(child: CircularProgressIndicator()),
        );
      }
      if (snapshot.hasError) {
        return _InlineLoadError(
          message: 'Gönderimlerin alınamadı.',
          onRetry: () => setState(() => _future = _load()),
        );
      }
      final items = snapshot.data;
      if (items == null) {
        return _SignedOutPrompt(
          onTap: () => _go(context, SawFlawScreen.signIn),
        );
      }
      if (items.isEmpty) {
        return const _EmptyState(message: 'Henüz gönderim oluşturmadın.');
      }
      final visible = items.take(2).toList();
      return Column(
        children: [
          for (var index = 0; index < visible.length; index++) ...[
            if (index > 0) const SizedBox(height: 10),
            _HomeSubmissionTile(item: visible[index], onTap: widget.onOpenAll),
          ],
        ],
      );
    },
  );
}

class _InlineLoadError extends StatelessWidget {
  const _InlineLoadError({required this.message, required this.onRetry});
  final String message;
  final VoidCallback onRetry;

  @override
  Widget build(BuildContext context) => FigmaCard(
    color: SawFlawColors.paleAmber,
    child: Row(
      children: [
        Expanded(child: Text(message, style: const TextStyle(fontSize: 12))),
        TextButton(onPressed: onRetry, child: const Text('Yenile')),
      ],
    ),
  );
}

class _EmptyState extends StatelessWidget {
  const _EmptyState({required this.message});
  final String message;
  @override
  Widget build(BuildContext context) => FigmaCard(
    color: SawFlawColors.paleBlue,
    child: Text(
      message,
      style: const TextStyle(fontSize: 12, color: SawFlawColors.muted),
    ),
  );
}

class _SignedOutPrompt extends StatelessWidget {
  const _SignedOutPrompt({required this.onTap});
  final VoidCallback onTap;
  @override
  Widget build(BuildContext context) => FigmaCard(
    color: SawFlawColors.paleBlue,
    child: Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        const Text(
          'Kendi gönderimlerini görmek için giriş yap.',
          style: TextStyle(fontSize: 12, color: SawFlawColors.navy),
        ),
        const SizedBox(height: 6),
        Align(
          alignment: Alignment.centerRight,
          child: TextButton(onPressed: onTap, child: const Text('Giriş yap')),
        ),
      ],
    ),
  );
}

class PhotoSourceScreen extends StatefulWidget {
  const PhotoSourceScreen({super.key});

  @override
  State<PhotoSourceScreen> createState() => _PhotoSourceScreenState();
}

class _PhotoSourceScreenState extends State<PhotoSourceScreen> {
  bool _picking = false;

  Future<void> _pick(SawFlawPhotoSource source) async {
    if (_picking) return;
    setState(() => _picking = true);
    try {
      final photo = await SawFlawDependencies.of(
        context,
      ).draft.pickPhoto(source);
      if (!mounted) return;
      if (photo != null) {
        _go(context, SawFlawScreen.photoPreview);
      } else {
        setState(() => _picking = false);
      }
    } catch (error) {
      if (!mounted) return;
      setState(() => _picking = false);
      ScaffoldMessenger.of(
        context,
      ).showSnackBar(SnackBar(content: Text('Fotoğraf açılamadı: $error')));
    }
  }

  @override
  Widget build(BuildContext context) => Stack(
    children: [
      const HomeScreen(),
      const ModalBarrier(dismissible: false, color: Color(0x45152138)),
      Align(
        alignment: Alignment.bottomCenter,
        child: LayoutBuilder(
          builder: (context, constraints) {
            final scale = constraints.maxWidth / 393;
            return ConstrainedBox(
              constraints: BoxConstraints(minHeight: 347 * scale),
              child: Material(
                color: SawFlawColors.white,
                borderRadius: BorderRadius.vertical(
                  top: Radius.circular(25 * scale),
                ),
                clipBehavior: Clip.antiAlias,
                child: Padding(
                  padding: EdgeInsets.fromLTRB(
                    24 * scale,
                    12 * scale,
                    24 * scale,
                    18 * scale,
                  ),
                  child: Column(
                    mainAxisSize: MainAxisSize.min,
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Center(
                        child: Container(
                          width: 51 * scale,
                          height: 5 * scale,
                          decoration: BoxDecoration(
                            color: SawFlawColors.divider,
                            borderRadius: BorderRadius.circular(4 * scale),
                          ),
                        ),
                      ),
                      SizedBox(height: 25 * scale),
                      Text(
                        'Fotoğraf ekle',
                        style: TextStyle(
                          fontSize: 21 * scale,
                          height: 1.2,
                          fontWeight: FontWeight.w700,
                          color: SawFlawColors.navy,
                        ),
                      ),
                      SizedBox(height: 14 * scale),
                      Text(
                        'Fotoğraf çekerken güvenli bir yerde dur.',
                        style: TextStyle(
                          fontSize: 13 * scale,
                          height: 1.2,
                          color: SawFlawColors.muted,
                        ),
                      ),
                      SizedBox(height: 35 * scale),
                      _SourceOption(
                        label: 'Kamera ile çek',
                        onTap: () => _pick(SawFlawPhotoSource.camera),
                        scale: scale,
                      ),
                      SizedBox(height: 13 * scale),
                      _SourceOption(
                        label: 'Galeriden seç',
                        onTap: () => _pick(SawFlawPhotoSource.gallery),
                        scale: scale,
                      ),
                      SizedBox(height: 13 * scale),
                      SizedBox(
                        height: 57 * scale,
                        child: Material(
                          color: SawFlawColors.paleBlue,
                          borderRadius: BorderRadius.circular(13 * scale),
                          child: InkWell(
                            onTap: _picking
                                ? null
                                : () => Navigator.maybePop(context),
                            borderRadius: BorderRadius.circular(13 * scale),
                            child: Center(
                              child: _picking
                                  ? const SizedBox(
                                      width: 18,
                                      height: 18,
                                      child: CircularProgressIndicator(
                                        strokeWidth: 2,
                                      ),
                                    )
                                  : Text(
                                      'İptal',
                                      style: TextStyle(
                                        fontSize: 14 * scale,
                                        color: SawFlawColors.blue,
                                        fontWeight: FontWeight.w600,
                                      ),
                                    ),
                            ),
                          ),
                        ),
                      ),
                    ],
                  ),
                ),
              ),
            );
          },
        ),
      ),
    ],
  );
}

class _SourceOption extends StatelessWidget {
  const _SourceOption({
    required this.label,
    required this.onTap,
    required this.scale,
  });
  final String label;
  final VoidCallback onTap;
  final double scale;
  @override
  Widget build(BuildContext context) => Material(
    color: SawFlawColors.homeCanvas,
    borderRadius: BorderRadius.circular(13 * scale),
    child: InkWell(
      onTap: onTap,
      borderRadius: BorderRadius.circular(13 * scale),
      child: SizedBox(
        height: 57 * scale,
        child: Padding(
          padding: EdgeInsets.symmetric(horizontal: 21 * scale),
          child: Row(
            children: [
              Expanded(
                child: Text(
                  label,
                  style: TextStyle(
                    fontSize: 13 * scale,
                    fontWeight: FontWeight.w600,
                    color: SawFlawColors.navy,
                  ),
                ),
              ),
              Icon(
                Icons.chevron_right,
                color: SawFlawColors.muted,
                size: 19 * scale,
              ),
            ],
          ),
        ),
      ),
    ),
  );
}

class PhotoPreviewScreen extends StatelessWidget {
  const PhotoPreviewScreen({super.key});
  @override
  Widget build(BuildContext context) {
    final scale = _rev3ScreenScale(context);
    final draft = SawFlawDependencies.of(context).draft;
    return FigmaPage(
      title: 'Fotoğrafı kontrol et',
      showBack: true,
      backgroundColor: SawFlawColors.homeCanvas,
      childSpacings: [
        20 * scale,
        23 * scale,
        15 * scale,
        15 * scale,
        5 * scale,
      ],
      children: [
        _DraftPhoto(photo: draft.photo, height: 350 * scale, radius: 18),
        FigmaInfoBox(
          title: 'Çukurun net göründüğünden emin ol.',
          message: 'Bulanık görüntüler yanlış sonuca neden olabilir.',
          color: SawFlawColors.white,
          padding: EdgeInsets.fromLTRB(
            15 * scale,
            20 * scale,
            15 * scale,
            20 * scale,
          ),
        ),
        Row(
          children: [
            Expanded(
              child: FigmaSecondaryButton(
                label: 'Fotoğrafı değiştir',
                onPressed: () => _go(context, SawFlawScreen.photoSource),
                filled: true,
              ),
            ),
            const SizedBox(width: 10),
            Expanded(
              child: FigmaSecondaryButton(
                label: 'Yeniden çek',
                onPressed: () => _go(context, SawFlawScreen.photoSource),
                filled: true,
              ),
            ),
          ],
        ),
        SizedBox(height: 26 * scale),
        FigmaPrimaryButton(
          label: 'Fotoğrafı kullan',
          onPressed: () {
            if (draft.photo == null) {
              ScaffoldMessenger.of(context).showSnackBar(
                const SnackBar(
                  content: Text('Önce kamera veya galeriden bir fotoğraf seç.'),
                ),
              );
              return;
            }
            _go(context, SawFlawScreen.submissionPrep);
          },
          height: 56 * scale,
        ),
        const Center(
          child: Text(
            'Konumu doğruladıktan sonra fotoğraf gönderilir.',
            textAlign: TextAlign.center,
            style: TextStyle(fontSize: 11, color: SawFlawColors.muted),
          ),
        ),
      ],
    );
  }
}

class _DraftPhoto extends StatelessWidget {
  const _DraftPhoto({
    required this.photo,
    required this.height,
    this.radius = 15,
  });
  final XFile? photo;
  final double height;
  final double radius;

  @override
  Widget build(BuildContext context) {
    if (photo == null) return FigmaPhoto(height: height, radius: radius);
    return ClipRRect(
      borderRadius: BorderRadius.circular(radius),
      child: SizedBox(
        width: double.infinity,
        height: height,
        child: Image.file(
          File(photo!.path),
          fit: BoxFit.cover,
          errorBuilder: (_, _, _) => FigmaPhoto(height: height, radius: radius),
        ),
      ),
    );
  }
}

class SubmissionPrepScreen extends StatelessWidget {
  const SubmissionPrepScreen({super.key});
  @override
  Widget build(BuildContext context) {
    final scale = _rev3ScreenScale(context);
    final draft = SawFlawDependencies.of(context).draft;
    return FigmaPage(
      title: 'Gönderimi hazırla',
      backgroundColor: SawFlawColors.homeCanvas,
      bodyGap: 23 * scale,
      childSpacings: [
        28 * scale,
        33 * scale,
        27 * scale,
        28 * scale,
        32 * scale,
      ],
      children: [
        FigmaCard(
          padding: EdgeInsets.all(10 * scale),
          child: _DraftPhoto(
            photo: draft.photo,
            height: 156 * scale,
            radius: 11,
          ),
        ),
        const _PrepReadyCard(),
        _ObservationPreview(
          flatTags: true,
          tagSpacing: 18 * scale,
          tagHeight: 42 * scale,
        ),
        _LocationActionCard(
          title: 'Konum seç / düzelt',
          subtitle: 'EXIF yoksa konum ayrıca seçilir.',
          onTap: () => _go(context, SawFlawScreen.locationSelect),
          showLeadingIcon: false,
          showTrailingIcon: false,
          verticalPadding: 18 * scale,
        ),
        const _StaticNotePreview(hint: 'Kısa açıklama ekle...'),
        FigmaPrimaryButton(
          label: 'Konumu Doğrula',
          onPressed: () => _go(context, SawFlawScreen.locationSelect),
          height: 50 * scale,
        ),
      ],
    );
  }
}

class _ObservationPreview extends StatelessWidget {
  const _ObservationPreview({
    this.flatTags = false,
    this.tagSpacing = 14,
    this.tagHeight = 42,
  });
  final bool flatTags;
  final double tagSpacing;
  final double tagHeight;
  @override
  Widget build(BuildContext context) => Column(
    crossAxisAlignment: CrossAxisAlignment.start,
    children: [
      const Text(
        'Gözlem etiketi (taslak, isteğe bağlı)',
        style: TextStyle(fontSize: 15, fontWeight: FontWeight.w600),
      ),
      const SizedBox(height: 4),
      const Text(
        'Kişisel görüş · risk puanı değildir',
        style: TextStyle(fontSize: 12, color: SawFlawColors.muted),
      ),
      SizedBox(height: tagSpacing),
      Row(
        children: [
          Expanded(
            child: _StaticTag(
              label: 'Bozulma',
              flat: flatTags,
              height: tagHeight,
            ),
          ),
          const SizedBox(width: 8),
          Expanded(
            child: _StaticTag(
              label: 'Sürüş riski',
              selected: true,
              flat: flatTags,
              height: tagHeight,
            ),
          ),
          const SizedBox(width: 8),
          Expanded(
            child: _StaticTag(label: 'Acil', flat: flatTags, height: tagHeight),
          ),
        ],
      ),
    ],
  );
}

class _StaticTag extends StatelessWidget {
  const _StaticTag({
    required this.label,
    this.selected = false,
    this.flat = false,
    this.height = 42,
  });
  final String label;
  final bool selected;
  final bool flat;
  final double height;
  @override
  Widget build(BuildContext context) => Container(
    height: height,
    alignment: Alignment.center,
    decoration: BoxDecoration(
      color: selected ? SawFlawColors.paleBlue : Colors.white,
      borderRadius: BorderRadius.circular(12),
      border: selected || flat
          ? null
          : Border.all(color: SawFlawColors.outline),
    ),
    child: Text(
      label,
      textAlign: TextAlign.center,
      style: TextStyle(
        fontSize: 11,
        fontWeight: FontWeight.w600,
        color: selected ? SawFlawColors.blue : SawFlawColors.muted,
      ),
    ),
  );
}

class _LocationActionCard extends StatelessWidget {
  const _LocationActionCard({
    required this.title,
    required this.subtitle,
    required this.onTap,
    this.showLeadingIcon = true,
    this.showTrailingIcon = true,
    this.leadingIcon = Icons.place_outlined,
    this.verticalPadding = 16,
  });
  final String title;
  final String subtitle;
  final VoidCallback onTap;
  final bool showLeadingIcon;
  final bool showTrailingIcon;
  final IconData leadingIcon;
  final double verticalPadding;
  @override
  Widget build(BuildContext context) => Material(
    color: Colors.white,
    borderRadius: BorderRadius.circular(14),
    child: InkWell(
      onTap: onTap,
      borderRadius: BorderRadius.circular(14),
      child: Padding(
        padding: EdgeInsets.symmetric(
          horizontal: 14,
          vertical: verticalPadding,
        ),
        child: Row(
          children: [
            if (showLeadingIcon) ...[
              Icon(leadingIcon, size: 16, color: SawFlawColors.muted),
              const SizedBox(width: 7),
            ],
            Expanded(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text(
                    title,
                    style: const TextStyle(
                      fontSize: 12,
                      fontWeight: FontWeight.w600,
                    ),
                  ),
                  const SizedBox(height: 6),
                  Text(
                    subtitle,
                    style: const TextStyle(
                      fontSize: 11,
                      color: SawFlawColors.muted,
                    ),
                  ),
                ],
              ),
            ),
            if (showTrailingIcon)
              const Icon(
                Icons.chevron_right,
                size: 18,
                color: SawFlawColors.muted,
              ),
          ],
        ),
      ),
    ),
  );
}

class _StaticNotePreview extends StatelessWidget {
  const _StaticNotePreview({required this.hint, this.labelSpacing = 12});
  final String hint;
  final double labelSpacing;
  @override
  Widget build(BuildContext context) => Column(
    crossAxisAlignment: CrossAxisAlignment.start,
    children: [
      const Text(
        'Not (isteğe bağlı)',
        style: TextStyle(fontSize: 12, fontWeight: FontWeight.w600),
      ),
      SizedBox(height: labelSpacing),
      Container(
        width: double.infinity,
        padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 18),
        decoration: BoxDecoration(
          color: Colors.white,
          borderRadius: BorderRadius.circular(12),
        ),
        child: Text(
          hint,
          style: const TextStyle(fontSize: 12, color: SawFlawColors.muted),
        ),
      ),
    ],
  );
}

class _PrepReadyCard extends StatelessWidget {
  const _PrepReadyCard();
  @override
  Widget build(BuildContext context) => Container(
    width: double.infinity,
    padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 18),
    decoration: BoxDecoration(
      color: SawFlawColors.paleBlue,
      borderRadius: BorderRadius.circular(14),
    ),
    child: const Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        Text(
          'Fotoğraf gönderime hazır',
          style: TextStyle(
            fontSize: 13,
            fontWeight: FontWeight.w600,
            color: SawFlawColors.blue,
          ),
        ),
        SizedBox(height: 6),
        Text(
          'AI analizi yüklemeden sonra yapılacak.',
          style: TextStyle(fontSize: 11, color: SawFlawColors.muted),
        ),
      ],
    ),
  );
}

class AnalysisResultScreen extends StatelessWidget {
  const AnalysisResultScreen({super.key});
  @override
  Widget build(BuildContext context) => FigmaPage(
    title: 'Analiz detayı',
    children: [
      const _DetectedPhoto(),
      const _AnalysisSummaryCard(),
      const _ObservationPreview(),
      _LocationActionCard(
        title: 'Konum seç / düzenle',
        subtitle: 'Bildirim konumunu onayla',
        onTap: () => _go(context, SawFlawScreen.locationSelect),
      ),
      const _StaticNotePreview(hint: 'İsteğe bağlı kısa açıklama ekle...'),
      FigmaPrimaryButton(
        label: 'Konumu incele',
        onPressed: () => _go(context, SawFlawScreen.locationSelect),
      ),
    ],
  );
}

class _DetectedPhoto extends StatelessWidget {
  const _DetectedPhoto();
  @override
  Widget build(BuildContext context) => SizedBox(
    height: 242,
    child: Stack(
      fit: StackFit.expand,
      children: [
        const FigmaPhoto(height: 242, radius: 16),
        Positioned(
          left: 64,
          top: 48,
          width: 220,
          height: 104,
          child: Container(
            decoration: BoxDecoration(
              border: Border.all(color: SawFlawColors.blue, width: 2),
              borderRadius: BorderRadius.circular(4),
            ),
          ),
        ),
        Positioned(
          left: 64,
          top: 39,
          child: Container(
            padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 5),
            decoration: const BoxDecoration(
              color: SawFlawColors.blue,
              borderRadius: BorderRadius.vertical(top: Radius.circular(10)),
            ),
            child: const Text(
              'Çukur',
              style: TextStyle(
                fontSize: 10,
                fontWeight: FontWeight.w600,
                color: Colors.white,
              ),
            ),
          ),
        ),
      ],
    ),
  );
}

class _AnalysisSummaryCard extends StatelessWidget {
  const _AnalysisSummaryCard();
  @override
  Widget build(BuildContext context) => const FigmaCard(
    child: Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        Row(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Expanded(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text(
                    'TESPİT',
                    style: TextStyle(
                      fontSize: 10,
                      fontWeight: FontWeight.w700,
                      color: SawFlawColors.muted,
                    ),
                  ),
                  SizedBox(height: 5),
                  Text(
                    'Çukur',
                    style: TextStyle(fontSize: 16, fontWeight: FontWeight.w700),
                  ),
                ],
              ),
            ),
            Expanded(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text(
                    'MODEL GÜVENİ',
                    style: TextStyle(
                      fontSize: 10,
                      fontWeight: FontWeight.w700,
                      color: SawFlawColors.muted,
                    ),
                  ),
                  SizedBox(height: 5),
                  Text(
                    '%92',
                    style: TextStyle(
                      fontSize: 16,
                      fontWeight: FontWeight.w700,
                      color: SawFlawColors.blue,
                    ),
                  ),
                ],
              ),
            ),
          ],
        ),
        SizedBox(height: 8),
        Text(
          'Güven oranı hasarın şiddetini ölçmez.',
          style: TextStyle(fontSize: 11, color: SawFlawColors.muted),
        ),
      ],
    ),
  );
}

class NoDetectionScreen extends StatelessWidget {
  const NoDetectionScreen({super.key});
  @override
  Widget build(BuildContext context) => FigmaPage(
    title: 'İnceleme durumu',
    children: [
      const SizedBox(height: 62),
      Center(
        child: Stack(
          alignment: Alignment.center,
          children: [
            figmaAsset('ac6c59bc4e7daf7a.svg', width: 100, height: 100),
            const Text(
              '?',
              style: TextStyle(
                fontSize: 52,
                fontWeight: FontWeight.w700,
                color: SawFlawColors.amber,
              ),
            ),
          ],
        ),
      ),
      const SizedBox(height: 12),
      const Text(
        'İncelemeye yönlendirildi',
        textAlign: TextAlign.center,
        style: TextStyle(fontSize: 20, fontWeight: FontWeight.w700),
      ),
      const Text(
        'Çukur bulunamadı; otomatik ret yok. Bir yönetici kaydı inceleyecek.',
        textAlign: TextAlign.center,
        style: TextStyle(
          fontSize: 13,
          height: 1.45,
          color: SawFlawColors.muted,
        ),
      ),
      const SizedBox(height: 95),
      FigmaPrimaryButton(
        label: 'Farklı fotoğraf seç',
        onPressed: () => _go(context, SawFlawScreen.photoSource),
      ),
      FigmaSecondaryButton(
        label: 'Bildirimlerimde görüntüle',
        onPressed: () => _go(context, SawFlawScreen.notificationsAll),
      ),
    ],
  );
}

class LocationSelectScreen extends StatefulWidget {
  const LocationSelectScreen({super.key});

  @override
  State<LocationSelectScreen> createState() => _LocationSelectScreenState();
}

class _LocationSelectScreenState extends State<LocationSelectScreen> {
  final MapController _mapController = MapController();
  bool _locating = false;
  String? _locationError;

  Future<void> _useGps() async {
    if (_locating) return;
    setState(() {
      _locating = true;
      _locationError = null;
    });
    try {
      final draft = SawFlawDependencies.of(context).draft;
      final point = await draft.useDeviceLocation();
      if (!mounted) return;
      _mapController.move(point, 16);
      setState(() {});
    } catch (error) {
      if (!mounted) return;
      setState(() => _locationError = error.toString());
    } finally {
      if (mounted) setState(() => _locating = false);
    }
  }

  void _selectManualPoint(LatLng point) {
    SawFlawDependencies.of(context).draft.chooseManualPin(point);
    setState(() => _locationError = null);
  }

  String _coordinateLabel(LatLng? point) {
    if (point == null) return 'Haritada pin seç veya GPS konumunu al.';
    return '${point.latitude.toStringAsFixed(5)}, ${point.longitude.toStringAsFixed(5)}';
  }

  @override
  Widget build(BuildContext context) {
    final deps = SawFlawDependencies.of(context);
    final draft = deps.draft;
    final initialPoint = draft.selectedPoint ?? const LatLng(39, 35);
    return Scaffold(
      backgroundColor: SawFlawColors.pageCanvas,
      body: SafeArea(
        child: Column(
          children: [
            const SizedBox(height: 14),
            Padding(
              padding: const EdgeInsets.symmetric(horizontal: 22),
              child: Row(
                children: [
                  InkWell(
                    onTap: () => Navigator.maybePop(context),
                    child: const Icon(Icons.chevron_left, size: 26),
                  ),
                  const SizedBox(width: 8),
                  const Text(
                    'Konum seç',
                    style: TextStyle(fontSize: 20, fontWeight: FontWeight.w700),
                  ),
                ],
              ),
            ),
            const SizedBox(height: 20),
            Expanded(
              child: ListView(
                padding: const EdgeInsets.symmetric(horizontal: 22),
                children: [
                  TextField(
                    decoration: const InputDecoration(
                      prefixIcon: Icon(Icons.search),
                      hintText: 'Adres veya yer ara',
                    ),
                    onSubmitted: (value) {
                      final parts = value
                          .split(',')
                          .map((part) => double.tryParse(part.trim()))
                          .toList();
                      if (parts.length == 2 &&
                          parts.every((part) => part != null)) {
                        final point = LatLng(parts[0]!, parts[1]!);
                        if (point.latitude >= -90 &&
                            point.latitude <= 90 &&
                            point.longitude >= -180 &&
                            point.longitude <= 180) {
                          _selectManualPoint(point);
                          _mapController.move(point, 15);
                          return;
                        }
                      }
                      setState(
                        () => _locationError =
                            'Adres arama servisi yok. Haritada pin seç veya enlem, boylam gir.',
                      );
                    },
                  ),
                  const SizedBox(height: 22),
                  ClipRRect(
                    borderRadius: BorderRadius.circular(13),
                    child: SizedBox(
                      key: const ValueKey('location-map'),
                      height: 422,
                      child: Stack(
                        fit: StackFit.expand,
                        children: [
                          SawFlawMap(
                            config: deps.api.config,
                            mapController: _mapController,
                            initialCenter: initialPoint,
                            initialZoom: draft.selectedPoint == null ? 6.1 : 15,
                            selectedPoint: draft.selectedPoint,
                            onMapTap: _selectManualPoint,
                          ),
                          Center(
                            child: GestureDetector(
                              key: const ValueKey('location-grid-pin'),
                              behavior: HitTestBehavior.opaque,
                              onTap: () => _selectManualPoint(
                                _mapController.camera.center,
                              ),
                              child: Container(
                                width: 58,
                                height: 58,
                                alignment: Alignment.center,
                                decoration: const BoxDecoration(
                                  color: Color(0xBFC8DFFF),
                                  shape: BoxShape.circle,
                                ),
                                child: const Icon(
                                  Icons.add_location_alt,
                                  size: 30,
                                  color: SawFlawColors.blue,
                                ),
                              ),
                            ),
                          ),
                          Positioned(
                            right: 12,
                            bottom: 38,
                            child: FloatingActionButton.small(
                              heroTag: 'location-current-position',
                              backgroundColor: Colors.white,
                              foregroundColor: SawFlawColors.blue,
                              onPressed:
                                  _locating || draft.captureSource == 'gallery'
                                  ? null
                                  : _useGps,
                              child: _locating
                                  ? const SizedBox(
                                      width: 18,
                                      height: 18,
                                      child: CircularProgressIndicator(
                                        strokeWidth: 2,
                                      ),
                                    )
                                  : const Icon(Icons.my_location),
                            ),
                          ),
                          if (draft.selectedPoint == null)
                            const Positioned(
                              top: 8,
                              left: 8,
                              child: IgnorePointer(
                                child: Chip(
                                  label: Text('Haritaya dokunarak pin seç'),
                                ),
                              ),
                            ),
                        ],
                      ),
                    ),
                  ),
                  const SizedBox(height: 17),
                  FigmaCard(
                    padding: const EdgeInsets.symmetric(
                      horizontal: 16,
                      vertical: 19,
                    ),
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        const Text(
                          'Seçili konum',
                          style: TextStyle(
                            fontSize: 12,
                            color: SawFlawColors.muted,
                          ),
                        ),
                        const SizedBox(height: 6),
                        Text(
                          _coordinateLabel(draft.selectedPoint),
                          style: const TextStyle(fontWeight: FontWeight.w700),
                        ),
                        const SizedBox(height: 5),
                        Text(
                          draft.captureSource == 'gallery'
                              ? 'Galeri fotoğrafı için çekim konumunu elle pinle.'
                              : draft.selectedPoint == null
                              ? 'GPS yoksa konumu elle belirle.'
                              : draft.isManualPin
                              ? 'Elle seçilen pin'
                              : 'GPS doğruluğu: ${draft.accuracyMeters?.toStringAsFixed(0) ?? '—'} m',
                          style: const TextStyle(
                            fontSize: 11,
                            color: SawFlawColors.muted,
                          ),
                        ),
                        if (_locationError != null) ...[
                          const SizedBox(height: 8),
                          Text(
                            _locationError!,
                            style: const TextStyle(
                              fontSize: 11,
                              color: SawFlawColors.amber,
                            ),
                          ),
                        ],
                      ],
                    ),
                  ),
                  const SizedBox(height: 23),
                  FigmaPrimaryButton(
                    key: const ValueKey('confirm-location'),
                    label: 'Konumu onayla',
                    onPressed: () {
                      if (draft.selectedPoint == null) {
                        setState(
                          () => _locationError =
                              'Devam etmek için GPS konumu al veya haritada pin seç.',
                        );
                        return;
                      }
                      _go(context, SawFlawScreen.submissionSummary);
                    },
                  ),
                ],
              ),
            ),
          ],
        ),
      ),
    );
  }
}

class LocationPermissionScreen extends StatelessWidget {
  const LocationPermissionScreen({super.key});
  @override
  Widget build(BuildContext context) => Stack(
    children: [
      const LocationSelectScreen(),
      const ModalBarrier(dismissible: false, color: Color(0x66081320)),
      Align(
        alignment: Alignment.bottomCenter,
        child: SafeArea(
          top: false,
          child: FigmaCard(
            padding: const EdgeInsets.all(22),
            child: Column(
              mainAxisSize: MainAxisSize.min,
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                const Text(
                  'Konum izni verilmedi',
                  style: TextStyle(fontSize: 19, fontWeight: FontWeight.w700),
                ),
                const SizedBox(height: 7),
                const Text(
                  'Yolu harita üzerinden elle işaretleyebilirsin.',
                  style: TextStyle(fontSize: 12, color: SawFlawColors.muted),
                ),
                const SizedBox(height: 17),
                FigmaPrimaryButton(
                  label: 'Konumu elle seç',
                  onPressed: () => Navigator.maybePop(context),
                ),
                FigmaSecondaryButton(
                  label: 'Tekrar dene',
                  onPressed: () => Navigator.maybePop(context),
                ),
                Center(
                  child: TextButton(
                    onPressed: () => Navigator.maybePop(context),
                    child: const Text('İptal'),
                  ),
                ),
              ],
            ),
          ),
        ),
      ),
    ],
  );
}

class PhotoReceivedScreen extends StatelessWidget {
  const PhotoReceivedScreen({super.key, this.receipt});
  final UploadReceipt? receipt;
  @override
  Widget build(BuildContext context) => FigmaPage(
    title: 'Fotoğrafın alındı',
    showBack: false,
    children: [
      Center(
        child: Stack(
          alignment: Alignment.center,
          children: [
            figmaAsset('d3e65013faab08ed.svg', width: 106, height: 106),
            const Icon(Icons.check, size: 48, color: SawFlawColors.green),
          ],
        ),
      ),
      const Text(
        'Kaydedildi. İşlem arka planda sürüyor.',
        textAlign: TextAlign.center,
        style: TextStyle(fontSize: 13, color: SawFlawColors.muted),
      ),
      const FigmaPhoto(height: 212),
      FigmaCard(
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(
              'Gönderim #${receipt == null ? '—' : _shortId(receipt!.submissionId)}',
              style: const TextStyle(fontWeight: FontWeight.w700),
            ),
            const SizedBox(height: 8),
            const Text(
              'Konum  Gönderimle birlikte kaydedildi',
              style: TextStyle(fontSize: 12),
            ),
            const SizedBox(height: 8),
            Text(
              'Analiz  ${receipt?.processingStatus ?? 'Bilinmiyor'}',
              style: const TextStyle(fontSize: 12),
            ),
            const SizedBox(height: 8),
            Text(
              'Durum  ${receipt == null ? 'Bilinmiyor' : _publicationLabel(receipt!.publicationStatus)}',
              style: const TextStyle(fontSize: 12),
            ),
          ],
        ),
      ),
      FigmaPrimaryButton(
        label: 'Yeni bildirim oluştur',
        onPressed: () => _go(context, SawFlawScreen.photoSource),
      ),
      FigmaSecondaryButton(
        label: 'Ana sayfaya dön',
        onPressed: () => Navigator.popUntil(context, (route) => route.isFirst),
      ),
    ],
  );
}

class AsyncErrorScreen extends StatelessWidget {
  const AsyncErrorScreen({super.key});
  @override
  Widget build(BuildContext context) => FigmaPage(
    title: 'İşlem durumu',
    children: [
      const FigmaPhoto(height: 270),
      const FigmaInfoBox(
        title: 'Analiz tamamlanamadı',
        message: 'Fotoğrafın saklı; sunucu yeniden deneyecek.',
      ),
      FigmaPrimaryButton(
        label: 'Durumu Bildirimlerim’de gör',
        onPressed: () => _go(context, SawFlawScreen.notificationsAll),
      ),
      FigmaSecondaryButton(
        label: 'Yeni fotoğraf gönder',
        onPressed: () => _go(context, SawFlawScreen.photoSource),
      ),
      Center(
        child: TextButton(
          onPressed: () => Navigator.maybePop(context),
          child: const Text('Kapat'),
        ),
      ),
    ],
  );
}

class HowItWorksOverlayScreen extends StatelessWidget {
  const HowItWorksOverlayScreen({super.key});
  @override
  Widget build(BuildContext context) => Stack(
    children: [
      const HomeScreen(),
      const ModalBarrier(dismissible: false, color: Color(0x66081320)),
      Align(
        alignment: Alignment.bottomCenter,
        child: SafeArea(
          top: false,
          child: Material(
            color: Colors.white,
            borderRadius: const BorderRadius.vertical(top: Radius.circular(20)),
            child: FigmaCard(
              padding: const EdgeInsets.fromLTRB(22, 20, 22, 18),
              child: Column(
                mainAxisSize: MainAxisSize.min,
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Row(
                    children: [
                      const Expanded(
                        child: Text(
                          'Nasıl çalışır?',
                          style: TextStyle(
                            fontSize: 20,
                            fontWeight: FontWeight.w700,
                          ),
                        ),
                      ),
                      IconButton(
                        onPressed: () => Navigator.maybePop(context),
                        icon: const Icon(Icons.close),
                      ),
                    ],
                  ),
                  const Text(
                    'Fotoğraf yüklenir ve durum takip edilir.',
                    style: TextStyle(fontSize: 12, color: SawFlawColors.muted),
                  ),
                  const SizedBox(height: 16),
                  const _StepRow(number: '1', text: 'Fotoğraf seç veya çek'),
                  const _StepRow(number: '2', text: 'Konumu doğrula ve gönder'),
                  const _StepRow(
                    number: '3',
                    text: 'Sonucu Bildirimlerim’de izle',
                  ),
                  const SizedBox(height: 8),
                ],
              ),
            ),
          ),
        ),
      ),
    ],
  );
}

class _StepRow extends StatelessWidget {
  const _StepRow({required this.number, required this.text});
  final String number;
  final String text;
  @override
  Widget build(BuildContext context) => Padding(
    padding: const EdgeInsets.symmetric(vertical: 8),
    child: Row(
      children: [
        CircleAvatar(
          radius: 13,
          backgroundColor: SawFlawColors.paleBlue,
          child: Text(
            number,
            style: const TextStyle(
              fontSize: 12,
              color: SawFlawColors.blue,
              fontWeight: FontWeight.w700,
            ),
          ),
        ),
        const SizedBox(width: 12),
        Expanded(
          child: Text(
            text,
            style: const TextStyle(fontSize: 13, fontWeight: FontWeight.w600),
          ),
        ),
      ],
    ),
  );
}

class HowItWorksScreen extends StatelessWidget {
  const HowItWorksScreen({super.key});
  @override
  Widget build(BuildContext context) => FigmaPage(
    title: 'İşlemin nasıl ilerler?',
    showBack: false,
    children: [
      const SizedBox(height: 60),
      const FigmaInfoBox(
        title: 'Fotoğraf kaydedilir.',
        message:
            'İç analiz servisi arka planda çalışır. Sonucu Bildirimlerim ve Bildirim Merkezi’nde izle.',
      ),
      const _StepRow(number: '1', text: 'Fotoğraf seç veya çek'),
      const _StepRow(number: '2', text: 'Konumu doğrula ve gönder'),
      const _StepRow(number: '3', text: 'Sonucu Bildirimlerim’de izle'),
      FigmaPrimaryButton(
        label: 'Ana sayfaya dön',
        onPressed: () => Navigator.popUntil(context, (route) => route.isFirst),
      ),
    ],
  );
}

class SubmissionSummaryScreen extends StatefulWidget {
  const SubmissionSummaryScreen({super.key});

  @override
  State<SubmissionSummaryScreen> createState() =>
      _SubmissionSummaryScreenState();
}

class _SubmissionSummaryScreenState extends State<SubmissionSummaryScreen> {
  bool _sending = false;
  String? _error;

  Future<void> _submit() async {
    if (_sending) return;
    final deps = SawFlawDependencies.of(context);
    final draft = deps.draft;
    final point = draft.selectedPoint;
    if (draft.photo == null || point == null || draft.captureSource == null) {
      setState(() => _error = 'Fotoğraf ve konum seçimi gerekli.');
      return;
    }
    if (draft.captureSource == 'gallery' && !draft.isManualPin) {
      setState(
        () => _error =
            'Galeri fotoğrafı için çekim konumunu haritada elle pinle.',
      );
      return;
    }
    setState(() {
      _sending = true;
      _error = null;
    });
    try {
      if (!await deps.api.hasSession()) {
        if (!mounted) return;
        setState(() => _sending = false);
        ScaffoldMessenger.of(context).showSnackBar(
          const SnackBar(content: Text('Fotoğraf göndermek için giriş yap.')),
        );
        _go(context, SawFlawScreen.signIn);
        return;
      }
      final receipt = await deps.api.uploadPhoto(
        photo: draft.photo!,
        idempotencyKey: draft.idempotencyKey,
        captureSource: draft.captureSource!,
        locationSource: draft.locationSource,
        latitude: point.latitude,
        longitude: point.longitude,
        accuracyMeters: draft.accuracyMeters,
        capturedAt: draft.capturedAt,
        measuredAt: draft.measuredAt,
      );
      if (!mounted) return;
      setState(() => _sending = false);
      Navigator.pushNamed(
        context,
        SawFlawScreen.photoReceived.route,
        arguments: receipt,
      );
    } catch (error) {
      if (!mounted) return;
      setState(() {
        _sending = false;
        _error = error.toString();
      });
    }
  }

  @override
  Widget build(BuildContext context) {
    final scale = _rev3ScreenScale(context);
    final draft = SawFlawDependencies.of(context).draft;
    return FigmaPage(
      title: 'Gönderim özeti',
      backgroundColor: SawFlawColors.homeCanvas,
      bodyGap: 17 * scale,
      childSpacings: [
        18 * scale,
        15 * scale,
        16 * scale,
        4 * scale,
        24 * scale,
      ],
      children: [
        _DraftPhoto(photo: draft.photo, height: 242 * scale, radius: 15),
        FigmaCard(
          padding: EdgeInsets.symmetric(
            horizontal: 16 * scale,
            vertical: 21 * scale,
          ),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Row(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Expanded(
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Text(
                          'FOTOĞRAF',
                          style: TextStyle(
                            fontSize: 10 * scale,
                            fontWeight: FontWeight.w700,
                            color: SawFlawColors.muted,
                          ),
                        ),
                        SizedBox(height: 5 * scale),
                        Text(
                          'Hazır',
                          style: TextStyle(
                            fontSize: 16 * scale,
                            fontWeight: FontWeight.w700,
                          ),
                        ),
                      ],
                    ),
                  ),
                  Expanded(
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Text(
                          'YOLO ANALİZİ',
                          style: TextStyle(
                            fontSize: 10 * scale,
                            fontWeight: FontWeight.w700,
                            color: SawFlawColors.muted,
                          ),
                        ),
                        SizedBox(height: 5 * scale),
                        Text(
                          'Sonradan',
                          style: TextStyle(
                            fontSize: 16 * scale,
                            fontWeight: FontWeight.w700,
                            color: SawFlawColors.blue,
                          ),
                        ),
                      ],
                    ),
                  ),
                ],
              ),
              SizedBox(height: 10 * scale),
              Text(
                'Analiz, fotoğraf kaydından sonra yapılır.',
                style: TextStyle(
                  fontSize: 11 * scale,
                  color: SawFlawColors.muted,
                ),
              ),
            ],
          ),
        ),
        _ObservationPreview(tagSpacing: 20 * scale, tagHeight: 42 * scale),
        _LocationActionCard(
          title: 'Konumu değiştir',
          subtitle: draft.selectedPoint == null
              ? 'Konum seçilmedi'
              : '${draft.selectedPoint!.latitude.toStringAsFixed(5)}, ${draft.selectedPoint!.longitude.toStringAsFixed(5)}${draft.isManualPin ? ' · Elle seçildi' : ' · GPS'}',
          onTap: () => _go(context, SawFlawScreen.locationSelect),
          leadingIcon: Icons.gps_fixed,
          verticalPadding: 16 * scale,
        ),
        const _StaticNotePreview(
          hint: 'İsteğe bağlı kısa açıklama ekle...',
          labelSpacing: 0,
        ),
        FigmaPrimaryButton(
          label: 'Fotoğrafı gönder',
          onPressed: _submit,
          height: 56 * scale,
        ),
        if (_sending) const Center(child: CircularProgressIndicator()),
        if (_error != null)
          FigmaInfoBox(
            title: 'Gönderim tamamlanamadı',
            message: _error!,
            color: SawFlawColors.paleAmber,
          ),
      ],
    );
  }
}

class ProfileScreen extends StatefulWidget {
  const ProfileScreen({super.key});

  @override
  State<ProfileScreen> createState() => _ProfileScreenState();
}

class _ProfileScreenState extends State<ProfileScreen> {
  Future<List<OwnedSubmission>?>? _future;

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    _future ??= _load();
  }

  Future<List<OwnedSubmission>?> _load() async {
    final api = SawFlawDependencies.of(context).api;
    if (!await api.hasSession()) return null;
    return api.getMySubmissions();
  }

  Future<void> _signOut() async {
    await SawFlawDependencies.of(context).api.signOut();
    if (!mounted) return;
    setState(() => _future = _load());
  }

  @override
  Widget build(BuildContext context) => FutureBuilder<List<OwnedSubmission>?>(
    future: _future,
    builder: (context, snapshot) {
      final items = snapshot.data;
      final signedOut =
          snapshot.connectionState == ConnectionState.done &&
          items == null &&
          !snapshot.hasError;
      return FigmaPage(
        title: 'Profil',
        subtitle: 'Bildirimlerini buradan takip et',
        showBack: false,
        bottomNavigation: true,
        activeTab: SawFlawTab.profile,
        children: [
          FigmaCard(
            child: Row(
              children: [
                figmaAsset('9b379049bd0566fb.svg', width: 54, height: 54),
                const SizedBox(width: 13),
                Expanded(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Text(
                        signedOut ? 'Ziyaretçi' : 'Kullanıcı',
                        style: const TextStyle(
                          fontSize: 16,
                          fontWeight: FontWeight.w700,
                        ),
                      ),
                      const SizedBox(height: 4),
                      Text(
                        signedOut
                            ? 'Kendi gönderimlerini görmek için giriş yap.'
                            : 'Bildirim geçmişin ve durumları',
                        style: const TextStyle(
                          fontSize: 11,
                          color: SawFlawColors.muted,
                        ),
                      ),
                    ],
                  ),
                ),
                const Icon(Icons.chevron_right, color: SawFlawColors.muted),
              ],
            ),
          ),
          if (snapshot.connectionState != ConnectionState.done)
            const Center(child: CircularProgressIndicator())
          else if (snapshot.hasError)
            _InlineLoadError(
              message: 'Profil kayıtları alınamadı.',
              onRetry: () => setState(() => _future = _load()),
            )
          else if (signedOut)
            _SignedOutPrompt(onTap: () => _go(context, SawFlawScreen.signIn))
          else ...[
            Row(
              children: [
                Expanded(
                  child: _ProfileMetric(
                    number: '${items!.length}',
                    label: 'Toplam',
                  ),
                ),
                const SizedBox(width: 9),
                Expanded(
                  child: _ProfileMetric(
                    number:
                        '${items.where((item) => item.publicationStatus.toLowerCase() == 'review').length}',
                    label: 'İnceleme',
                  ),
                ),
                const SizedBox(width: 9),
                Expanded(
                  child: _ProfileMetric(
                    number:
                        '${items.where((item) => item.processingStatus.toLowerCase() == 'queued').length}',
                    label: 'Sırada',
                  ),
                ),
              ],
            ),
            _ProfileAction(
              icon: Icons.list_alt_outlined,
              title: 'Bildirimlerim',
              subtitle: 'Gönderilerin ve sunucu durumları',
              onTap: () => _go(context, SawFlawScreen.notificationsAll),
            ),
            const Text(
              'Son bildirimim',
              style: TextStyle(fontSize: 15, fontWeight: FontWeight.w700),
            ),
            if (items.isEmpty)
              const _EmptyState(message: 'Henüz gönderim oluşturmadın.')
            else
              _HomeSubmissionTile(
                item: items.first,
                onTap: () => Navigator.pushNamed(
                  context,
                  SawFlawScreen.notificationReceivedDetail.route,
                  arguments: items.first.id,
                ),
              ),
          ],
          _ProfileAction(
            icon: Icons.settings_outlined,
            title: 'Hesap ve ayarlar',
            subtitle: 'Gizlilik, bildirim ve oturum tercihleri',
            onTap: () => _go(context, SawFlawScreen.settings),
          ),
          if (!signedOut &&
              snapshot.connectionState == ConnectionState.done &&
              !snapshot.hasError)
            Align(
              alignment: Alignment.centerRight,
              child: TextButton(
                onPressed: _signOut,
                child: const Text('Oturumu kapat'),
              ),
            ),
          const FigmaInfoBox(
            title: 'Özel gönderim geçmişin',
            message: 'Bu kayıtları yalnızca hesabınla görüntüleyebilirsin.',
          ),
        ],
      );
    },
  );
}

class _ProfileMetric extends StatelessWidget {
  const _ProfileMetric({required this.number, required this.label});
  final String number;
  final String label;
  @override
  Widget build(BuildContext context) => FigmaCard(
    padding: const EdgeInsets.symmetric(vertical: 13),
    child: Column(
      children: [
        Text(
          number,
          style: const TextStyle(
            fontSize: 20,
            fontWeight: FontWeight.w700,
            color: SawFlawColors.blue,
          ),
        ),
        const SizedBox(height: 3),
        Text(
          label,
          style: const TextStyle(fontSize: 10, color: SawFlawColors.muted),
        ),
      ],
    ),
  );
}

class _ProfileAction extends StatelessWidget {
  const _ProfileAction({
    required this.icon,
    required this.title,
    required this.subtitle,
    required this.onTap,
  });
  final IconData icon;
  final String title;
  final String subtitle;
  final VoidCallback onTap;
  @override
  Widget build(BuildContext context) => Material(
    color: Colors.white,
    borderRadius: BorderRadius.circular(16),
    child: InkWell(
      onTap: onTap,
      borderRadius: BorderRadius.circular(16),
      child: Padding(
        padding: const EdgeInsets.all(16),
        child: Row(
          children: [
            Icon(icon, color: SawFlawColors.blue),
            const SizedBox(width: 14),
            Expanded(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text(
                    title,
                    style: const TextStyle(fontWeight: FontWeight.w700),
                  ),
                  const SizedBox(height: 4),
                  Text(
                    subtitle,
                    style: const TextStyle(
                      fontSize: 11,
                      color: SawFlawColors.muted,
                    ),
                  ),
                ],
              ),
            ),
            const Icon(Icons.chevron_right, color: SawFlawColors.muted),
          ],
        ),
      ),
    ),
  );
}

enum NotificationMode { all, received, review }

class NotificationsScreen extends StatefulWidget {
  const NotificationsScreen({super.key, required this.mode});
  final NotificationMode mode;

  @override
  State<NotificationsScreen> createState() => _NotificationsScreenState();
}

class _NotificationsScreenState extends State<NotificationsScreen> {
  Future<List<OwnedSubmission>?>? _future;

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    _future ??= _load();
  }

  Future<List<OwnedSubmission>?> _load() async {
    final api = SawFlawDependencies.of(context).api;
    if (!await api.hasSession()) return null;
    return api.getMySubmissions();
  }

  @override
  Widget build(BuildContext context) {
    return FigmaPage(
      title: 'Bildirimlerim',
      subtitle: 'Oluşturduğun gönderimler ve sunucu durumları',
      showBack: false,
      bottomNavigation: true,
      activeTab: SawFlawTab.history,
      children: [
        Row(
          children: [
            Expanded(
              child: _FilterTab(
                label: 'Tümü',
                selected: widget.mode == NotificationMode.all,
                onTap: () => _go(context, SawFlawScreen.notificationsAll),
              ),
            ),
            const SizedBox(width: 7),
            Expanded(
              child: _FilterTab(
                label: 'Alındı',
                selected: widget.mode == NotificationMode.received,
                onTap: () => _go(context, SawFlawScreen.notificationsReceived),
              ),
            ),
            const SizedBox(width: 7),
            Expanded(
              child: _FilterTab(
                label: 'İnceleme',
                selected: widget.mode == NotificationMode.review,
                onTap: () => _go(context, SawFlawScreen.notificationsReview),
              ),
            ),
          ],
        ),
        FutureBuilder<List<OwnedSubmission>?>(
          future: _future,
          builder: (context, snapshot) {
            if (snapshot.connectionState != ConnectionState.done) {
              return const Center(
                child: Padding(
                  padding: EdgeInsets.all(20),
                  child: CircularProgressIndicator(),
                ),
              );
            }
            if (snapshot.hasError) {
              return _InlineLoadError(
                message: 'Gönderimlerin alınamadı.',
                onRetry: () => setState(() => _future = _load()),
              );
            }
            final items = snapshot.data;
            if (items == null) {
              return _SignedOutPrompt(
                onTap: () => _go(context, SawFlawScreen.signIn),
              );
            }
            final filtered = switch (widget.mode) {
              NotificationMode.all => items,
              NotificationMode.received =>
                items
                    .where(
                      (item) =>
                          item.processingStatus.toLowerCase() == 'queued' ||
                          item.processingStatus.toLowerCase() == 'processing',
                    )
                    .toList(),
              NotificationMode.review =>
                items
                    .where(
                      (item) =>
                          item.publicationStatus.toLowerCase() == 'review',
                    )
                    .toList(),
            };
            if (filtered.isEmpty) {
              return const _EmptyState(message: 'Bu durumda gönderim yok.');
            }
            return Column(
              crossAxisAlignment: CrossAxisAlignment.stretch,
              children: [
                Text(
                  '${filtered.length} gönderim',
                  style: const TextStyle(
                    fontSize: 12,
                    color: SawFlawColors.muted,
                  ),
                ),
                for (final item in filtered)
                  _NotificationCard(
                    item: item,
                    onTap: () => Navigator.pushNamed(
                      context,
                      SawFlawScreen.notificationReceivedDetail.route,
                      arguments: item.id,
                    ),
                  ),
                const FigmaInfoBox(
                  title: 'Gönderim durumu',
                  message:
                      'Analiz ve yayın durumu sunucudan okunur; uygulama içi bildirim kutusu ayrı bir akıştır.',
                ),
              ],
            );
          },
        ),
      ],
    );
  }
}

class _FilterTab extends StatelessWidget {
  const _FilterTab({
    required this.label,
    required this.selected,
    required this.onTap,
  });
  final String label;
  final bool selected;
  final VoidCallback onTap;
  @override
  Widget build(BuildContext context) => Material(
    color: selected ? SawFlawColors.blue : Colors.white,
    borderRadius: BorderRadius.circular(12),
    child: InkWell(
      onTap: onTap,
      borderRadius: BorderRadius.circular(12),
      child: Padding(
        padding: const EdgeInsets.symmetric(vertical: 11),
        child: Center(
          child: Text(
            label,
            style: TextStyle(
              fontSize: 12,
              fontWeight: FontWeight.w600,
              color: selected ? Colors.white : SawFlawColors.muted,
            ),
          ),
        ),
      ),
    ),
  );
}

class _NotificationCard extends StatelessWidget {
  const _NotificationCard({required this.item, required this.onTap});
  final OwnedSubmission item;
  final VoidCallback onTap;
  @override
  Widget build(BuildContext context) => Material(
    color: Colors.white,
    borderRadius: BorderRadius.circular(16),
    child: InkWell(
      onTap: onTap,
      borderRadius: BorderRadius.circular(16),
      child: Padding(
        padding: const EdgeInsets.all(12),
        child: Row(
          children: [
            const FigmaPhoto(width: 62, height: 62),
            const SizedBox(width: 12),
            Expanded(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text(
                    '#${_shortId(item.id)}',
                    style: const TextStyle(
                      fontSize: 11,
                      color: SawFlawColors.muted,
                    ),
                  ),
                  const SizedBox(height: 3),
                  Text(
                    _publicationLabel(item.publicationStatus),
                    style: const TextStyle(fontWeight: FontWeight.w700),
                  ),
                  const SizedBox(height: 3),
                  Text(
                    _submissionStatus(item),
                    style: const TextStyle(
                      fontSize: 11,
                      color: SawFlawColors.muted,
                    ),
                  ),
                  const SizedBox(height: 6),
                  FigmaStatusChip(
                    _publicationLabel(item.publicationStatus),
                    background: _isPublished(item)
                        ? SawFlawColors.paleGreen
                        : SawFlawColors.paleBlue,
                    foreground: _isPublished(item)
                        ? SawFlawColors.green
                        : SawFlawColors.blue,
                  ),
                ],
              ),
            ),
            const Icon(Icons.chevron_right, color: SawFlawColors.muted),
          ],
        ),
      ),
    ),
  );
}

class NotificationDetailScreen extends StatelessWidget {
  const NotificationDetailScreen({
    super.key,
    required this.review,
    this.submissionId,
  });
  final bool review;
  final String? submissionId;
  @override
  Widget build(BuildContext context) {
    if (submissionId != null) {
      return _RemoteSubmissionDetail(submissionId: submissionId!);
    }
    final status = review ? 'İnceleme bekliyor' : 'Değerlendiriliyor';
    return FigmaPage(
      title: 'Bildirim detayı',
      children: [
        FigmaCard(
          child: Row(
            children: [
              const FigmaPhoto(width: 88, height: 88),
              const SizedBox(width: 12),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    FigmaStatusChip(
                      review ? 'İnceleme' : 'Alındı',
                      background: review
                          ? SawFlawColors.paleAmber
                          : SawFlawColors.paleBlue,
                      foreground: review
                          ? SawFlawColors.amber
                          : SawFlawColors.blue,
                    ),
                    const SizedBox(height: 8),
                    Text(
                      'Çukur bildirimi #${review ? 'SF-001' : 'SF-002'}',
                      style: const TextStyle(fontWeight: FontWeight.w700),
                    ),
                    const SizedBox(height: 4),
                    Text(
                      review ? 'Örnek Cadde' : 'Örnek Sokak',
                      style: const TextStyle(
                        fontSize: 11,
                        color: SawFlawColors.muted,
                      ),
                    ),
                  ],
                ),
              ),
            ],
          ),
        ),
        _DetailRow(
          label: 'Konum',
          value: review ? 'Örnek Cadde' : 'Örnek Sokak',
        ),
        _DetailRow(
          label: 'Tespit',
          value: review ? 'Kontrol / inceleme sürüyor' : 'Sunucuda işleniyor',
        ),
        _DetailRow(
          label: 'Gözlem',
          value: review ? 'Kullanıcı görüşü' : 'İsteğe bağlı',
        ),
        const _DetailRow(label: 'Oluşturulma', value: 'Örnek tarih, 14:30'),
        FigmaInfoBox(
          title: status,
          message: review
              ? 'Kayıt yalnızca sana görünür; inceleme sürüyor.'
              : 'Fotoğraf saklandı; analiz arka planda.',
        ),
        FigmaPrimaryButton(
          label: 'Bildirimlerime dön',
          onPressed: () => Navigator.maybePop(context),
        ),
      ],
    );
  }
}

class _RemoteSubmissionDetail extends StatefulWidget {
  const _RemoteSubmissionDetail({required this.submissionId});
  final String submissionId;
  @override
  State<_RemoteSubmissionDetail> createState() =>
      _RemoteSubmissionDetailState();
}

class _RemoteSubmissionDetailState extends State<_RemoteSubmissionDetail> {
  Future<OwnedSubmission>? _future;

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    _future ??= SawFlawDependencies.of(
      context,
    ).api.getMySubmission(widget.submissionId);
  }

  @override
  Widget build(BuildContext context) => FutureBuilder<OwnedSubmission>(
    future: _future,
    builder: (context, snapshot) {
      if (snapshot.connectionState != ConnectionState.done) {
        return FigmaPage(
          title: 'Gönderim detayı',
          children: const [Center(child: CircularProgressIndicator())],
        );
      }
      if (snapshot.hasError) {
        return FigmaPage(
          title: 'Gönderim detayı',
          children: [
            FigmaInfoBox(
              title: 'Kayıt alınamadı',
              message: '${snapshot.error}',
              color: SawFlawColors.paleAmber,
            ),
            FigmaPrimaryButton(
              label: 'Geri dön',
              onPressed: () => Navigator.maybePop(context),
            ),
          ],
        );
      }
      final item = snapshot.data!;
      return FigmaPage(
        title: 'Gönderim detayı',
        children: [
          FigmaCard(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                FigmaStatusChip(_publicationLabel(item.publicationStatus)),
                const SizedBox(height: 9),
                Text(
                  'Gönderim #${_shortId(item.id)}',
                  style: const TextStyle(fontWeight: FontWeight.w700),
                ),
                const SizedBox(height: 5),
                Text(
                  'Oluşturulma  ${_shortDate(item.createdAt)}',
                  style: const TextStyle(
                    fontSize: 11,
                    color: SawFlawColors.muted,
                  ),
                ),
              ],
            ),
          ),
          _DetailRow(label: 'Analiz', value: _submissionStatus(item)),
          _DetailRow(
            label: 'Yayın',
            value: _publicationLabel(item.publicationStatus),
          ),
          _DetailRow(label: 'Eşleşme', value: item.matchStatus),
          _DetailRow(
            label: 'Fotoğraf sürümü',
            value: '${item.currentMediaVersion}',
          ),
          FigmaPrimaryButton(
            label: 'Bildirimlerime dön',
            onPressed: () => Navigator.maybePop(context),
          ),
        ],
      );
    },
  );
}

class _DetailRow extends StatelessWidget {
  const _DetailRow({required this.label, required this.value});
  final String label;
  final String value;
  @override
  Widget build(BuildContext context) => FigmaCard(
    padding: const EdgeInsets.symmetric(horizontal: 15, vertical: 12),
    child: Row(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        SizedBox(
          width: 93,
          child: Text(
            label,
            style: const TextStyle(fontSize: 11, color: SawFlawColors.muted),
          ),
        ),
        Expanded(
          child: Text(
            value,
            style: const TextStyle(fontSize: 12, fontWeight: FontWeight.w600),
          ),
        ),
      ],
    ),
  );
}

class AuthScreen extends StatefulWidget {
  const AuthScreen({super.key, required this.signUp});
  final bool signUp;

  @override
  State<AuthScreen> createState() => _AuthScreenState();
}

class _AuthScreenState extends State<AuthScreen> {
  final _displayNameController = TextEditingController();
  final _emailController = TextEditingController();
  final _passwordController = TextEditingController();
  bool _busy = false;
  String? _error;

  @override
  void dispose() {
    _displayNameController.dispose();
    _emailController.dispose();
    _passwordController.dispose();
    super.dispose();
  }

  Future<void> _submit() async {
    if (_busy) return;
    final email = _emailController.text.trim();
    final password = _passwordController.text;
    if (email.isEmpty ||
        password.isEmpty ||
        (widget.signUp && password.length < 12)) {
      setState(
        () => _error = widget.signUp
            ? 'E-posta ve en az 12 karakterlik şifre gerekli.'
            : 'E-posta ve şifre gerekli.',
      );
      return;
    }
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      final api = SawFlawDependencies.of(context).api;
      if (widget.signUp) await api.register(email, password);
      await api.signIn(email, password);
      if (!mounted) return;
      setState(() => _busy = false);
      if (Navigator.of(context).canPop()) {
        Navigator.pop(context, true);
      } else {
        _go(context, SawFlawScreen.profile);
      }
    } catch (error) {
      if (!mounted) return;
      setState(() {
        _busy = false;
        _error = error.toString();
      });
    }
  }

  @override
  Widget build(BuildContext context) => FigmaPage(
    title: widget.signUp ? 'Hesap oluştur' : 'Tekrar hoş geldin',
    subtitle: widget.signUp
        ? 'Yol bildirimlerine güvenli şekilde katkı sağla.'
        : 'Bildirimlerini takip etmek için hesabına giriş yap.',
    children: [
      FigmaCard(
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            const Text(
              'SawFlaw hesabın',
              style: TextStyle(fontSize: 17, fontWeight: FontWeight.w700),
            ),
            const SizedBox(height: 5),
            const Text(
              'Haritadaki katkıların bir arada.',
              style: TextStyle(fontSize: 11, color: SawFlawColors.muted),
            ),
            const SizedBox(height: 18),
            if (widget.signUp) ...[
              const Text(
                'Ad veya görünen ad',
                style: TextStyle(fontSize: 12, fontWeight: FontWeight.w600),
              ),
              const SizedBox(height: 7),
              TextField(
                controller: _displayNameController,
                textInputAction: TextInputAction.next,
                decoration: const InputDecoration(hintText: 'Adını yaz'),
              ),
              const SizedBox(height: 12),
            ],
            const Text(
              'E-posta adresi',
              style: TextStyle(fontSize: 12, fontWeight: FontWeight.w600),
            ),
            const SizedBox(height: 7),
            TextField(
              controller: _emailController,
              keyboardType: TextInputType.emailAddress,
              textInputAction: TextInputAction.next,
              autofillHints: const [AutofillHints.email],
              decoration: const InputDecoration(hintText: 'ornek@eposta.com'),
            ),
            const SizedBox(height: 12),
            const Text(
              'Şifre',
              style: TextStyle(fontSize: 12, fontWeight: FontWeight.w600),
            ),
            const SizedBox(height: 7),
            TextField(
              controller: _passwordController,
              obscureText: true,
              textInputAction: TextInputAction.done,
              autofillHints: widget.signUp
                  ? const [AutofillHints.newPassword]
                  : const [AutofillHints.password],
              onSubmitted: (_) => _submit(),
              decoration: const InputDecoration(hintText: '••••••••'),
            ),
            if (!widget.signUp)
              Align(
                alignment: Alignment.centerRight,
                child: TextButton(
                  onPressed: () => ScaffoldMessenger.of(context).showSnackBar(
                    const SnackBar(
                      content: Text(
                        'Şifre sıfırlama uç noktası henüz hazır değil.',
                      ),
                    ),
                  ),
                  child: const Text('Şifremi unuttum'),
                ),
              ),
          ],
        ),
      ),
      if (widget.signUp)
        const FigmaInfoBox(
          title: 'Bildirimler konum ve fotoğraf içerir.',
          message:
              'Kişisel gönderimler yalnızca hesabında görünür; yayımlanan çukurlar ayrı yönetilir. Görünen ad API tarafından kaydedilmiyor.',
        ),
      if (_error != null)
        FigmaInfoBox(
          title: 'İşlem tamamlanamadı',
          message: _error!,
          color: SawFlawColors.paleAmber,
        ),
      if (_busy) const Center(child: CircularProgressIndicator()),
      FigmaPrimaryButton(
        label: widget.signUp ? 'Hesap oluştur' : 'Giriş yap',
        onPressed: _submit,
      ),
      FigmaSecondaryButton(
        label: widget.signUp
            ? 'Zaten hesabım var · Giriş yap'
            : 'Hesap oluştur',
        onPressed: _busy
            ? () {}
            : () => _go(
                context,
                widget.signUp ? SawFlawScreen.signIn : SawFlawScreen.signUp,
              ),
      ),
    ],
  );
}

enum MapKind { active, density, contributions }

class MapScreen extends StatefulWidget {
  const MapScreen({super.key, required this.kind});
  final MapKind kind;

  @override
  State<MapScreen> createState() => _MapScreenState();
}

class _MapScreenState extends State<MapScreen> {
  late MapKind _kind = widget.kind;
  Future<List<PublicReport>>? _reportsFuture;
  PublicReport? _selectedReport;

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    _reportsFuture ??= SawFlawDependencies.of(context).api.getPublicReports();
  }

  void _selectMode(MapKind kind) {
    setState(() {
      _kind = kind;
      _selectedReport = null;
      _reportsFuture = SawFlawDependencies.of(context).api.getPublicReports();
    });
  }

  List<PublicReport> _uniqueIssues(List<PublicReport> reports) {
    final byIssue = <String, PublicReport>{};
    for (final report in reports) {
      byIssue.putIfAbsent(report.roadIssueId, () => report);
    }
    return byIssue.values.toList();
  }

  @override
  Widget build(BuildContext context) {
    final deps = SawFlawDependencies.of(context);
    final selectedReport = _selectedReport;
    final title = switch (_kind) {
      MapKind.active => 'Aktif çukurlar',
      MapKind.density => 'Aktif çukur yoğunluğu',
      MapKind.contributions => 'Bağımsız katkılar',
    };
    final subtitle = switch (_kind) {
      MapKind.active => 'Yayımlanmış ve henüz çözülmemiş olaylar.',
      MapKind.density => 'Benzersiz aktif fiziksel olay yoğunluğu.',
      MapKind.contributions => 'Kullanıcı doğrulamaları ve katkılar.',
    };
    final label = switch (_kind) {
      MapKind.active => 'Çözülen çukurlar varsayılan haritada gizli.',
      MapKind.density => 'Yoğunluk, yükleme değil benzersiz çukur sayısıdır.',
      MapKind.contributions =>
        'Katkı sayıları için hazır API ucu yok; bu görünüm mock.',
    };
    return Scaffold(
      backgroundColor: SawFlawColors.pageCanvas,
      body: SafeArea(
        child: Column(
          children: [
            Padding(
              padding: const EdgeInsets.fromLTRB(22, 12, 22, 16),
              child: Row(
                children: [
                  Expanded(
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Text(
                          title,
                          style: const TextStyle(
                            fontSize: 22,
                            fontWeight: FontWeight.w700,
                          ),
                        ),
                        const SizedBox(height: 4),
                        Text(
                          subtitle,
                          style: const TextStyle(
                            fontSize: 11,
                            color: SawFlawColors.muted,
                          ),
                        ),
                      ],
                    ),
                  ),
                ],
              ),
            ),
            Padding(
              padding: const EdgeInsets.fromLTRB(22, 0, 22, 10),
              child: Row(
                children: [
                  Expanded(
                    child: _MapModePill(
                      label: 'Aktif',
                      selected: _kind == MapKind.active,
                      onTap: () => _selectMode(MapKind.active),
                    ),
                  ),
                  const SizedBox(width: 7),
                  Expanded(
                    child: _MapModePill(
                      label: 'Yoğunluk',
                      selected: _kind == MapKind.density,
                      onTap: () => _selectMode(MapKind.density),
                    ),
                  ),
                  const SizedBox(width: 7),
                  Expanded(
                    child: _MapModePill(
                      label: 'Katkılar',
                      selected: _kind == MapKind.contributions,
                      onTap: () => _selectMode(MapKind.contributions),
                    ),
                  ),
                ],
              ),
            ),
            Expanded(
              child: _kind == MapKind.contributions
                  ? Stack(
                      children: [
                        Positioned.fill(
                          child: SawFlawMap(config: deps.api.config),
                        ),
                        const _MapNotice(
                          child: FigmaInfoBox(
                            title: 'Katkı verisi yok',
                            message:
                                'Bu harita görünümü mock kalıyor; backend henüz katkı sayısı döndürmüyor.',
                          ),
                        ),
                      ],
                    )
                  : FutureBuilder<List<PublicReport>>(
                      future: _reportsFuture,
                      builder: (context, snapshot) {
                        final reports = snapshot.data ?? const <PublicReport>[];
                        final pins = _kind == MapKind.density
                            ? _uniqueIssues(reports)
                            : reports;
                        return Stack(
                          children: [
                            Positioned.fill(
                              child: SawFlawMap(
                                config: deps.api.config,
                                reports: pins,
                                selectedReportId: _selectedReport?.id,
                                onReportTap: (report) =>
                                    setState(() => _selectedReport = report),
                              ),
                            ),
                            if (snapshot.connectionState !=
                                ConnectionState.done)
                              const Center(
                                child: Card(
                                  child: Padding(
                                    padding: EdgeInsets.all(14),
                                    child: CircularProgressIndicator(),
                                  ),
                                ),
                              )
                            else if (snapshot.hasError)
                              _MapNotice(
                                child: FigmaInfoBox(
                                  title: 'Harita alınamadı',
                                  message: snapshot.error is SawFlawApiException
                                      ? '${snapshot.error}'
                                      : 'Sunucuya ulaşılamadı. Bağlantını kontrol edip yenile.',
                                  color: SawFlawColors.paleAmber,
                                ),
                              )
                            else if (reports.isEmpty)
                              const _MapNotice(
                                child: FigmaInfoBox(
                                  title: 'Henüz yayımlanmış kayıt yok',
                                  message:
                                      'Harita güncel kamu kayıtlarını gösterir.',
                                ),
                              ),
                            if (_kind == MapKind.density &&
                                snapshot.connectionState ==
                                    ConnectionState.done &&
                                !snapshot.hasError)
                              Positioned(
                                top: 10,
                                right: 12,
                                child: Chip(
                                  label: Text(
                                    '${pins.length} benzersiz aktif kayıt',
                                  ),
                                ),
                              ),
                            if (snapshot.hasError)
                              Positioned(
                                top: 8,
                                right: 8,
                                child: TextButton(
                                  onPressed: () => setState(
                                    () => _reportsFuture = deps.api
                                        .getPublicReports(),
                                  ),
                                  child: const Text('Yenile'),
                                ),
                              ),
                          ],
                        );
                      },
                    ),
            ),
            Container(
              width: double.infinity,
              color: Colors.white,
              padding: const EdgeInsets.fromLTRB(22, 12, 22, 14),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text(
                    _kind == MapKind.contributions
                        ? 'MOCK HARİTA'
                        : 'AKTİF KAMU KAYITLARI',
                    style: const TextStyle(
                      fontSize: 10,
                      fontWeight: FontWeight.w700,
                      color: SawFlawColors.muted,
                    ),
                  ),
                  const SizedBox(height: 4),
                  Text(
                    label,
                    style: const TextStyle(
                      fontSize: 11,
                      color: SawFlawColors.muted,
                    ),
                  ),
                  const SizedBox(height: 10),
                  FigmaPrimaryButton(
                    label: 'Yakındaki Çukurları Gör',
                    onPressed: () => _go(context, SawFlawScreen.nearbyIssues),
                    height: 50,
                  ),
                  const SizedBox(height: 10),
                  FigmaSecondaryButton(
                    label: 'Seçili Çukurun Detayı',
                    onPressed: selectedReport == null
                        ? null
                        : () => Navigator.pushNamed(
                            context,
                            SawFlawScreen.issueDetail.route,
                            arguments: selectedReport.id,
                          ),
                  ),
                ],
              ),
            ),
          ],
        ),
      ),
      bottomNavigationBar: FigmaBottomNavigation(activeTab: SawFlawTab.map),
    );
  }
}

/// Haritanın altında, atıf satırını örtmeden duran bilgi kutusu. Dokunmayı
/// geçirir; harita kutunun üstünden de kaydırılabilir.
class _MapNotice extends StatelessWidget {
  const _MapNotice({required this.child});
  final Widget child;

  @override
  Widget build(BuildContext context) => Align(
    alignment: Alignment.bottomCenter,
    child: Padding(
      padding: const EdgeInsets.fromLTRB(16, 0, 16, 34),
      child: IgnorePointer(child: child),
    ),
  );
}

class _MapModePill extends StatelessWidget {
  const _MapModePill({
    required this.label,
    required this.selected,
    required this.onTap,
  });
  final String label;
  final bool selected;
  final VoidCallback onTap;
  @override
  Widget build(BuildContext context) => Material(
    color: selected ? SawFlawColors.blue : Colors.white,
    elevation: 1,
    borderRadius: BorderRadius.circular(13),
    child: InkWell(
      onTap: onTap,
      borderRadius: BorderRadius.circular(13),
      child: Padding(
        padding: const EdgeInsets.symmetric(vertical: 11),
        child: Center(
          child: Text(
            label,
            style: TextStyle(
              fontSize: 11,
              fontWeight: FontWeight.w600,
              color: selected ? Colors.white : SawFlawColors.muted,
            ),
          ),
        ),
      ),
    ),
  );
}

class NearbyIssuesScreen extends StatelessWidget {
  const NearbyIssuesScreen({super.key});
  @override
  Widget build(BuildContext context) => FigmaPage(
    title: 'Yakınındaki çukurlar',
    subtitle: 'Konum izni ile yakındaki aktif olaylar.',
    children: [
      const FigmaInfoBox(
        title: 'Aynı çukuru daha önce gördün mü?',
        message: 'Fotoğraf çekmeden doğrulayabilirsin.',
      ),
      for (final issue in _mock.nearbyIssues)
        _NearbyIssueTile(
          issue: issue,
          onTap: () => _go(context, SawFlawScreen.issueDetail),
        ),
      const FigmaInfoBox(
        title: 'Konum belirsizliği',
        message: 'Mesafe ve konum doğruluğu saha testleriyle belirlenecektir.',
      ),
    ],
  );
}

class _NearbyIssueTile extends StatelessWidget {
  const _NearbyIssueTile({required this.issue, required this.onTap});
  final MockIssue issue;
  final VoidCallback onTap;
  @override
  Widget build(BuildContext context) => Material(
    color: Colors.white,
    borderRadius: BorderRadius.circular(16),
    child: InkWell(
      onTap: onTap,
      borderRadius: BorderRadius.circular(16),
      child: Padding(
        padding: const EdgeInsets.all(15),
        child: Row(
          children: [
            Container(
              width: 54,
              height: 54,
              decoration: BoxDecoration(
                color: SawFlawColors.paleAmber,
                borderRadius: BorderRadius.circular(12),
              ),
              child: const Icon(
                Icons.warning_amber_rounded,
                color: SawFlawColors.amber,
              ),
            ),
            const SizedBox(width: 13),
            Expanded(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text(
                    issue.location,
                    style: const TextStyle(fontWeight: FontWeight.w700),
                  ),
                  const SizedBox(height: 4),
                  const Text(
                    'Aktif · örnek konum',
                    style: TextStyle(fontSize: 11, color: SawFlawColors.muted),
                  ),
                  const SizedBox(height: 7),
                  Text(
                    '${issue.verifierCount} doğrulayıcı • Detaya git ›',
                    style: const TextStyle(
                      fontSize: 11,
                      color: SawFlawColors.blue,
                      fontWeight: FontWeight.w600,
                    ),
                  ),
                ],
              ),
            ),
          ],
        ),
      ),
    ),
  );
}

class IssueDetailScreen extends StatelessWidget {
  const IssueDetailScreen({super.key, this.reportId});
  final String? reportId;

  @override
  Widget build(BuildContext context) {
    if (reportId != null) return _RemoteIssueDetail(reportId: reportId!);
    return FigmaPage(
      title: 'Çukur detayı',
      subtitle: 'Yalnızca yayımlanmış fiziksel olay bilgisi.',
      children: [
        const SizedBox(height: 2),
        const FigmaSchematicMap(height: 300),
        const FigmaCard(
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Text(
                'Örnek Cadde · Aktif',
                style: TextStyle(fontSize: 16, fontWeight: FontWeight.w700),
              ),
              SizedBox(height: 8),
              Text('Bağımsız doğrulayıcı: 3', style: TextStyle(fontSize: 12)),
              SizedBox(height: 4),
              Text(
                'Bu sayı fotoğraf yükleme sayısı değildir.',
                style: TextStyle(fontSize: 11, color: SawFlawColors.muted),
              ),
              SizedBox(height: 9),
              FigmaStatusChip('Örnek veri / prototip'),
            ],
          ),
        ),
        const Text(
          'Bu çukuru sen de gördün mü?',
          style: TextStyle(fontSize: 17, fontWeight: FontWeight.w700),
        ),
        const Text(
          'Yalnızca aynı fiziksel çukursa doğrula. Kendi kaydını yeniden doğrulayamazsın.',
          style: TextStyle(fontSize: 12, color: SawFlawColors.muted),
        ),
        FigmaPrimaryButton(
          label: 'Ben de gördüm',
          onPressed: () => _go(context, SawFlawScreen.confirmContribution),
        ),
      ],
    );
  }
}

class _RemoteIssueDetail extends StatefulWidget {
  const _RemoteIssueDetail({required this.reportId});
  final String reportId;

  @override
  State<_RemoteIssueDetail> createState() => _RemoteIssueDetailState();
}

class _RemoteIssueDetailState extends State<_RemoteIssueDetail> {
  Future<PublicReport>? _future;

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    _future ??= SawFlawDependencies.of(
      context,
    ).api.getPublicReport(widget.reportId);
  }

  @override
  Widget build(BuildContext context) => FutureBuilder<PublicReport>(
    future: _future,
    builder: (context, snapshot) {
      if (snapshot.connectionState != ConnectionState.done) {
        return FigmaPage(
          title: 'Çukur detayı',
          children: const [Center(child: CircularProgressIndicator())],
        );
      }
      if (snapshot.hasError) {
        return FigmaPage(
          title: 'Çukur detayı',
          children: [
            FigmaInfoBox(
              title: 'Kayıt alınamadı',
              message: '${snapshot.error}',
              color: SawFlawColors.paleAmber,
            ),
            FigmaPrimaryButton(
              label: 'Geri dön',
              onPressed: () => Navigator.maybePop(context),
            ),
          ],
        );
      }
      final report = snapshot.data!;
      return FigmaPage(
        title: 'Çukur detayı',
        subtitle: 'Yayımlanmış kamu kaydı.',
        children: [
          SizedBox(
            height: 250,
            child: SawFlawMap(
              config: SawFlawDependencies.of(context).api.config,
              initialCenter: LatLng(report.latitude, report.longitude),
              initialZoom: 15,
              reports: [report],
              selectedReportId: report.id,
            ),
          ),
          FigmaCard(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(
                  'Aktif çukur · #${_shortId(report.roadIssueId)}',
                  style: const TextStyle(
                    fontSize: 16,
                    fontWeight: FontWeight.w700,
                  ),
                ),
                const SizedBox(height: 8),
                Text(
                  'Enlem  ${report.latitude.toStringAsFixed(5)}',
                  style: const TextStyle(fontSize: 12),
                ),
                const SizedBox(height: 4),
                Text(
                  'Boylam  ${report.longitude.toStringAsFixed(5)}',
                  style: const TextStyle(fontSize: 12),
                ),
                const SizedBox(height: 4),
                Text(
                  'Yayımlanma  ${_shortDate(report.publishedAt)}',
                  style: const TextStyle(fontSize: 12),
                ),
              ],
            ),
          ),
          const FigmaInfoBox(
            title: 'Yakındaki kayıt doğrulaması mock',
            message:
                'Sunucu yakınlık denetimi hazır olmadığı için fotoğrafsız katkı bu ekrandan gerçek kayıt oluşturmaz.',
          ),
          FigmaPrimaryButton(
            label: 'Ben de gördüm',
            onPressed: () => _go(context, SawFlawScreen.confirmContribution),
          ),
        ],
      );
    },
  );
}

class ConfirmContributionScreen extends StatelessWidget {
  const ConfirmContributionScreen({super.key});
  @override
  Widget build(BuildContext context) => FigmaPage(
    title: 'Gözlemini doğrula',
    subtitle: 'Fotoğrafsız katkını mevcut çukura ekle.',
    children: [
      const FigmaCard(
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(
              'Örnek Cadde · Çukur',
              style: TextStyle(fontSize: 16, fontWeight: FontWeight.w700),
            ),
            SizedBox(height: 5),
            Text(
              'Durum: Yayımlandı / Aktif',
              style: TextStyle(fontSize: 11, color: SawFlawColors.muted),
            ),
            SizedBox(height: 12),
            Text(
              'Gözlemin bu fiziksel olaya bağlanacak.',
              style: TextStyle(fontSize: 12),
            ),
          ],
        ),
      ),
      const FigmaInfoBox(
        title: 'Aynı çukur olduğundan emin misin?',
        message:
            '• Aynı kullanıcı yalnızca 1 bağımsız katkı verir.\n• İlk bildirim sahibi kendini doğrulayamaz.\n• Sadece yakın olmak aynı çukur demek değildir.',
      ),
      const _ObservationPreview(),
      FigmaPrimaryButton(
        label: 'Evet, aynı çukuru gördüm',
        onPressed: () => _go(context, SawFlawScreen.contributionAdded),
      ),
      FigmaSecondaryButton(
        label: 'Vazgeç',
        onPressed: () => Navigator.maybePop(context),
      ),
    ],
  );
}

class MatchingDecisionScreen extends StatelessWidget {
  const MatchingDecisionScreen({super.key});
  @override
  Widget build(BuildContext context) => FigmaPage(
    title: 'Benzer çukur bulundu',
    subtitle: 'Olası eşleşmeyi sen doğrula; otomatik birleşme yok.',
    children: [
      const FigmaInfoBox(
        title: 'Eşleşme onayın bekleniyor',
        message: 'Yanıtına kadar yeni kamu kaydı oluşturulmaz.',
      ),
      FigmaCard(
        child: Row(
          children: [
            const Expanded(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text(
                    'Senin fotoğrafın',
                    style: TextStyle(fontSize: 12, fontWeight: FontWeight.w600),
                  ),
                  SizedBox(height: 8),
                  FigmaPhoto(height: 116),
                ],
              ),
            ),
            const SizedBox(width: 12),
            const Expanded(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text(
                    'Mevcut olay',
                    style: TextStyle(fontSize: 12, fontWeight: FontWeight.w600),
                  ),
                  SizedBox(height: 8),
                  FigmaPhoto(height: 116),
                ],
              ),
            ),
          ],
        ),
      ),
      const Text(
        'Görsel örnekler · fiziksel olay kararı kullanıcıya aittir.',
        style: TextStyle(fontSize: 11, color: SawFlawColors.muted),
      ),
      const Text(
        'Aynı fiziksel çukur mu?',
        style: TextStyle(fontSize: 17, fontWeight: FontWeight.w700),
      ),
      const FigmaCard(
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(
              'Aynı: gönderimin mevcut çukura gözlem olur.',
              style: TextStyle(fontSize: 12),
            ),
            SizedBox(height: 8),
            Text(
              'Farklı: uygunluk kontrolleriyle yeni olay açılır.',
              style: TextStyle(fontSize: 12),
            ),
          ],
        ),
      ),
      FigmaPrimaryButton(
        label: 'Aynı çukur',
        onPressed: () => _go(context, SawFlawScreen.contributionAdded),
      ),
      FigmaSecondaryButton(
        label: 'Farklı çukur',
        onPressed: () => _go(context, SawFlawScreen.differentIssue),
      ),
    ],
  );
}

class ContributionAddedScreen extends StatelessWidget {
  const ContributionAddedScreen({super.key});
  @override
  Widget build(BuildContext context) => FigmaPage(
    title: 'Gözlemin eklendi',
    subtitle: 'Aynı çukur için bağımsız katkın kaydedildi.',
    showBack: false,
    children: [
      Center(
        child: Container(
          width: 76,
          height: 76,
          decoration: const BoxDecoration(
            color: SawFlawColors.paleGreen,
            shape: BoxShape.circle,
          ),
          child: const Icon(Icons.check, color: SawFlawColors.green, size: 42),
        ),
      ),
      const FigmaInfoBox(
        title: 'Ben de gördüm eklendi',
        message: 'Yeni kamu çukuru oluşturulmadı.',
      ),
      const FigmaCard(
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(
              'Örnek Cadde · Aktif Çukur',
              style: TextStyle(fontWeight: FontWeight.w700),
            ),
            SizedBox(height: 7),
            Text(
              'Katkın mevcut RoadIssue kaydına bağlandı.',
              style: TextStyle(fontSize: 11, color: SawFlawColors.muted),
            ),
            SizedBox(height: 7),
            Text(
              'Her kullanıcı yalnızca bir kez bağımsız doğrular.',
              style: TextStyle(fontSize: 11, color: SawFlawColors.muted),
            ),
          ],
        ),
      ),
      FigmaPrimaryButton(
        label: 'Çukur detayına dön',
        onPressed: () => _go(context, SawFlawScreen.issueDetail),
      ),
    ],
  );
}

class InboxScreen extends StatelessWidget {
  const InboxScreen({super.key});
  @override
  Widget build(BuildContext context) => FigmaPage(
    title: 'Bildirimler',
    subtitle: 'Push gelmese bile uygulama içi durumlar burada.',
    children: [
      _InboxCard(
        event: _mock.inboxEvents[0],
        onTap: () => _go(context, SawFlawScreen.matchingDecision),
      ),
      _InboxCard(
        event: _mock.inboxEvents[1],
        onTap: () => _go(context, SawFlawScreen.notificationReceivedDetail),
      ),
      _InboxCard(
        event: _mock.inboxEvents[2],
        onTap: () => _go(context, SawFlawScreen.published),
      ),
      _InboxCard(
        event: _mock.inboxEvents[3],
        onTap: () => _go(context, SawFlawScreen.rephotoRequired),
      ),
    ],
  );
}

class _InboxCard extends StatelessWidget {
  const _InboxCard({required this.event, required this.onTap});
  final MockInboxEvent event;
  final VoidCallback onTap;
  @override
  Widget build(BuildContext context) => Material(
    color: Colors.white,
    borderRadius: BorderRadius.circular(16),
    child: InkWell(
      onTap: onTap,
      borderRadius: BorderRadius.circular(16),
      child: Padding(
        padding: const EdgeInsets.all(15),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(
              event.title,
              style: const TextStyle(fontWeight: FontWeight.w700),
            ),
            const SizedBox(height: 5),
            Text(
              event.description,
              style: const TextStyle(fontSize: 11, color: SawFlawColors.muted),
            ),
            const SizedBox(height: 9),
            Row(
              children: [
                Expanded(
                  child: Text(
                    '${event.status} ›',
                    style: const TextStyle(
                      fontSize: 11,
                      color: SawFlawColors.blue,
                      fontWeight: FontWeight.w600,
                    ),
                  ),
                ),
                const Icon(
                  Icons.chevron_right,
                  size: 18,
                  color: SawFlawColors.muted,
                ),
              ],
            ),
          ],
        ),
      ),
    ),
  );
}

class SettingsScreen extends StatelessWidget {
  const SettingsScreen({super.key});
  @override
  Widget build(BuildContext context) => FigmaPage(
    title: 'Hesap ve ayarlar',
    subtitle: 'Gizlilik, bildirim ve oturum tercihleri.',
    children: [
      _ProfileAction(
        icon: Icons.notifications_none,
        title: 'Bildirim izinleri',
        subtitle: 'Push ve uygulama içi bildirimler',
        onTap: () => _go(context, SawFlawScreen.inbox),
      ),
      _ProfileAction(
        icon: Icons.location_on_outlined,
        title: 'Konum izinleri',
        subtitle: 'Konumu düzenle ve izinleri yönet',
        onTap: () => _go(context, SawFlawScreen.locationSelect),
      ),
      _ProfileAction(
        icon: Icons.person_outline,
        title: 'Hesap bilgileri',
        subtitle: 'Ad, e-posta, oturum bilgileri',
        onTap: () => _go(context, SawFlawScreen.signIn),
      ),
      _ProfileAction(
        icon: Icons.lock_outline,
        title: 'Gizlilik',
        subtitle: 'Fotoğraf ve özel gönderim erişimi',
        onTap: () {},
      ),
      const FigmaInfoBox(
        title: 'Bildirimler',
        message: 'Push izni olmadan da durumlar Bildirimlerim içinde görünür.',
      ),
    ],
  );
}

class DifferentIssueScreen extends StatelessWidget {
  const DifferentIssueScreen({super.key});
  @override
  Widget build(BuildContext context) => FigmaPage(
    title: 'Farklı çukur seçildi',
    subtitle: 'Bu fotoğraf mevcut olayla birleştirilmeyecek.',
    children: [
      const FigmaInfoBox(
        title: 'Ayrı olay değerlendirmesi',
        message:
            'Konum ve kötüye kullanım kontrolleri uygunsa yeni RoadIssue yayımlanır. Şüpheli durumlar yönetici incelemesine gider.',
      ),
      const FigmaCard(
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(
              'Gönderimin profilinde saklanıyor',
              style: TextStyle(fontWeight: FontWeight.w700),
            ),
            SizedBox(height: 7),
            Text(
              'Otomatik birleştirme yapılmadı.',
              style: TextStyle(fontSize: 11, color: SawFlawColors.muted),
            ),
            SizedBox(height: 4),
            Text(
              'Son durumu Bildirimlerim ekranından izle.',
              style: TextStyle(fontSize: 11, color: SawFlawColors.muted),
            ),
          ],
        ),
      ),
      FigmaPrimaryButton(
        label: 'Bildirimlerime git',
        onPressed: () => _go(context, SawFlawScreen.notificationsAll),
      ),
    ],
  );
}

enum SubmissionStatusKind {
  rephoto,
  notEligible,
  published,
  failed,
  matchPending,
  resolved,
}

class SubmissionStatusScreen extends StatelessWidget {
  const SubmissionStatusScreen({super.key, required this.kind});
  final SubmissionStatusKind kind;

  @override
  Widget build(BuildContext context) {
    final data = switch (kind) {
      SubmissionStatusKind.rephoto => (
        'Yeni fotoğraf gerekli',
        'Yönetici daha net bir fotoğraf istiyor.',
        'Yeni fotoğraf çek veya galeriden seç. Konumunu yeniden kontrol et.',
        SawFlawScreen.photoSource,
      ),
      SubmissionStatusKind.notEligible => (
        'Uygun değil',
        'Bu gönderim mevcut kurallara göre yayımlanmadı.',
        'Karar gerekçesini incele; bu durumda yeni bir çukur yayımlanmaz.',
        SawFlawScreen.notificationsAll,
      ),
      SubmissionStatusKind.published => (
        'Yayımlandı',
        'Örnek çukur kamu haritasında görüntülenebilir.',
        'Çukur detayında bağımsız doğrulayıcıları ve çözüm durumunu izle.',
        SawFlawScreen.issueDetail,
      ),
      SubmissionStatusKind.failed => (
        'İşlem başarısız',
        'Gönderim durumu kaydedildi.',
        'İşlem durumu kalıcı geçmişinde kalır; yeni gönderim açmadan önce kontrol et.',
        SawFlawScreen.notificationsAll,
      ),
      SubmissionStatusKind.matchPending => (
        'Eşleşme bekliyor',
        'Benzer bir olay için yanıtın bekleniyor.',
        'Eşleşmeyi açıp aynı fiziksel çukur olup olmadığını doğrula.',
        SawFlawScreen.matchingDecision,
      ),
      SubmissionStatusKind.resolved => (
        'Çözüldü',
        'Örnek olay çözüldü olarak işaretlendi.',
        'Eski fotoğraf ve katılım geçmişi silinmez, kendi geçmişinde görülebilir.',
        SawFlawScreen.issueDetail,
      ),
    };
    return FigmaPage(
      title: 'Gönderim durumu',
      children: [
        FigmaCard(
          child: Row(
            children: [
              const FigmaPhoto(width: 72, height: 72),
              const SizedBox(width: 13),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    FigmaStatusChip(
                      data.$1,
                      background:
                          kind == SubmissionStatusKind.published ||
                              kind == SubmissionStatusKind.resolved
                          ? SawFlawColors.paleGreen
                          : SawFlawColors.paleAmber,
                      foreground:
                          kind == SubmissionStatusKind.published ||
                              kind == SubmissionStatusKind.resolved
                          ? SawFlawColors.green
                          : SawFlawColors.amber,
                    ),
                    const SizedBox(height: 9),
                    Text(
                      data.$2,
                      style: const TextStyle(
                        fontSize: 12,
                        fontWeight: FontWeight.w600,
                      ),
                    ),
                  ],
                ),
              ),
            ],
          ),
        ),
        const FigmaSectionTitle('Sonraki adım'),
        FigmaCard(
          child: Text(
            data.$3,
            style: const TextStyle(fontSize: 12, height: 1.45),
          ),
        ),
        const FigmaInfoBox(
          title: 'Durum değişiklikleri kayıt altındadır.',
          message: 'Örnek bildirim · gerçek veri değil',
        ),
        FigmaPrimaryButton(
          label: 'Devam et',
          onPressed: () => _go(context, data.$4),
        ),
        FigmaSecondaryButton(
          label: 'Profil geçmişine dön',
          onPressed: () => _go(context, SawFlawScreen.notificationsAll),
        ),
      ],
    );
  }
}
