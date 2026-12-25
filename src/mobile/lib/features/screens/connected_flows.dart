part of 'sawflaw_screens.dart';

class _UnavailableStatus extends StatelessWidget {
  const _UnavailableStatus();
  @override
  Widget build(BuildContext context) => FigmaPage(
    title: 'Gönderim durumu',
    children: [
      const FigmaInfoBox(
        title: 'Gönderim seçilmedi',
        message: 'Güncel durumu bildirim kutundan aç.',
      ),
      FigmaPrimaryButton(
        label: 'Bildirimleri gör',
        onPressed: () => _go(context, SawFlawScreen.notificationsAll),
      ),
    ],
  );
}

/// Yöneticinin onayladığı çukur kırpımı. Özel ham fotoğraf burada gösterilmez.
class _PublicCrop extends StatelessWidget {
  const _PublicCrop(this.assetId);
  final String assetId;
  @override
  Widget build(BuildContext context) => ClipRRect(
    borderRadius: BorderRadius.circular(12),
    child: Image.network(
      Uri.parse(
        SawFlawDependencies.of(context).api.config.apiBaseUrl,
      ).resolve('/api/media/crops/$assetId').toString(),
      fit: BoxFit.contain,
      semanticLabel: 'Çukur fotoğrafı',
      loadingBuilder: (_, child, progress) => progress == null
          ? child
          : const Center(child: CircularProgressIndicator()),
      errorBuilder: (_, _, _) =>
          const Center(child: Text('Fotoğraf görüntülenemedi.')),
    ),
  );
}

String _flowError(Object error) =>
    error is SawFlawApiException || error is SawFlawLocationException
    ? error.toString()
    : 'Bağlantı kurulamadı. Yeniden deneyebilirsin.';

Future<GpsMeasurement> _liveGps(SawFlawReportDraft draft) async {
  final p = await draft.readLivePosition();
  if (!p.accuracy.isFinite || p.accuracy < 0) {
    throw const SawFlawLocationException('GPS hassasiyeti alınamadı.');
  }
  return GpsMeasurement(p.latitude, p.longitude, p.accuracy, p.timestamp);
}

class _NotificationsScreenState extends State<NotificationsScreen> {
  Future<List<InboxNotification>?>? _future;
  bool _opening = false;

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    _future ??= _load();
  }

  Future<List<InboxNotification>?> _load() async {
    final api = SawFlawDependencies.of(context).api;
    return await api.hasSession() ? api.getNotifications() : null;
  }

  Future<void> _open(InboxNotification item) async {
    if (_opening) return;
    setState(() => _opening = true);
    final api = SawFlawDependencies.of(context).api;
    try {
      if (item.readAt == null) await api.readNotification(item.id);
      if (!mounted) return;
      final id = item.submissionId;
      if (id == null || item.invalid) {
        await showDialog<void>(
          context: context,
          builder: (context) => AlertDialog(
            title: Text(item.title),
            content: Text(item.description),
            actions: [
              TextButton(
                onPressed: () => Navigator.pop(context),
                child: const Text('Kapat'),
              ),
            ],
          ),
        );
      } else {
        final screen = switch (item.kind) {
          'match-request' => SawFlawScreen.matchingDecision,
          'retake-request' => SawFlawScreen.rephotoRequired,
          _ => SawFlawScreen.notificationReceivedDetail,
        };
        await Navigator.pushNamed(
          context,
          screen.route,
          arguments: item.kind == 'analysis-result' ? item : id,
        );
      }
    } catch (error) {
      if (mounted) {
        ScaffoldMessenger.of(
          context,
        ).showSnackBar(SnackBar(content: Text(_flowError(error))));
      }
    } finally {
      if (mounted) {
        setState(() {
          _opening = false;
          _future = _load();
        });
      }
    }
  }

  @override
  Widget build(BuildContext context) => FigmaPage(
    title: 'Bildirimler',
    subtitle: 'Başvurularınla ilgili uygulama içi bildirimler.',
    showBack: false,
    bottomNavigation: true,
    activeTab: SawFlawTab.history,
    children: [
      Row(
        children: [
          for (final (mode, label, screen) in [
            (NotificationMode.all, 'Tümü', SawFlawScreen.notificationsAll),
            (
              NotificationMode.received,
              'Alındı',
              SawFlawScreen.notificationsReceived,
            ),
            (
              NotificationMode.review,
              'İnceleme',
              SawFlawScreen.notificationsReview,
            ),
          ]) ...[
            Expanded(
              child: _FilterTab(
                label: label,
                selected: widget.mode == mode,
                onTap: () {
                  if (!_opening && widget.mode != mode) _go(context, screen);
                },
              ),
            ),
            if (mode != NotificationMode.review) const SizedBox(width: 7),
          ],
        ],
      ),
      FutureBuilder<List<InboxNotification>?>(
        future: _future,
        builder: (context, snapshot) {
          if (snapshot.connectionState != ConnectionState.done) {
            return const Center(child: CircularProgressIndicator());
          }
          if (snapshot.hasError) {
            return _InlineLoadError(
              message: _flowError(snapshot.error!),
              onRetry: () => setState(() { _future = _load(); }),
            );
          }
          final items = snapshot.data;
          if (items == null) {
            return _SignedOutPrompt(
              onTap: () => _go(context, SawFlawScreen.signIn),
            );
          }
          final filtered = items
              .where(
                (item) => switch (widget.mode) {
                  NotificationMode.all => true,
                  NotificationMode.received => item.kind == 'analysis-result',
                  NotificationMode.review =>
                    item.kind == 'match-request' ||
                        item.kind == 'retake-request',
                },
              )
              .toList();
          if (filtered.isEmpty) {
            return const _EmptyState(message: 'Bu türde bildirim yok.');
          }
          return Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              for (final item in filtered)
                _InboxCard(
                  event: item,
                  onTap: _opening ? null : () => _open(item),
                ),
            ],
          );
        },
      ),
    ],
  );
}

class InboxScreen extends StatelessWidget {
  const InboxScreen({super.key});
  @override
  Widget build(BuildContext context) =>
      const NotificationsScreen(mode: NotificationMode.all);
}

class _InboxCard extends StatelessWidget {
  const _InboxCard({required this.event, required this.onTap});
  final InboxNotification event;
  final VoidCallback? onTap;
  @override
  Widget build(BuildContext context) => Padding(
    padding: const EdgeInsets.only(bottom: 8),
    child: Material(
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
                style: const TextStyle(
                  fontSize: 12,
                  color: SawFlawColors.muted,
                ),
              ),
              if (event.invalid) const FigmaStatusChip('Yanıtlanamaz'),
              if (event.readAt == null)
                const Text(
                  'Okunmadı',
                  style: TextStyle(color: SawFlawColors.blue, fontSize: 11),
                ),
            ],
          ),
        ),
      ),
    ),
  );
}

class MatchingDecisionScreen extends StatefulWidget {
  const MatchingDecisionScreen({super.key, this.submissionId});
  final String? submissionId;
  @override
  State<MatchingDecisionScreen> createState() => _MatchingDecisionScreenState();
}

class _MatchingDecisionScreenState extends State<MatchingDecisionScreen> {
  MatchList? _list;
  String? _error, _selected;
  bool _busy = false;
  final _keys = WriteKeys();

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    if (_list == null && !_busy && widget.submissionId != null) _load();
  }

  Future<void> _load() async {
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      final list = await SawFlawDependencies.of(
        context,
      ).api.getMatches(widget.submissionId!);
      if (mounted) {
        setState(() {
          _list = list;
          _selected = null;
        });
      }
    } catch (error) {
      if (mounted) setState(() => _error = _flowError(error));
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _decide(String? id) async {
    final list = _list;
    if (_busy || list == null) return;
    final op = '${list.version}:${id ?? 'none'}';
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      await SawFlawDependencies.of(context).api.decideMatch(
        widget.submissionId!,
        list.version,
        id,
        _keys.forOperation(op),
      );
      _keys.complete(op);
      if (!mounted) return;
      Navigator.pop(context);
      ScaffoldMessenger.of(context).showSnackBar(
        const SnackBar(content: Text('Eşleşme kararın kaydedildi.')),
      );
    } on SawFlawApiException catch (error) {
      if (!mounted) return;
      if (error.statusCode == 409) {
        _keys.complete(op);
        setState(() {
          _list = null;
          _selected = null;
        });
        await _load();
        if (mounted && _list != null) {
          setState(
            () => _error =
                'Aday listesi değişti. Güncel listeyi yeniden değerlendir.',
          );
        }
      } else {
        setState(() => _error = _flowError(error));
      }
    } catch (error) {
      if (mounted) setState(() => _error = _flowError(error));
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final list = _list;
    final awaiting = list?.matchStatus.toLowerCase() == 'awaitinguser';
    return FigmaPage(
      title: 'Benzer çukur bulundu',
      subtitle: 'Aynı fiziksel çukur olup olmadığını sen seç.',
      children: [
        if (_busy) const Center(child: CircularProgressIndicator()),
        if (_error != null)
          FigmaInfoBox(
            title: 'Eşleşme',
            message: _error!,
            color: SawFlawColors.paleAmber,
          ),
        if (widget.submissionId == null)
          const FigmaInfoBox(
            title: 'Başvuru gerekli',
            message: 'Eşleşme isteğini bildirim kutundan aç.',
          )
        else if (list == null && !_busy)
          FigmaPrimaryButton(label: 'Yenile', onPressed: _load)
        else if (list != null && !awaiting)
          const FigmaInfoBox(
            title: 'İstek kapandı',
            message: 'Bu başvuru artık eşleşme yanıtı beklemiyor.',
          )
        else if (list != null) ...[
          if (list.candidates.isEmpty)
            FigmaInfoBox(
              title: 'Güncel aday yok',
              message: list.requiresEmptyConfirmation
                  ? 'Önceki adaylar kaldırıldı. Yeni kayıt için açık onayın gerekiyor.'
                  : 'Bu liste için yanıt gerekmiyor.',
            ),
          for (final candidate in list.candidates)
            FigmaCard(
              child: Column(
                children: [
                  SizedBox(
                    height: 150,
                    child: candidate.safeMediaAssetId != null
                        ? _PublicCrop(candidate.safeMediaAssetId!)
                        : SawFlawMap(
                            config: SawFlawDependencies.of(context).api.config,
                            initialCenter: LatLng(
                              candidate.latitude,
                              candidate.longitude,
                            ),
                            initialZoom: 15,
                            selectedPoint: LatLng(
                              candidate.latitude,
                              candidate.longitude,
                            ),
                          ),
                  ),
                  Text(
                    'Çukur #${_shortId(candidate.roadIssueId)} · ${candidate.observerCount} doğrulayıcı',
                  ),
                  if (candidate.distanceMeters != null)
                    Text('${candidate.distanceMeters!.round()} m'),
                  FigmaSecondaryButton(
                    label: _selected == candidate.roadIssueId
                        ? 'Seçildi'
                        : 'Bu çukuru seç',
                    onPressed: _busy
                        ? null
                        : () =>
                              setState(() => _selected = candidate.roadIssueId),
                  ),
                ],
              ),
            ),
          if (list.candidates.isNotEmpty)
            FigmaPrimaryButton(
              label: 'Seçilen çukuru onayla',
              onPressed: _busy || _selected == null
                  ? null
                  : () => _decide(_selected),
            ),
          if (list.candidates.isNotEmpty || list.requiresEmptyConfirmation)
            FigmaSecondaryButton(
              label: list.candidates.isEmpty
                  ? 'Yeni kayıt için onayla'
                  : 'Hiçbiri',
              onPressed: _busy ? null : () => _decide(null),
            ),
        ],
      ],
    );
  }
}

class RephotoScreen extends StatefulWidget {
  const RephotoScreen({super.key, this.submissionId});
  final String? submissionId;
  @override
  State<RephotoScreen> createState() => _RephotoScreenState();
}

class _RephotoScreenState extends State<RephotoScreen> {
  XFile? _photo;
  bool _busy = false;
  String? _error;
  final _keys = WriteKeys();
  Future<void> _pick(SawFlawPhotoSource source) async {
    if (_busy) return;
    setState(() => _busy = true);
    try {
      final photo = await SawFlawDependencies.of(
        context,
      ).draft.pickRephoto(source);
      if (mounted && photo != null) {
        setState(() {
          _photo = photo;
          _error = null;
          _keys.complete('rephoto');
        });
      }
    } catch (error) {
      if (mounted) setState(() => _error = _flowError(error));
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _send() async {
    if (_busy || _photo == null || widget.submissionId == null) return;
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      await SawFlawDependencies.of(context).api.uploadRephoto(
        widget.submissionId!,
        _photo!,
        _keys.forOperation('rephoto'),
      );
      if (mounted) {
        Navigator.pop(context);
        ScaffoldMessenger.of(context).showSnackBar(
          const SnackBar(content: Text('Yeni fotoğraf gönderildi.')),
        );
      }
    } catch (error) {
      if (mounted) setState(() => _error = _flowError(error));
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) => FigmaPage(
    title: 'Yeni fotoğraf gerekli',
    children: [
      if (widget.submissionId == null)
        const FigmaInfoBox(
          title: 'Başvuru gerekli',
          message: 'Yeniden fotoğraf isteğini bildirim kutundan aç.',
        )
      else ...[
        if (_photo != null) _DraftPhoto(photo: _photo, height: 180, radius: 12),
        FigmaPrimaryButton(
          label: 'Kamera ile çek',
          onPressed: _busy ? null : () => _pick(SawFlawPhotoSource.camera),
        ),
        FigmaSecondaryButton(
          label: 'Galeriden seç',
          onPressed: _busy ? null : () => _pick(SawFlawPhotoSource.gallery),
        ),
        FigmaPrimaryButton(
          label: 'Yeni fotoğrafı gönder',
          onPressed: _busy || _photo == null ? null : _send,
        ),
      ],
      if (_busy) const Center(child: CircularProgressIndicator()),
      if (_error != null)
        FigmaInfoBox(title: 'İşlem tamamlanamadı', message: _error!),
    ],
  );
}

class NearbyIssuesScreen extends StatefulWidget {
  const NearbyIssuesScreen({super.key});
  @override
  State<NearbyIssuesScreen> createState() => _NearbyIssuesScreenState();
}

class _NearbyIssuesScreenState extends State<NearbyIssuesScreen> {
  List<NearbyIssue>? _issues;
  bool _busy = false;
  String? _error;
  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    if (_issues == null && !_busy && _error == null) _load();
  }

  Future<void> _load() async {
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      final gps = await _liveGps(SawFlawDependencies.of(context).draft);
      if (!mounted) return;
      final issues = await SawFlawDependencies.of(context).api.getNearby(
        gps.latitude,
        gps.longitude,
        gps.accuracy,
        gps.measuredAt,
      );
      if (mounted) setState(() => _issues = issues);
    } catch (error) {
      if (mounted) {
        setState(() {
          _issues = null;
          _error = _flowError(error);
        });
      }
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) => FigmaPage(
    title: 'Yakınındaki çukurlar',
    subtitle: 'Canlı GPS konumuna göre aktif kayıtlar.',
    children: [
      if (_busy) const Center(child: CircularProgressIndicator()),
      if (_error != null)
        FigmaInfoBox(title: 'Konum alınamadı', message: _error!),
      if (_issues?.isEmpty == true && !_busy)
        const _EmptyState(message: 'Yakında yayımlanmış çukur yok.'),
      for (final issue in _issues ?? const <NearbyIssue>[])
        FigmaCard(
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Text(
                'Çukur #${_shortId(issue.roadIssueId)} · ${issue.distanceMeters.round()} m',
                style: const TextStyle(fontWeight: FontWeight.w700),
              ),
              Text('${issue.observerCount} bağımsız doğrulayıcı'),
              if (issue.safeMediaAssetId != null)
                Padding(
                  padding: const EdgeInsets.symmetric(vertical: 8),
                  child: SizedBox(
                    height: 140,
                    width: double.infinity,
                    child: _PublicCrop(issue.safeMediaAssetId!),
                  ),
                ),
              FigmaSecondaryButton(
                label: 'Detayı gör',
                onPressed: _busy || issue.reportId == null
                    ? null
                    : () => Navigator.pushNamed(
                        context,
                        SawFlawScreen.issueDetail.route,
                        arguments: issue.reportId,
                      ),
              ),
              FigmaPrimaryButton(
                label: 'Ben de gördüm',
                onPressed: _busy || !issue.canConfirm
                    ? null
                    : () => Navigator.pushNamed(
                        context,
                        SawFlawScreen.confirmContribution.route,
                        arguments: issue,
                      ),
              ),
            ],
          ),
        ),
      FigmaSecondaryButton(
        label: 'Konumu yenile',
        onPressed: _busy ? null : _load,
      ),
    ],
  );
}

class IssueDetailScreen extends StatefulWidget {
  const IssueDetailScreen({super.key, this.reportId});
  final String? reportId;
  @override
  State<IssueDetailScreen> createState() => _IssueDetailScreenState();
}

class _IssueDetailScreenState extends State<IssueDetailScreen> {
  Future<PublicReport>? _future;
  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    if (widget.reportId != null) {
      _future ??= SawFlawDependencies.of(
        context,
      ).api.getPublicReport(widget.reportId!);
    }
  }

  @override
  Widget build(BuildContext context) {
    if (widget.reportId == null) {
      return FigmaPage(
        title: 'Çukur detayı',
        children: const [
          FigmaInfoBox(
            title: 'Kayıt seçilmedi',
            message: 'Haritadan bir çukur seç.',
          ),
        ],
      );
    }
    return FutureBuilder<PublicReport>(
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
                message: _flowError(snapshot.error!),
              ),
            ],
          );
        }
        final r = snapshot.data!;
        return FigmaPage(
          title: 'Çukur detayı',
          subtitle: 'Yayımlanmış kamu kaydı.',
          children: [
            if (r.safeMediaAssetId != null)
              SizedBox(height: 200, child: _PublicCrop(r.safeMediaAssetId!)),
            SizedBox(
              height: 250,
              child: SawFlawMap(
                config: SawFlawDependencies.of(context).api.config,
                initialCenter: LatLng(r.latitude, r.longitude),
                initialZoom: 15,
                reports: [r],
                selectedReportId: r.id,
              ),
            ),
            FigmaCard(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text(
                    'Aktif çukur · #${_shortId(r.roadIssueId)}',
                    style: const TextStyle(fontWeight: FontWeight.w700),
                  ),
                  Text(
                    '${r.latitude.toStringAsFixed(5)}, ${r.longitude.toStringAsFixed(5)}',
                  ),
                  Text('Yayımlanma: ${_shortDate(r.publishedAt)}'),
                  Text(
                    'Bağımsız doğrulayıcı: ${r.confirmingUsers} · Yoğunluk: ${r.density}',
                  ),
                ],
              ),
            ),
            FigmaPrimaryButton(
              label: 'Ben de gördüm',
              onPressed: () => Navigator.pushNamed(
                context,
                SawFlawScreen.confirmContribution.route,
                arguments: NearbyIssue(
                  r.roadIssueId,
                  r.id,
                  r.latitude,
                  r.longitude,
                  0,
                  r.confirmingUsers,
                  true,
                  r.safeMediaAssetId,
                ),
              ),
            ),
          ],
        );
      },
    );
  }
}

class ConfirmContributionScreen extends StatefulWidget {
  const ConfirmContributionScreen({super.key, this.issue});
  final NearbyIssue? issue;
  @override
  State<ConfirmContributionScreen> createState() =>
      _ConfirmContributionScreenState();
}

class _ConfirmContributionScreenState extends State<ConfirmContributionScreen> {
  bool _busy = false;
  String? _error;
  GpsMeasurement? _measurement;
  final _keys = WriteKeys();
  Future<void> _send() async {
    if (_busy || widget.issue == null) return;
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      _measurement ??= await _liveGps(SawFlawDependencies.of(context).draft);
      if (!mounted) return;
      await SawFlawDependencies.of(context).api.confirmIssue(
        widget.issue!.roadIssueId,
        _measurement!,
        _keys.forOperation('confirm'),
      );
      if (mounted) {
        Navigator.pushReplacementNamed(
          context,
          SawFlawScreen.contributionAdded.route,
        );
      }
    } on SawFlawApiException catch (error) {
      if (error.statusCode != null && error.statusCode! < 500) {
        _measurement = null;
        _keys.complete('confirm');
      }
      if (mounted) setState(() => _error = _flowError(error));
    } catch (error) {
      if (mounted) setState(() => _error = _flowError(error));
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) => FigmaPage(
    title: 'Gözlemini doğrula',
    subtitle: 'Fotoğrafsız katkın canlı GPS ile doğrulanır.',
    children: [
      if (widget.issue == null)
        const FigmaInfoBox(
          title: 'Kayıt seçilmedi',
          message: 'Yakındaki bir çukuru seç.',
        )
      else ...[
        if (widget.issue!.safeMediaAssetId != null)
          SizedBox(
            height: 200,
            child: _PublicCrop(widget.issue!.safeMediaAssetId!),
          ),
        FigmaCard(
          child: Text(
            'Çukur #${_shortId(widget.issue!.roadIssueId)} · ${widget.issue!.observerCount} doğrulayıcı',
          ),
        ),
        const FigmaInfoBox(
          title: 'Aynı çukur olduğundan emin misin?',
          message:
              'Her kullanıcı yalnızca bir bağımsız katkı verir. Konumun yeniden ölçülür.',
        ),
        FigmaPrimaryButton(
          label: 'Evet, aynı çukuru gördüm',
          onPressed: _busy ? null : _send,
        ),
      ],
      if (_busy) const Center(child: CircularProgressIndicator()),
      if (_error != null)
        FigmaInfoBox(title: 'Doğrulama yapılamadı', message: _error!),
      FigmaSecondaryButton(
        label: 'Vazgeç',
        onPressed: _busy ? null : () => Navigator.maybePop(context),
      ),
    ],
  );
}
