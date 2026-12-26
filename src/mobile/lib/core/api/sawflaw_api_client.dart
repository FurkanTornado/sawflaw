import 'dart:convert';
import 'dart:math';
import 'dart:typed_data';

import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:http/http.dart' as http;
import 'package:image_picker/image_picker.dart';

import '../services/photo_upload_file.dart';
import 'admin_api.dart';
import 'friendly_http_client.dart';

class SawFlawConfig {
  const SawFlawConfig({
    this.apiBaseUrl = const String.fromEnvironment('SAWFLAW_API_BASE_URL'),
    this.tileUrlTemplate = const String.fromEnvironment(
      'SAWFLAW_TILE_URL_TEMPLATE',
      defaultValue: 'https://tile.openstreetmap.org/{z}/{x}/{y}.png',
    ),
    this.tileAttribution = const String.fromEnvironment(
      'SAWFLAW_TILE_ATTRIBUTION',
      defaultValue: '© OpenStreetMap contributors',
    ),
    this.tileAttributionUrl = const String.fromEnvironment(
      'SAWFLAW_TILE_ATTRIBUTION_URL',
      defaultValue: 'https://www.openstreetmap.org/copyright',
    ),
  });

  final String apiBaseUrl;
  final String tileUrlTemplate;
  final String tileAttribution;
  final String tileAttributionUrl;
}

abstract interface class AccessTokenStore {
  Future<String?> readToken();
  Future<DateTime?> readExpiry();
  Future<void> write(String token, DateTime expiresAt);
  Future<void> clear();
}

class SecureAccessTokenStore implements AccessTokenStore {
  SecureAccessTokenStore([FlutterSecureStorage? storage])
    : _storage = storage ?? const FlutterSecureStorage();

  static const _tokenKey = 'sawflaw.access_token';
  static const _expiryKey = 'sawflaw.access_token_expires_at';
  final FlutterSecureStorage _storage;

  @override
  Future<String?> readToken() => _storage.read(key: _tokenKey);

  @override
  Future<DateTime?> readExpiry() async {
    final value = await _storage.read(key: _expiryKey);
    return value == null ? null : DateTime.tryParse(value)?.toUtc();
  }

  @override
  Future<void> write(String token, DateTime expiresAt) async {
    await _storage.write(key: _tokenKey, value: token);
    await _storage.write(
      key: _expiryKey,
      value: expiresAt.toUtc().toIso8601String(),
    );
  }

  @override
  Future<void> clear() async {
    await _storage.delete(key: _tokenKey);
    await _storage.delete(key: _expiryKey);
  }
}

abstract interface class SawFlawApi {
  SawFlawConfig get config;
  Future<void> register(String email, String password);
  Future<void> signIn(String email, String password);
  Future<bool> hasSession();
  Future<void> signOut();
  Future<List<PublicReport>> getPublicReports();
  Future<PublicReport> getPublicReport(String reportId);
  Future<List<OwnedSubmission>> getMySubmissions();
  Future<OwnedSubmission> getMySubmission(String submissionId);
  Future<MatchList> getMatches(String submissionId);
  Future<void> decideMatch(
    String submissionId,
    int version,
    String? roadIssueId,
    String key,
  );
  Future<List<InboxNotification>> getNotifications();
  Future<void> readNotification(String id);
  Future<void> uploadRephoto(String submissionId, XFile photo, String key);
  Future<List<NearbyIssue>> getNearby(
    double latitude,
    double longitude,
    double accuracy,
    DateTime measuredAt,
  );
  Future<void> confirmIssue(String id, GpsMeasurement measurement, String key);
  Future<UploadReceipt> uploadPhoto({
    required XFile photo,
    required String idempotencyKey,
    required String captureSource,
    required String locationSource,
    required double latitude,
    required double longitude,
    double? accuracyMeters,
    DateTime? capturedAt,
    DateTime? measuredAt,
  });
}

class SawFlawApiClient implements SawFlawApi, AdminSawFlawApi {
  SawFlawApiClient({
    SawFlawConfig config = const SawFlawConfig(),
    AccessTokenStore? tokenStore,
    http.Client? httpClient,
  }) : _config = config,
       _tokenStore = tokenStore ?? SecureAccessTokenStore(),
       _http = FriendlyHttpClient(httpClient ?? http.Client());

  final SawFlawConfig _config;
  final AccessTokenStore _tokenStore;
  final http.Client _http;

  @override
  SawFlawConfig get config => _config;

  Uri _uri(String path) {
    final base = _config.apiBaseUrl.trim();
    if (base.isEmpty) {
      throw const SawFlawApiException(
        'API adresi ayarlanmamış. SAWFLAW_API_BASE_URL değerini yapılandırın.',
      );
    }
    final baseUri = Uri.tryParse(base);
    if (baseUri == null ||
        !const {'http', 'https'}.contains(baseUri.scheme) ||
        baseUri.host.isEmpty) {
      throw const SawFlawApiException(
        'API adresi geçerli bir HTTP(S) adresi olmalı.',
      );
    }
    return baseUri.resolve(path);
  }

  @override
  Future<void> register(String email, String password) async {
    final response = await _http.post(
      _uri('/api/auth/register'),
      headers: const {'content-type': 'application/json'},
      body: jsonEncode({'email': email.trim(), 'password': password}),
    );
    if (response.statusCode != 201) _throwFor(response);
  }

  @override
  Future<void> signIn(String email, String password) async {
    final response = await _http.post(
      _uri('/api/auth/login'),
      headers: const {'content-type': 'application/json'},
      body: jsonEncode({'email': email.trim(), 'password': password}),
    );
    if (response.statusCode != 200) _throwFor(response);
    final payload = _decodeObject(response.body);
    final token = payload['accessToken'];
    final expiresAt = DateTime.tryParse('${payload['expiresAt'] ?? ''}');
    if (token is! String || token.isEmpty || expiresAt == null) {
      throw const SawFlawApiException(
        'Giriş yanıtındaki erişim anahtarı geçersiz.',
      );
    }
    await _tokenStore.write(token, expiresAt);
  }

  Future<String?> _validToken() async {
    final token = await _tokenStore.readToken();
    if (token == null || token.isEmpty) return null;
    final expiry = await _tokenStore.readExpiry();
    if (expiry == null || !expiry.isAfter(DateTime.now().toUtc())) {
      await _tokenStore.clear();
      return null;
    }
    return token;
  }

  @override
  Future<bool> hasSession() async => await _validToken() != null;

  @override
  Future<void> signOut() => _tokenStore.clear();

  // Claims only control presentation. Every admin endpoint requires server authorization.
  @override
  Future<bool> hasAdminSession() async {
    final token = await _validToken();
    if (token == null) return false;
    try {
      final parts = token.split('.');
      if (parts.length != 3) return false;
      final claims = jsonDecode(
        utf8.decode(base64Url.decode(base64Url.normalize(parts[1]))),
      );
      if (claims is! Map) return false;
      final roles = claims['role'];
      return roles == 'admin' || (roles is List && roles.contains('admin'));
    } on FormatException {
      return false;
    }
  }

  @override
  Future<List<AdminReviewItem>> getReviewQueue(int page) async {
    final json = _decodeObject(
      (await _get(
        '/api/admin/review?filter=review&page=$page&pageSize=25',
      )).body,
    );
    return (json['items'] as List)
        .map((e) => AdminReviewItem.fromJson(_object(e)))
        .toList();
  }

  @override
  Future<AdminReviewDetail> getReviewDetail(String id) async =>
      AdminReviewDetail.fromJson(
        _decodeObject((await _get('/api/admin/submissions/$id')).body),
      );

  @override
  Future<Uint8List> getReviewMedia(String path) async {
    if (!RegExp(
      r'^/api/submissions/[0-9a-fA-F-]+/media/[0-9]+(/crop)?$',
    ).hasMatch(path)) {
      throw const SawFlawApiException('Geçersiz medya adresi.');
    }
    return (await _get(path)).bodyBytes;
  }

  Future<void> _reviewWrite(
    String path,
    Map<String, Object> body,
    String key, {
    required bool patch,
  }) async {
    final headers = await _headers(authenticated: true);
    headers['content-type'] = 'application/json';
    headers['Idempotency-Key'] = key;
    final response = patch
        ? await _http.patch(
            _uri(path),
            headers: headers,
            body: jsonEncode(body),
          )
        : await _http.post(
            _uri(path),
            headers: headers,
            body: jsonEncode(body),
          );
    if (response.statusCode != 200) _throwFor(response);
  }

  @override
  Future<void> approveReview(
    String id,
    int mediaVersion,
    String reason,
    String key,
  ) => _reviewWrite(
    '/api/admin/submissions/$id/approve',
    {'reason': reason, 'mediaVersion': mediaVersion},
    key,
    patch: false,
  );

  @override
  Future<void> decideReview(
    String id,
    String type,
    String reason,
    String key,
  ) => _reviewWrite(
    '/api/admin/submissions/$id/decision',
    {'type': type, 'reason': reason},
    key,
    patch: true,
  );

  Future<http.Response> _get(String path) async {
    final response = await _http.get(
      _uri(path),
      headers: await _headers(authenticated: true),
    );
    if (response.statusCode != 200) _throwFor(response);
    return response;
  }

  @override
  Future<MatchList> getMatches(String submissionId) async => MatchList.fromJson(
    _decodeObject((await _get('/api/submissions/$submissionId/matches')).body),
  );

  @override
  Future<void> decideMatch(
    String submissionId,
    int version,
    String? roadIssueId,
    String key,
  ) async {
    final response = await _http.post(
      _uri('/api/submissions/$submissionId/match-decision'),
      headers: {
        ...await _headers(authenticated: true),
        'content-type': 'application/json',
        'Idempotency-Key': key,
      },
      body: jsonEncode({
        'candidateListVersion': version,
        'decisionKind': roadIssueId == null ? 'none' : 'selected',
        'selectedRoadIssueId': roadIssueId,
      }),
    );
    if (response.statusCode == 409 &&
        _decodeObject(response.body)['errorCode'] == 'stale_candidate_list') {
      throw const SawFlawApiException(
        'Aday listesi değişti. Güncel listeyi yeniden değerlendir.',
        statusCode: 409,
      );
    }
    if (response.statusCode != 200) _throwFor(response);
  }

  @override
  Future<List<InboxNotification>> getNotifications() async {
    final decoded = jsonDecode((await _get('/api/notifications')).body);
    if (decoded is! List) {
      throw const SawFlawApiException('Bildirim yanıtı okunamadı.');
    }
    return decoded
        .map((item) => InboxNotification.fromJson(_object(item)))
        .toList();
  }

  @override
  Future<void> readNotification(String id) async {
    final response = await _http.patch(
      _uri('/api/notifications/$id/read'),
      headers: {
        ...await _headers(authenticated: true),
        'Idempotency-Key': 'read:$id',
      },
    );
    if (response.statusCode != 200) _throwFor(response);
  }

  @override
  Future<List<NearbyIssue>> getNearby(
    double latitude,
    double longitude,
    double accuracy,
    DateTime measuredAt,
  ) async {
    final uri = _uri('/api/road-issues/nearby').replace(
      queryParameters: {
        'latitude': '$latitude',
        'longitude': '$longitude',
        'accuracyMeters': '$accuracy',
        'locationSource': 'gps',
        'measuredAt': measuredAt.toUtc().toIso8601String(),
      },
    );
    final response = await _http.get(uri);
    if (response.statusCode != 200) _throwFor(response);
    final items = _decodeObject(response.body)['items'];
    if (items is! List) {
      throw const SawFlawApiException('Yakın kayıtlar okunamadı.');
    }
    return items.map((item) => NearbyIssue.fromJson(_object(item))).toList();
  }

  @override
  Future<void> confirmIssue(
    String id,
    GpsMeasurement measurement,
    String key,
  ) async {
    final response = await _http.post(
      _uri('/api/road-issues/$id/confirmations'),
      headers: {
        ...await _headers(authenticated: true),
        'content-type': 'application/json',
        'Idempotency-Key': key,
      },
      body: jsonEncode({
        'latitude': measurement.latitude,
        'longitude': measurement.longitude,
        'accuracyMeters': measurement.accuracy,
        'measuredAt': measurement.measuredAt.toUtc().toIso8601String(),
        'locationSource': 'gps',
      }),
    );
    if (response.statusCode != 200 && response.statusCode != 201) {
      _throwFor(response);
    }
  }

  @override
  Future<void> uploadRephoto(
    String submissionId,
    XFile photo,
    String key,
  ) async {
    final headers = await _headers(authenticated: true);
    final bytes = await photo.readAsBytes();
    final type = detectPhotoType(bytes);
    if (type == null) throw const SawFlawApiException(_unsupportedPhotoMessage);
    if (bytes.length > maxPhotoUploadBytes) {
      throw const SawFlawApiException(_photoTooLargeMessage);
    }
    final request =
        http.MultipartRequest(
            'POST',
            _uri('/api/submissions/$submissionId/media'),
          )
          ..headers.addAll(headers)
          ..headers['Idempotency-Key'] = key
          ..files.add(
            http.MultipartFile.fromBytes(
              'file',
              bytes,
              filename: 'photo.${type.subtype}',
              contentType: type,
            ),
          );
    final response = await http.Response.fromStream(await _http.send(request));
    if (response.statusCode != 202 && response.statusCode != 200) {
      _throwFor(response);
    }
  }

  Future<Map<String, String>> _headers({bool authenticated = false}) async {
    if (!authenticated) {
      return const {};
    }
    final token = await _validToken();
    if (token == null) {
      throw const SawFlawApiException('Bu işlem için giriş yapın.');
    }
    return {'authorization': 'Bearer $token'};
  }

  @override
  Future<List<PublicReport>> getPublicReports() async {
    final response = await _http.get(_uri('/api/reports/map'));
    if (response.statusCode != 200) {
      _throwFor(response);
    }
    final decoded = jsonDecode(response.body);
    if (decoded is! List) {
      throw const SawFlawApiException('Harita yanıtı okunamadı.');
    }
    return decoded.map((item) => PublicReport.fromJson(_object(item))).toList();
  }

  @override
  Future<PublicReport> getPublicReport(String reportId) async {
    final response = await _http.get(_uri('/api/reports/$reportId'));
    if (response.statusCode != 200) {
      _throwFor(response);
    }
    return PublicReport.fromJson(_decodeObject(response.body));
  }

  @override
  Future<List<OwnedSubmission>> getMySubmissions() async {
    final response = await _http.get(
      _uri('/api/submissions/me'),
      headers: await _headers(authenticated: true),
    );
    if (response.statusCode != 200) {
      _throwFor(response);
    }
    final decoded = jsonDecode(response.body);
    if (decoded is! List) {
      throw const SawFlawApiException('Gönderim yanıtı okunamadı.');
    }
    return decoded
        .map((item) => OwnedSubmission.fromJson(_object(item)))
        .toList();
  }

  @override
  Future<OwnedSubmission> getMySubmission(String submissionId) async {
    final response = await _http.get(
      _uri('/api/submissions/$submissionId'),
      headers: await _headers(authenticated: true),
    );
    if (response.statusCode != 200) {
      _throwFor(response);
    }
    return OwnedSubmission.fromJson(_decodeObject(response.body));
  }

  @override
  Future<UploadReceipt> uploadPhoto({
    required XFile photo,
    required String idempotencyKey,
    required String captureSource,
    required String locationSource,
    required double latitude,
    required double longitude,
    double? accuracyMeters,
    DateTime? capturedAt,
    DateTime? measuredAt,
  }) async {
    final token = await _validToken();
    if (token == null) {
      throw const SawFlawApiException('Fotoğraf göndermek için giriş yapın.');
    }
    if (idempotencyKey.trim().isEmpty || idempotencyKey.trim().length > 200) {
      throw const SawFlawApiException('Gönderim anahtarı geçersiz.');
    }

    final bytes = await photo.readAsBytes();
    final contentType = detectPhotoType(bytes);
    if (contentType == null) {
      throw const SawFlawApiException(_unsupportedPhotoMessage);
    }
    if (bytes.length > maxPhotoUploadBytes) {
      throw const SawFlawApiException(_photoTooLargeMessage);
    }

    final request = http.MultipartRequest('POST', _uri('/api/submissions'))
      ..headers['authorization'] = 'Bearer $token'
      ..headers['Idempotency-Key'] = idempotencyKey
      ..fields['captureSource'] = captureSource
      ..fields['locationSource'] = locationSource
      ..fields['latitude'] = latitude.toString()
      ..fields['longitude'] = longitude.toString();
    if (accuracyMeters != null) {
      request.fields['accuracyMeters'] = accuracyMeters.toString();
    }
    if (capturedAt != null) {
      request.fields['capturedAt'] = capturedAt.toUtc().toIso8601String();
    }
    if (measuredAt != null) {
      request.fields['measuredAt'] = measuredAt.toUtc().toIso8601String();
    }
    request.files.add(
      http.MultipartFile.fromBytes(
        'file',
        bytes,
        filename: 'photo.${contentType.subtype}',
        contentType: contentType,
      ),
    );
    final streamed = await _http.send(request);
    final response = await http.Response.fromStream(streamed);
    if (response.statusCode != 200 && response.statusCode != 202) {
      _throwFor(response);
    }
    return UploadReceipt.fromJson(_decodeObject(response.body));
  }

  Never _throwFor(http.Response response) {
    final message = switch (response.statusCode) {
      400 => _errorMessage(response.body) ?? 'İstek bilgileri geçersiz.',
      401 => 'E-posta veya şifre geçersiz; oturum sona ermiş olabilir.',
      403 => 'Bu işlem için yetkiniz yok.',
      404 => 'İstenen kayıt bulunamadı.',
      409 => _errorMessage(response.body) ?? 'İstek mevcut kayıtla çakışıyor.',
      413 => 'Fotoğraf sunucunun kabul ettiği boyutu aşıyor.',
      422 => _errorMessage(response.body) ?? 'Konum doğrulanamadı.',
      >= 500 => 'Sunucu şu anda isteği tamamlayamadı (${response.statusCode}).',
      _ => 'İstek tamamlanamadı (${response.statusCode}).',
    };
    throw SawFlawApiException(message, statusCode: response.statusCode);
  }

  String? _errorMessage(String body) {
    try {
      final value = _decodeObject(body);
      final locationError = _locationErrorMessages[value['errorCode']];
      if (locationError != null) return locationError;
      final photoError = _photoErrorMessages[value['errorCode']];
      if (photoError != null) return photoError;
      final error = value['error'] ?? value['title'];
      return error is String ? error : null;
    } on FormatException {
      return null;
    }
  }

  Map<String, dynamic> _decodeObject(String body) => _object(jsonDecode(body));

  Map<String, dynamic> _object(Object? value) => value is Map<String, dynamic>
      ? value
      : throw const SawFlawApiException('Sunucu yanıtı okunamadı.');
}

const _unsupportedPhotoMessage =
    'Bu dosya türü desteklenmiyor. JPEG, PNG veya WebP bir fotoğraf seç.';
const _photoTooLargeMessage =
    'Fotoğraf çok büyük; en fazla 15 MB olabilir. Daha küçük bir fotoğraf seç.';
const _unreadablePhotoMessage =
    'Fotoğraf dosyası okunamadı veya bozuk. Başka bir fotoğraf seç.';

/// Sunucunun İngilizce fotoğraf hatalarının kullanıcıya gösterilen karşılıkları.
const _photoErrorMessages = {
  'unsupported_mime': _unsupportedPhotoMessage,
  'mime_signature_mismatch': _unsupportedPhotoMessage,
  'invalid_signature': _unreadablePhotoMessage,
  'empty_file': _unreadablePhotoMessage,
  'file_too_large': 'Fotoğraf sunucunun kabul ettiği boyutu aşıyor.',
  'invalid_multipart': 'Fotoğraf sunucunun kabul ettiği boyutu aşıyor.',
  'dimensions_too_large':
      'Fotoğrafın çözünürlüğü çok yüksek. Daha küçük bir fotoğraf seç.',
  'dimensions_too_small':
      'Fotoğrafın çözünürlüğü çok düşük. Daha net bir fotoğraf seç.',
};

const _locationErrorMessages = {
  'proximity_not_live_gps': 'Fotoğrafsız doğrulama için canlı GPS gerekli.',
  'proximity_invalid_measurement': 'GPS ölçümü geçersiz. Konumunu yeniden al.',
  'proximity_measured_in_future': 'GPS zamanı geçersiz. Konumunu yeniden al.',
  'proximity_stale': 'GPS ölçümü eski. Konumunu yeniden al.',
  'proximity_too_inaccurate':
      'GPS yeterince hassas değil. Açık bir alanda yeniden dene.',
  'proximity_too_far': 'Bu çukura doğrulama için yeterince yakın değilsin.',
};

/// Aynı işlem belirsiz bir ağ hatasından sonra aynı anahtarı kullanır.
class WriteKeys {
  final _keys = <String, String>{};
  String forOperation(String operation) => _keys.putIfAbsent(operation, () {
    final random = Random.secure();
    return base64UrlEncode(
      List<int>.generate(24, (_) => random.nextInt(256)),
    ).replaceAll('=', '');
  });
  void complete(String operation) => _keys.remove(operation);
}

class GpsMeasurement {
  const GpsMeasurement(
    this.latitude,
    this.longitude,
    this.accuracy,
    this.measuredAt,
  );
  final double latitude, longitude, accuracy;
  final DateTime measuredAt;
}

class MatchCandidate {
  const MatchCandidate({
    required this.roadIssueId,
    required this.latitude,
    required this.longitude,
    this.distanceMeters,
    this.observerCount = 0,
    this.safeMediaAssetId,
  });
  final String roadIssueId;
  final double latitude, longitude;
  final double? distanceMeters;
  final int observerCount;
  final String? safeMediaAssetId;
  factory MatchCandidate.fromJson(Map<String, dynamic> json) => MatchCandidate(
    roadIssueId: _asString(json['roadIssueId']),
    latitude: _asDouble(json['latitude']),
    longitude: _asDouble(json['longitude']),
    distanceMeters: (json['distanceMeters'] as num?)?.toDouble(),
    observerCount: (json['observerCount'] as num?)?.toInt() ?? 0,
    safeMediaAssetId: json['safeMediaAssetId'] as String?,
  );
}

class MatchList {
  const MatchList(
    this.version,
    this.requiresEmptyConfirmation,
    this.candidates,
    this.matchStatus,
  );
  final int version;
  final bool requiresEmptyConfirmation;
  final List<MatchCandidate> candidates;
  final String matchStatus;
  factory MatchList.fromJson(Map<String, dynamic> json) => MatchList(
    _asInt(json['candidateListVersion']),
    json['requiresEmptyConfirmation'] == true,
    (json['candidates'] as List)
        .take(3)
        .map((e) => MatchCandidate.fromJson(e as Map<String, dynamic>))
        .toList(),
    _asString(json['matchStatus']),
  );
}

class NearbyIssue {
  const NearbyIssue(
    this.roadIssueId,
    this.reportId,
    this.latitude,
    this.longitude,
    this.distanceMeters,
    this.observerCount,
    this.canConfirm, [
    this.safeMediaAssetId,
  ]);
  final String roadIssueId;
  final String? reportId;
  final double latitude, longitude, distanceMeters;
  final int observerCount;
  final bool canConfirm;
  final String? safeMediaAssetId;
  factory NearbyIssue.fromJson(Map<String, dynamic> json) => NearbyIssue(
    _asString(json['roadIssueId']),
    json['reportId'] as String?,
    _asDouble(json['latitude']),
    _asDouble(json['longitude']),
    _asDouble(json['distanceMeters']),
    (json['observerCount'] as num?)?.toInt() ?? 0,
    json['canConfirmWithoutPhoto'] == true,
    json['safeMediaAssetId'] as String?,
  );
}

class InboxNotification {
  const InboxNotification(
    this.id,
    this.kind,
    this.payload,
    this.invalid,
    this.readAt,
  );
  final String id, kind;
  final Map<String, dynamic> payload;
  final bool invalid;
  final DateTime? readAt;
  String? get submissionId => payload['submissionId'] as String?;
  String? get invalidReason => !invalid
      ? null
      : kind == 'retake-request'
      ? 'Bu fotoğraf isteği kapandı; yeni fotoğraf göndermen gerekmiyor.'
      : 'Eşleşme listesi veya başvuru durumu değişti; bu istek artık yanıtlanamaz.';
  String get description {
    if (invalid) return invalidReason!;
    if (payload['outcome'] == 'ReturnedToReview') {
      return 'Bağlı olduğun kayıt kapandı, başvurun yeniden inceleniyor.';
    }
    return switch (kind) {
      'match-request' => 'Benzer çukur için eşleşme onayın gerekiyor.',
      'retake-request' =>
        'Yeni fotoğraf isteniyor.${payload['reason'] is String ? ' ${payload['reason']}' : ''}',
      'analysis-result' => switch (payload['action'] ?? payload['outcome']) {
        'reject' => 'Başvurun uygun bulunmadı.',
        'Published' || 'Detected' => 'Analiz sonucu hazır.',
        'NoDetection' ||
        'LowConfidence' ||
        'InvalidQuality' ||
        'ManualReview' => 'Başvurun incelemeye alındı.',
        _ => 'Başvurunun analiz durumu güncellendi.',
      },
      _ => 'Bildirim durumu güncellendi.',
    };
  }

  String get title => switch (kind) {
    'match-request' => 'Eşleşme onayın gerekiyor',
    'retake-request' => 'Yeni fotoğraf gerekli',
    'analysis-result' => 'Analiz sonucu',
    _ => 'Bildirim',
  };
  factory InboxNotification.fromJson(Map<String, dynamic> json) =>
      InboxNotification(
        _asString(json['id']),
        _asString(json['kind']),
        json['payload'] is Map<String, dynamic>
            ? json['payload'] as Map<String, dynamic>
            : const {},
        json['invalid'] == true,
        DateTime.tryParse('${json['readAt'] ?? ''}'),
      );
}

class SawFlawApiException implements Exception {
  const SawFlawApiException(this.message, {this.statusCode});
  final String message;
  final int? statusCode;
  @override
  String toString() => message;
}

class PublicReport {
  const PublicReport({
    required this.id,
    required this.roadIssueId,
    required this.latitude,
    required this.longitude,
    required this.publishedAt,
    this.confirmingUsers = 0,
    this.density = 1,
    this.safeMediaAssetId,
  });
  final String id;
  final String roadIssueId;
  final double latitude;
  final double longitude;
  final DateTime publishedAt;
  final int confirmingUsers, density;

  /// Yöneticinin onayladığı, herkese açık kırpım.
  final String? safeMediaAssetId;

  factory PublicReport.fromJson(Map<String, dynamic> json) => PublicReport(
    id: '${json['id']}',
    roadIssueId: '${json['roadIssueId']}',
    latitude: _asDouble(json['latitude']),
    longitude: _asDouble(json['longitude']),
    publishedAt: _asDateTime(json['publishedAt']),
    confirmingUsers: (json['confirmingUsers'] as num?)?.toInt() ?? 0,
    density: (json['density'] as num?)?.toInt() ?? 1,
    safeMediaAssetId: json['safeMediaAssetId'] as String?,
  );
}

class OwnedSubmission {
  const OwnedSubmission({
    required this.id,
    required this.processingStatus,
    required this.publicationStatus,
    required this.matchStatus,
    required this.currentMediaVersion,
    required this.createdAt,
  });
  final String id;
  final String processingStatus;
  final String publicationStatus;
  final String matchStatus;
  final int currentMediaVersion;
  final DateTime createdAt;

  factory OwnedSubmission.fromJson(Map<String, dynamic> json) =>
      OwnedSubmission(
        id: '${json['id']}',
        processingStatus: '${json['processingStatus']}',
        publicationStatus: '${json['publicationStatus']}',
        matchStatus: '${json['matchStatus']}',
        currentMediaVersion: _asInt(json['currentMediaVersion']),
        createdAt: _asDateTime(json['createdAt']),
      );
}

class UploadReceipt {
  const UploadReceipt({
    required this.submissionId,
    required this.processingStatus,
    required this.publicationStatus,
    required this.matchStatus,
  });
  final String submissionId;
  final String processingStatus;
  final String publicationStatus;
  final String matchStatus;

  factory UploadReceipt.fromJson(Map<String, dynamic> json) => UploadReceipt(
    submissionId: _asString(json['submissionId'] ?? json['id']),
    processingStatus: _asString(json['processingStatus']),
    publicationStatus: _asString(json['publicationStatus']),
    matchStatus: _asString(json['matchStatus']),
  );
}

double _asDouble(Object? value) =>
    value is num ? value.toDouble() : double.parse('$value');

int _asInt(Object? value) => value is int ? value : int.parse('$value');

DateTime _asDateTime(Object? value) {
  final parsed = DateTime.tryParse('$value');
  if (parsed == null) {
    throw const SawFlawApiException('Sunucu yanıtında tarih alanı eksik.');
  }
  return parsed;
}

String _asString(Object? value) {
  if (value is! String || value.isEmpty) {
    throw const SawFlawApiException('Sunucu yanıtında gerekli alan eksik.');
  }
  return value;
}
