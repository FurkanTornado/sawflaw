import 'dart:typed_data';

import 'package:http_parser/http_parser.dart';

/// Sunucunun varsayılan `Media:MaxUploadBytes` sınırı (15 MB).
const maxPhotoUploadBytes = 15 * 1024 * 1024;

/// Fotoğraf türünü dosya adından değil içerikten belirler; sunucu da bildirilen
/// türü dosya imzasıyla karşılaştırır. Desteklenmeyen içerikte `null` döner.
MediaType? detectPhotoType(Uint8List bytes) {
  if (_hasBytes(bytes, 0, const [0xFF, 0xD8, 0xFF])) {
    return MediaType('image', 'jpeg');
  }
  if (_hasBytes(bytes, 0, const [
    0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, //
  ])) {
    return MediaType('image', 'png');
  }
  if (_hasBytes(bytes, 0, 'RIFF'.codeUnits) &&
      _hasBytes(bytes, 8, 'WEBP'.codeUnits)) {
    return MediaType('image', 'webp');
  }
  return null;
}

bool _hasBytes(Uint8List bytes, int offset, List<int> expected) {
  if (bytes.length < offset + expected.length) return false;
  for (var i = 0; i < expected.length; i++) {
    if (bytes[offset + i] != expected[i]) return false;
  }
  return true;
}
