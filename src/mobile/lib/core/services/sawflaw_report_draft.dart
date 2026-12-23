import 'dart:convert';
import 'dart:math';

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
    maxWidth: _maxPhotoEdge,
    maxHeight: _maxPhotoEdge,
    imageQuality: _photoQuality,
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
  }) : _photoPicker = photoPicker ?? DeviceSawFlawPhotoPicker(),
       _locationProvider = locationProvider ?? DeviceSawFlawLocationProvider();

  final SawFlawPhotoPicker _photoPicker;
  final SawFlawLocationProvider _locationProvider;
  XFile? photo;
  String? captureSource;
  DateTime? capturedAt;
  LatLng? selectedPoint;
  double? accuracyMeters;
  DateTime? measuredAt;
  bool isManualPin = false;
  String? _idempotencyKey;

  /// Sunucunun beklediği konum kaynağı.
  String get locationSource => isManualPin ? 'pin' : 'gps';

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
    selectedPoint = null;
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
    _idempotencyKey = null;
    return selectedPoint!;
  }

  void chooseManualPin(LatLng point) {
    selectedPoint = point;
    accuracyMeters = null;
    measuredAt = null;
    isManualPin = true;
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
    _idempotencyKey = null;
  }

  String _newIdempotencyKey() {
    final random = Random.secure();
    return base64UrlEncode(
      List<int>.generate(24, (_) => random.nextInt(256)),
    ).replaceAll('=', '');
  }
}
