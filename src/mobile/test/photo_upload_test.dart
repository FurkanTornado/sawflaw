import 'dart:convert';
import 'dart:io';
import 'dart:typed_data';

import 'package:flutter_test/flutter_test.dart';
import 'package:image_picker/image_picker.dart';
import 'package:sawflaw/core/api/sawflaw_api_client.dart';
import 'package:sawflaw/core/services/photo_upload_file.dart';

// Bu dosya widget binding'i başlatmaz; binding gerçek HTTP isteklerini engeller.
void main() {
  late HttpServer server;
  late Directory tempDir;
  late List<String> bodies;
  late (int, Map<String, Object?>) reply;

  setUp(() async {
    bodies = [];
    reply = (202, _receipt);
    tempDir = await Directory.systemTemp.createTemp('sawflaw_upload_test');
    server = await HttpServer.bind(InternetAddress.loopbackIPv4, 0);
    server.listen((request) async {
      final bytes = await request.fold<List<int>>(
        [],
        (all, c) => all..addAll(c),
      );
      bodies.add(latin1.decode(bytes));
      request.response
        ..statusCode = reply.$1
        ..headers.contentType = ContentType.json
        ..write(jsonEncode(reply.$2));
      await request.response.close();
    });
  });

  tearDown(() async {
    await server.close(force: true);
    await tempDir.delete(recursive: true);
  });

  Future<UploadReceipt> upload(String name, List<int> bytes) async {
    final file = await File('${tempDir.path}/$name').writeAsBytes(bytes);
    final client = SawFlawApiClient(
      config: SawFlawConfig(apiBaseUrl: 'http://127.0.0.1:${server.port}'),
      tokenStore: _MemoryTokenStore(),
    );
    return client.uploadPhoto(
      photo: XFile(file.path),
      idempotencyKey: 'test-key',
      captureSource: 'gallery',
      locationSource: 'pin',
      latitude: 40.1,
      longitude: 29.0,
    );
  }

  Matcher failsWith(String text) => throwsA(
    isA<SawFlawApiException>().having(
      (e) => e.message,
      'message',
      contains(text),
    ),
  );

  // Uzantılar bilerek yanıltıcı: tür yalnız içerikten belirlenmeli.
  for (final (name, bytes, mime) in [
    ('photo.png', _jpeg, 'image/jpeg'),
    ('photo.jpg', _png, 'image/png'),
    ('photo', _webp, 'image/webp'),
  ]) {
    test('$name is sent as $mime based on its content', () async {
      final receipt = await upload(name, bytes);

      expect(receipt.submissionId, 'submission-1');
      final filePart = bodies.single
          .split('\r\n--')
          .singleWhere((part) => part.contains('name="file"'));
      expect(filePart.toLowerCase(), contains('content-type: $mime\r\n'));
      expect(filePart, endsWith(latin1.decode(bytes)));
      expect(bodies.single, contains('name="locationSource"\r\n\r\npin\r\n'));
    });
  }

  test('unsupported content is rejected before any request', () async {
    final heic = [0, 0, 0, 24, ...'ftypheic'.codeUnits, 0, 0, 0, 0];
    await expectLater(upload('photo.jpg', heic), failsWith('desteklenmiyor'));
    await expectLater(upload('empty.jpg', []), failsWith('desteklenmiyor'));
    expect(bodies, isEmpty);
  });

  test('photo over 15 MB is rejected, exactly 15 MB is sent', () async {
    Uint8List jpegOf(int length) => Uint8List(length)..setAll(0, _jpeg);

    await expectLater(
      upload('big.jpg', jpegOf(maxPhotoUploadBytes + 1)),
      failsWith('en fazla 15 MB'),
    );
    expect(bodies, isEmpty);

    await upload('limit.jpg', jpegOf(maxPhotoUploadBytes));
    expect(bodies, hasLength(1));
  });

  test('server photo errors are shown in Turkish', () async {
    reply = (
      400,
      {'errorCode': 'file_too_large', 'error': 'Uploaded media exceeds bound.'},
    );
    await expectLater(upload('a.jpg', _jpeg), failsWith('boyutu aşıyor'));
  });
}

const _jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x02, 0xFF, 0xD9];
const _png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x01];
final _webp = [...'RIFF'.codeUnits, 4, 0, 0, 0, ...'WEBPVP8 '.codeUnits];

const _receipt = {
  'submissionId': 'submission-1',
  'processingStatus': 'Queued',
  'publicationStatus': 'Pending',
  'matchStatus': 'NotChecked',
};

class _MemoryTokenStore implements AccessTokenStore {
  @override
  Future<String?> readToken() async => 'test-token';
  @override
  Future<DateTime?> readExpiry() async =>
      DateTime.now().toUtc().add(const Duration(minutes: 5));
  @override
  Future<void> write(String token, DateTime expiresAt) async {}
  @override
  Future<void> clear() async {}
}
