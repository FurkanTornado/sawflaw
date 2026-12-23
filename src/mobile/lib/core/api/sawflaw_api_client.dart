import 'dart:convert';

import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:http/http.dart' as http;
import 'package:image_picker/image_picker.dart';

import '../services/photo_upload_file.dart';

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
  });

  final String apiBaseUrl;
  final String tileUrlTemplate;
  final String tileAttribution;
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

class SawFlawApiClient implements SawFlawApi {
  SawFlawApiClient({
    SawFlawConfig config = const SawFlawConfig(),
    AccessTokenStore? tokenStore,
    http.Client? httpClient,
  }) : _config = config,
       _tokenStore = tokenStore ?? SecureAccessTokenStore(),
       _http = httpClient ?? http.Client();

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
      >= 500 => 'Sunucu şu anda isteği tamamlayamadı (${response.statusCode}).',
      _ => 'İstek tamamlanamadı (${response.statusCode}).',
    };
    throw SawFlawApiException(message, statusCode: response.statusCode);
  }

  String? _errorMessage(String body) {
    try {
      final value = _decodeObject(body);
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
    'Fotoğraf çok büyük; en fazla 5 MB olabilir. Daha küçük bir fotoğraf seç.';
const _unreadablePhotoMessage =
    'Fotoğraf dosyası okunamadı veya bozuk. Başka bir fotoğraf seç.';

/// Sunucunun İngilizce fotoğraf hatalarının kullanıcıya gösterilen karşılıkları.
const _photoErrorMessages = {
  'unsupported_mime': _unsupportedPhotoMessage,
  'mime_signature_mismatch': _unsupportedPhotoMessage,
  'invalid_signature': _unreadablePhotoMessage,
  'empty_file': _unreadablePhotoMessage,
  'file_too_large': 'Fotoğraf sunucunun kabul ettiği boyutu aşıyor.',
  'dimensions_too_large':
      'Fotoğrafın çözünürlüğü çok yüksek. Daha küçük bir fotoğraf seç.',
  'dimensions_too_small':
      'Fotoğrafın çözünürlüğü çok düşük. Daha net bir fotoğraf seç.',
};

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
  });
  final String id;
  final String roadIssueId;
  final double latitude;
  final double longitude;
  final DateTime publishedAt;

  factory PublicReport.fromJson(Map<String, dynamic> json) => PublicReport(
    id: '${json['id']}',
    roadIssueId: '${json['roadIssueId']}',
    latitude: _asDouble(json['latitude']),
    longitude: _asDouble(json['longitude']),
    publishedAt: _asDateTime(json['publishedAt']),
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
