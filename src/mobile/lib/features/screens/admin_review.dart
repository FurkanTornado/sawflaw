part of 'sawflaw_screens.dart';

class AdminQueueScreen extends StatefulWidget {
  const AdminQueueScreen({super.key});
  @override
  State<AdminQueueScreen> createState() => _AdminQueueScreenState();
}

class _AdminQueueScreenState extends State<AdminQueueScreen> {
  List<AdminReviewItem>? _items;
  String? _error;
  int _page = 1;
  bool _loading = false;

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    if (_items == null && !_loading && _error == null) _load();
  }

  Future<void> _load() async {
    final api = SawFlawDependencies.of(context).api;
    if (api is! AdminSawFlawApi) return;
    setState(() {
      _loading = true;
      _error = null;
    });
    try {
      final items = await (api as AdminSawFlawApi).getReviewQueue(_page);
      if (mounted) setState(() => _items = items);
    } catch (error) {
      if (mounted) setState(() => _error = error.toString());
    } finally {
      if (mounted) setState(() => _loading = false);
    }
  }

  @override
  Widget build(BuildContext context) => FigmaPage(
    title: 'Yönetim',
    subtitle: 'İnceleme bekleyen başvurular',
    showBack: false,
    children: [
      FigmaSecondaryButton(
        label: 'Listeyi yenile',
        onPressed: _loading
            ? null
            : () {
                _page = 1;
                _load();
              },
      ),
      if (_loading) const Center(child: CircularProgressIndicator()),
      if (_error != null) _InlineLoadError(message: _error!, onRetry: _load),
      if (!_loading && _items?.isEmpty == true)
        const _EmptyState(
          message: 'Bekleyen başvuru yok. Yeni başvurular burada görünür.',
        ),
      for (final item in _items ?? [])
        FigmaCard(
          child: ListTile(
            contentPadding: EdgeInsets.zero,
            title: Text('Başvuru #${_shortId(item.id)}'),
            subtitle: Text('${item.ownerEmail} · Fotoğraf v${item.version}'),
            trailing: const Icon(Icons.chevron_right),
            onTap: _loading
                ? null
                : () async {
                    await Navigator.of(context).push(
                      MaterialPageRoute<void>(
                        builder: (_) => AdminReviewScreen(id: item.id),
                      ),
                    );
                    if (mounted) {
                      _page = 1;
                      _load();
                    }
                  },
          ),
        ),
      if (!_loading && (_items?.length ?? 0) >= 25)
        FigmaSecondaryButton(
          label: 'Sonraki sayfa',
          onPressed: () {
            _page++;
            _load();
          },
        ),
      if (!_loading && _page > 1)
        FigmaSecondaryButton(
          label: 'Önceki sayfa',
          onPressed: () {
            _page--;
            _load();
          },
        ),
    ],
  );
}

class AdminReviewScreen extends StatefulWidget {
  const AdminReviewScreen({super.key, required this.id});
  final String id;
  @override
  State<AdminReviewScreen> createState() => _AdminReviewScreenState();
}

class _AdminReviewScreenState extends State<AdminReviewScreen> {
  AdminReviewDetail? _detail;
  Uint8List? _image, _crop;
  String? _error;
  bool _loading = false, _sending = false, _privacy = false;
  String _action = 'approve';
  final _reason = TextEditingController();
  final _keys = WriteKeys();
  String? _fingerprint;

  AdminSawFlawApi get _api =>
      SawFlawDependencies.of(context).api as AdminSawFlawApi;

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    if (_detail == null && !_loading && _error == null) _load();
  }

  Future<void> _load() async {
    final api = _api;
    setState(() {
      _loading = true;
      _error = null;
      _privacy = false;
      _detail = null;
      _image = null;
      _crop = null;
    });
    try {
      final detail = await api.getReviewDetail(widget.id);
      final image = detail.imageUrl == null
          ? null
          : await api.getReviewMedia(detail.imageUrl!);
      final crop = detail.cropUrl == null
          ? null
          : await api.getReviewMedia(detail.cropUrl!);
      if (mounted) {
        setState(() {
          _detail = detail;
          _image = image;
          _crop = crop;
        });
      }
    } catch (error) {
      if (mounted) setState(() => _error = error.toString());
    } finally {
      if (mounted) setState(() => _loading = false);
    }
  }

  Future<void> _submit() async {
    if (_sending || _detail == null) return;
    final reason = _reason.text.trim();
    if (reason.isEmpty || reason.length > 500) {
      setState(
        () => _error =
            'Karar gerekçesi gerekli ve en fazla 500 karakter olabilir.',
      );
      return;
    }
    if (_action == 'approve' &&
        (!_privacy || _crop == null || _image == null)) {
      setState(
        () => _error =
            'Fotoğrafı ve kırpımı inceleyip kişisel veri kontrolünü onaylayın.',
      );
      return;
    }
    final api = _api;
    final version = _detail!.item.version;
    final fingerprint = '${widget.id}:$version:$_action:$reason';
    if (_fingerprint != fingerprint) {
      if (_fingerprint != null) _keys.complete(_fingerprint!);
      _fingerprint = fingerprint;
    }
    final key = _keys.forOperation(fingerprint);
    setState(() {
      _sending = true;
      _error = null;
    });
    try {
      if (_action == 'approve') {
        await api.approveReview(widget.id, version, reason, key);
      } else {
        await api.decideReview(widget.id, _action, reason, key);
      }
      _keys.complete(fingerprint);
      if (mounted) {
        ScaffoldMessenger.of(
          context,
        ).showSnackBar(const SnackBar(content: Text('Karar kaydedildi.')));
        Navigator.of(context).pop();
      }
    } catch (error) {
      if (!mounted) return;
      if (error is SawFlawApiException && error.statusCode == 409) {
        _keys.complete(fingerprint);
        _fingerprint = null;
        await _load();
        if (mounted) {
          setState(
            () =>
                _error = 'Başvuru değişti. Güncel fotoğrafı yeniden inceleyin.',
          );
        }
      } else {
        setState(() => _error = error.toString());
      }
    } finally {
      if (mounted) setState(() => _sending = false);
    }
  }

  @override
  void dispose() {
    _reason.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final detail = _detail;
    final canApprove =
        detail != null &&
        detail.processingStatus == 'Succeeded' &&
        detail.matchStatus != 'AwaitingUser' &&
        detail.item.status == 'Review' &&
        detail.detections.any((d) => d.primary) &&
        _crop != null &&
        _image != null &&
        detail.latitude != null &&
        detail.longitude != null;
    return FigmaPage(
      title: 'Başvuru inceleme',
      subtitle: '#${_shortId(widget.id)}',
      children: [
        if (_loading) const Center(child: CircularProgressIndicator()),
        if (_error != null) _InlineLoadError(message: _error!, onRetry: _load),
        if (detail != null) ...[
          Text('Fotoğraf v${detail.item.version} · ${detail.item.ownerEmail}'),
          if (_image != null)
            AspectRatio(
              aspectRatio: 1.4,
              child: LayoutBuilder(
                builder: (context, box) {
                  final w = detail.width?.toDouble(),
                      h = detail.height?.toDouble();
                  return Stack(
                    fit: StackFit.expand,
                    children: [
                      Image.memory(
                        _image!,
                        fit: BoxFit.contain,
                        gaplessPlayback: false,
                      ),
                      if (w != null && h != null && w > 0 && h > 0)
                        CustomPaint(
                          painter: _DetectionPainter(w, h, detail.detections),
                        ),
                    ],
                  );
                },
              ),
            ),
          if (_crop != null) ...[
            const Text('Yayımlanacak kırpım'),
            Image.memory(_crop!, height: 150, fit: BoxFit.contain),
          ],
          for (final detection in detail.detections)
            Text(
              '${detection.primary ? 'Esas tespit' : 'Tespit'} · Güven %${(detection.confidence * 100).toStringAsFixed(1)}',
            ),
          Text(
            detail.latitude == null || detail.longitude == null
                ? 'Konum yok'
                : 'Konum: ${detail.latitude!.toStringAsFixed(5)}, ${detail.longitude!.toStringAsFixed(5)}',
          ),
          Wrap(
            spacing: 8,
            children: [
              for (final (value, label) in [
                ('approve', 'Onayla'),
                ('reject', 'Reddet'),
                ('request_rephoto', 'Yeni fotoğraf iste'),
              ])
                ChoiceChip(
                  label: Text(label),
                  selected: _action == value,
                  onSelected: _sending || (value == 'approve' && !canApprove)
                      ? null
                      : (_) => setState(() {
                          _action = value;
                          _privacy = false;
                        }),
                ),
            ],
          ),
          if (_action == 'approve')
            CheckboxListTile(
              contentPadding: EdgeInsets.zero,
              title: const Text(
                'Kırpımda yüz, plaka veya kişisel veri bulunmadığını doğruladım.',
              ),
              value: _privacy,
              onChanged: _sending || !canApprove
                  ? null
                  : (v) => setState(() => _privacy = v ?? false),
            ),
          TextField(
            controller: _reason,
            maxLength: 500,
            maxLines: 3,
            decoration: const InputDecoration(labelText: 'Karar gerekçesi'),
          ),
          FigmaPrimaryButton(
            label: _sending ? 'Gönderiliyor…' : 'Kararı gönder',
            onPressed: _sending || (_action == 'approve' && !canApprove)
                ? null
                : _submit,
          ),
        ],
      ],
    );
  }
}

class _DetectionPainter extends CustomPainter {
  const _DetectionPainter(this.width, this.height, this.detections);
  final double width, height;
  final List<AdminDetection> detections;
  @override
  void paint(Canvas canvas, Size size) {
    final scale = (size.width / width < size.height / height)
        ? size.width / width
        : size.height / height;
    final dx = (size.width - width * scale) / 2,
        dy = (size.height - height * scale) / 2;
    for (final d in detections) {
      final paint = Paint()
        ..color = d.primary ? SawFlawColors.green : SawFlawColors.amber
        ..style = PaintingStyle.stroke
        ..strokeWidth = 2;
      canvas.drawRect(
        Rect.fromLTWH(
          dx + d.x * scale,
          dy + d.y * scale,
          d.width * scale,
          d.height * scale,
        ),
        paint,
      );
    }
  }

  @override
  bool shouldRepaint(_DetectionPainter oldDelegate) =>
      width != oldDelegate.width ||
      height != oldDelegate.height ||
      detections != oldDelegate.detections;
}
