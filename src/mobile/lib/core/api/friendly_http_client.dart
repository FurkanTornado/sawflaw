import 'dart:async';
import 'dart:io';

import 'package:http/http.dart' as http;

import 'sawflaw_api_client.dart';

/// Bounds every request and replaces raw network errors, so no screen shows a
/// platform message. Uploads get longer because sending the photo counts too.
class FriendlyHttpClient extends http.BaseClient {
  FriendlyHttpClient(
    this._inner, {
    this.requestTimeout = const Duration(seconds: 20),
    this.uploadTimeout = const Duration(minutes: 2),
  });

  static const _offline = SawFlawApiException(
    'Sunucuya bağlanılamadı. Bağlantını kontrol edip yeniden dene.',
  );
  static const _slow = SawFlawApiException(
    'Sunucu zamanında yanıt vermedi. Yeniden deneyebilirsin.',
  );

  final http.Client _inner;
  final Duration requestTimeout, uploadTimeout;

  @override
  Future<http.StreamedResponse> send(http.BaseRequest request) async {
    final limit = request is http.MultipartRequest
        ? uploadTimeout
        : requestTimeout;
    try {
      final response = await _inner.send(request).timeout(limit);
      return http.StreamedResponse(
        response.stream
            .timeout(limit)
            .handleError(
              (Object error, StackTrace trace) =>
                  Error.throwWithStackTrace(_translate(error), trace),
            ),
        response.statusCode,
        contentLength: response.contentLength,
        request: response.request,
        headers: response.headers,
        isRedirect: response.isRedirect,
        persistentConnection: response.persistentConnection,
        reasonPhrase: response.reasonPhrase,
      );
    } catch (error, trace) {
      Error.throwWithStackTrace(_translate(error), trace);
    }
  }

  static Object _translate(Object error) => switch (error) {
    TimeoutException() => _slow,
    http.ClientException() || IOException() => _offline,
    _ => error,
  };

  @override
  void close() => _inner.close();
}
