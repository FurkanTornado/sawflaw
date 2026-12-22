/// Synthetic UI-only data. This repository has no network or device adapters.
abstract interface class SawFlawMockRepository {
  List<MockSubmission> get recentSubmissions;
  List<MockIssue> get nearbyIssues;
  List<MockInboxEvent> get inboxEvents;
}

final class MockSubmission {
  const MockSubmission({
    required this.submissionId,
    required this.title,
    required this.location,
    required this.status,
  });

  final String submissionId;
  final String title;
  final String location;
  final String status;
}

final class MockIssue {
  const MockIssue({
    required this.roadIssueId,
    required this.location,
    required this.verifierCount,
  });

  final String roadIssueId;
  final String location;
  final int verifierCount;
}

final class MockInboxEvent {
  const MockInboxEvent({
    required this.reportId,
    required this.title,
    required this.description,
    required this.status,
  });

  final String reportId;
  final String title;
  final String description;
  final String status;
}

final class SyntheticSawFlawRepository implements SawFlawMockRepository {
  const SyntheticSawFlawRepository();

  @override
  List<MockSubmission> get recentSubmissions => const [
        MockSubmission(
          submissionId: 'MOCK-SUB-001',
          title: 'Örnek bildirim #SF-001',
          location: 'Çukur · Örnek Cadde',
          status: 'Alındı',
        ),
        MockSubmission(
          submissionId: 'MOCK-SUB-002',
          title: 'Örnek bildirim #SF-002',
          location: 'Çukur · Örnek Sokak',
          status: 'İnceleme',
        ),
      ];

  @override
  List<MockIssue> get nearbyIssues => const [
        MockIssue(
          roadIssueId: 'MOCK-ISSUE-001',
          location: 'Örnek Cadde',
          verifierCount: 3,
        ),
        MockIssue(
          roadIssueId: 'MOCK-ISSUE-002',
          location: 'Örnek Sokak',
          verifierCount: 1,
        ),
        MockIssue(
          roadIssueId: 'MOCK-ISSUE-003',
          location: 'Örnek Bulvar',
          verifierCount: 2,
        ),
      ];

  @override
  List<MockInboxEvent> get inboxEvents => const [
        MockInboxEvent(
          reportId: 'MOCK-REPORT-001',
          title: 'Eşleşme onayın gerekiyor',
          description: 'Benzer bir çukur bulundu · Aynı mı, farklı mı?',
          status: 'Onay bekliyor',
        ),
        MockInboxEvent(
          reportId: 'MOCK-REPORT-002',
          title: 'Fotoğrafın alındı',
          description: 'Gönderim kaydedildi, analiz sürüyor.',
          status: 'Değerlendiriliyor',
        ),
        MockInboxEvent(
          reportId: 'MOCK-REPORT-003',
          title: 'Bildirimin yayımlandı',
          description: 'Yeni örnek çukur haritada görüntülenebilir.',
          status: 'Yayımlandı',
        ),
        MockInboxEvent(
          reportId: 'MOCK-REPORT-004',
          title: 'Yeni fotoğraf gerekli',
          description: 'Örnek durum: yeni fotoğraf isteniyor.',
          status: 'Fotoğraf gerekli',
        ),
      ];
}
