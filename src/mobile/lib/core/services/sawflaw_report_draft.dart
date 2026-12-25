import 'dart:convert';
import 'dart:math';

import 'package:exif/exif.dart';
import 'package:geolocator/geolocator.dart';
import 'package:image_picker/image_picker.dart';
import 'package:latlong2/latlong.dart';

enum SawFlawPhotoSource { camera, gallery }

abstract interface class SawFlawPhotoPicker {
  Future<XFile?> pick(SawFlawPhotoSource source);
}

class DeviceSawFlawPhotoPicker implements SawFlawPhotoPicker {
  DeviceSawFlawPhotoPicker([ImagePicker? picker])
    : _picker = picker ?? ImagePicker();
  static const _maxPhotoEdge = 2560.0;
  static const _photoQuality = 85;
  final ImagePicker _picker;

  @override
  Future<XFile?> pick(SawFlawPhotoSource source) => _picker.pickImage(
    source: source == SawFlawPhotoSource.camera
        ? ImageSource.camera
        : ImageSource.gallery,
    // Kamera fotoğrafı sunucunun 5 MB sınırını aşmasın diye seçerken
    // küçültülür; yerel seçici fotoğrafın yönünü korur.
    maxWidth: source == SawFlawPhotoSource.camera ? _maxPhotoEdge : null,
    maxHeight: source == SawFlawPhotoSource.camera ? _maxPhotoEdge : null,
    imageQuality: source == SawFlawPhotoSource.camera ? _photoQuality : null,
    requestFullMetadata: true,
  );
}

abstract interface class SawFlawLocationProvider {
  Future<Position> currentPosition();
}

class DeviceSawFlawLocationProvider implements SawFlawLocationProvider {
  @override
  Future<Position> currentPosition() async {
    if (!await Geolocator.isLocationServiceEnabled()) {
      throw const SawFlawLocationException(
        'Konum servisleri kapalı. Elle pin seçebilirsin.',
      );
    }
    var permission = await Geolocator.checkPermission();
    if (permission == LocationPermission.denied) {
      permission = await Geolocator.requestPermission();
    }
    if (permission == LocationPermission.denied) {
      throw const SawFlawLocationException(
        'Konum izni verilmedi. Haritada elle pin seçebilirsin.',
      );
    }
    if (permission == LocationPermission.deniedForever) {
      throw const SawFlawLocationException(
        'Konum izni ayarlardan kapalı. Haritada elle pin seçebilirsin.',
      );
    }
    return Geolocator.getCurrentPosition(
      locationSettings: const LocationSettings(accuracy: LocationAccuracy.high),
    );
  }
}

/// Reads only GPS coordinates. Other EXIF fields are never stored in the draft.
Future<LatLng?> readPhotoLocation(XFile photo) async {
  try {
    final tags = await readExifFromBytes(await photo.readAsBytes());
    double? coordinate(
      String key,
      String positive,
      String negative,
      double limit,
    ) {
      final values = tags['GPS GPS$key']?.values.toList();
      final direction = tags['GPS GPS${key}Ref']?.printable.trim().toUpperCase();
      if (values == null ||
          values.length != 3 ||
          (direction != positive && direction != negative)) {
        return null;
      }
      double number(dynamic value) =>
          value is Ratio ? value.toDouble() : (value as num).toDouble();
      final degrees = number(values[0]),
          minutes = number(values[1]),
          seconds = number(values[2]);
      if (!degrees.isFinite ||
          !minutes.isFinite ||
          !seconds.isFinite ||
          degrees < 0 ||
          minutes < 0 ||
          minutes >= 60 ||
          seconds < 0 ||
          seconds >= 60) {
        return null;
      }
      final result = degrees + minutes / 60 + seconds / 3600;
      if (result > limit) return null;
      return direction == negative ? -result : result;
    }

    final lat = coordinate('Latitude', 'N', 'S', 90);
    final lon = coordinate('Longitude', 'E', 'W', 180);
    return lat == null || lon == null ? null : LatLng(lat, lon);
  } catch (_) {
    return null;
  }
}

class SawFlawLocationException implements Exception {
  const SawFlawLocationException(this.message);
  final String message;
  @override
  String toString() => message;
}

class SawFlawReportDraft {
  SawFlawReportDraft({
    SawFlawPhotoPicker? photoPicker,
    SawFlawLocationProvider? locationProvider,
    Future<LatLng?> Function(XFile)? photoLocationReader,
  }) : _photoPicker = photoPicker ?? DeviceSawFlawPhotoPicker(),
       _locationProvider = locationProvider ?? DeviceSawFlawLocationProvider(),
       _photoLocationReader = photoLocationReader ?? readPhotoLocation;

  final SawFlawPhotoPicker _photoPicker;
  final SawFlawLocationProvider _locationProvider;
  final Future<LatLng?> Function(XFile) _photoLocationReader;
  XFile? photo;
  String? captureSource;
  DateTime? capturedAt;
  LatLng? selectedPoint;
  double? accuracyMeters;
  DateTime? measuredAt;
  bool isManualPin = false;
  bool isExifLocation = false;
  String? _idempotencyKey;

  /// Sunucunun beklediği konum kaynağı.
  String get locationSource => isManualPin
      ? 'pin'
      : isExifLocation
      ? 'exif'
      : 'gps';

  String get idempotencyKey => _idempotencyKey ??= _newIdempotencyKey();

  Future<Position> readLivePosition() => _locationProvider.currentPosition();

  Future<XFile?> pickRephoto(SawFlawPhotoSource source) =>
      _photoPicker.pick(source);

  Future<XFile?> pickPhoto(SawFlawPhotoSource source) async {
    final picked = await _photoPicker.pick(source);
    if (picked == null) return null;
    photo = picked;
    captureSource = source.name;
    capturedAt = source == SawFlawPhotoSource.camera
        ? DateTime.now().toUtc()
        : null;
    selectedPoint = source == SawFlawPhotoSource.gallery
        ? await _photoLocationReader(picked)
        : null;
    isExifLocation = selectedPoint != null;
    accuracyMeters = null;
    measuredAt = null;
    isManualPin = false;
    _idempotencyKey = null;
    return picked;
  }

  Future<LatLng> useDeviceLocation() async {
    if (captureSource == 'gallery') {
      throw const SawFlawLocationException(
        'Galeri fotoğrafı için haritada çekim konumunu elle pinle; bugünkü GPS bu fotoğrafın yeri sayılmaz.',
      );
    }
    final position = await _locationProvider.currentPosition();
    selectedPoint = LatLng(position.latitude, position.longitude);
    accuracyMeters = position.accuracy.isFinite ? position.accuracy : null;
    measuredAt = position.timestamp.toUtc();
    isManualPin = false;
    isExifLocation = false;
    _idempotencyKey = null;
    return selectedPoint!;
  }

  void chooseManualPin(LatLng point) {
    selectedPoint = point;
    accuracyMeters = null;
    measuredAt = null;
    isManualPin = true;
    isExifLocation = false;
    _idempotencyKey = null;
  }

  void clear() {
    photo = null;
    captureSource = null;
    capturedAt = null;
    selectedPoint = null;
    accuracyMeters = null;
    measuredAt = null;
    isManualPin = false;
    isExifLocation = false;
    _idempotencyKey = null;
  }

  String _newIdempotencyKey() {
    final random = Random.secure();
    return base64UrlEncode(
      List<int>.generate(24, (_) => random.nextInt(256)),
    ).replaceAll('=', '');
  }
}
