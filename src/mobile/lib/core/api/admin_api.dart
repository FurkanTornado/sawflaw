import 'dart:typed_data';

class AdminReviewItem {
  const AdminReviewItem(this.id, this.status, this.version, this.ownerEmail);
  final String id, status, ownerEmail;
  final int version;

  factory AdminReviewItem.fromJson(Map<String, dynamic> json) =>
      AdminReviewItem(
        json['id'] as String,
        json['publicationStatus'] as String,
        json['activeMediaVersion'] as int,
        json['ownerEmail'] as String,
      );
}

class AdminReviewDetail {
  const AdminReviewDetail(
    this.item,
    this.processingStatus,
    this.matchStatus,
    this.latitude,
    this.longitude,
    this.width,
    this.height,
    this.imageUrl,
    this.cropUrl,
    this.detections,
  );
  final AdminReviewItem item;
  final String processingStatus, matchStatus;
  final double? latitude, longitude;
  final int? width, height;
  final String? imageUrl, cropUrl;
  final List<AdminDetection> detections;

  factory AdminReviewDetail.fromJson(Map<String, dynamic> json) {
    final item = AdminReviewItem.fromJson(json);
    final versions = (json['mediaVersions'] as List)
        .cast<Map<String, dynamic>>();
    final media = versions
        .where((m) => m['version'] == item.version)
        .firstOrNull;
    final analyses = (media?['analyses'] as List? ?? [])
        .cast<Map<String, dynamic>>();
    final detections = analyses.isEmpty
        ? <dynamic>[]
        : (analyses.last['detections'] as List? ?? []);
    final location = json['location'] as Map<String, dynamic>;
    return AdminReviewDetail(
      item,
      json['processingStatus'] as String,
      json['matchStatus'] as String,
      (location['latitude'] as num?)?.toDouble(),
      (location['longitude'] as num?)?.toDouble(),
      media?['width'] as int?,
      media?['height'] as int?,
      media?['imageUrl'] as String?,
      media?['cropUrl'] as String?,
      detections
          .map((d) => AdminDetection.fromJson(d as Map<String, dynamic>))
          .toList(),
    );
  }
}

class AdminDetection {
  const AdminDetection(
    this.x,
    this.y,
    this.width,
    this.height,
    this.confidence,
    this.primary,
  );
  final double x, y, width, height, confidence;
  final bool primary;
  factory AdminDetection.fromJson(Map<String, dynamic> json) => AdminDetection(
    (json['x'] as num).toDouble(),
    (json['y'] as num).toDouble(),
    (json['width'] as num).toDouble(),
    (json['height'] as num).toDouble(),
    (json['confidence'] as num).toDouble(),
    json['isPrimary'] as bool,
  );
}

abstract interface class AdminSawFlawApi {
  Future<bool> hasAdminSession();
  Future<List<AdminReviewItem>> getReviewQueue(int page);
  Future<AdminReviewDetail> getReviewDetail(String id);
  Future<Uint8List> getReviewMedia(String path);
  Future<void> approveReview(
    String id,
    int mediaVersion,
    String reason,
    String key,
  );
  Future<void> decideReview(String id, String type, String reason, String key);
}
