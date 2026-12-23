import type {
  AdminDecisionPayload,
  ReviewFilterKey,
  ReviewSubmission,
} from '../types/admin';
import { createSyntheticCropPreview, createSyntheticRoadScene } from '../utils/syntheticImages';

export interface AdminApiClient {
  readonly isMock: boolean;
  readonly mockEndpoints: readonly string[];
  listReviewSubmissions(filter?: ReviewFilterKey, query?: string): Promise<ReviewSubmission[]>;
  getSubmissionDetail(id: string): Promise<ReviewSubmission | null>;
  submitDecision(
    submissionId: string,
    payload: AdminDecisionPayload,
    actorEmail: string,
  ): Promise<ReviewSubmission>;
}

export const MISSING_ADMIN_ENDPOINTS = [
  'GET /api/admin/review',
  'GET /api/admin/submissions/{id}',
  'PATCH /api/admin/submissions/{id}/decision',
  'PATCH /api/admin/road-issues/{id}',
] as const;

function buildInitialMockSubmissions(): ReviewSubmission[] {
  return [
    {
      id: 'sub-041',
      code: 'SUB-2026-041',
      ownerLabel: 'kullanici-018',
      createdAt: '2026-12-22T09:15:00Z',
      updatedAt: '2026-12-22T09:16:30Z',
      description: 'Sağ şeritte derin asfalt çukuru, yağmurda su doluyor.',
      reviewReason: 'ADR-009 yayın öncesi yönetici onayı (çoklu tespit: 2 kutu)',
      processingStatus: 'Succeeded',
      publicationStatus: 'Review',
      matchStatus: 'NoCandidate',
      caseStatus: 'New',
      activeMediaVersion: 1,
      rephotoRequested: false,
      linkedRoadIssueId: null,
      linkedRoadIssueCode: null,
      mediaVersions: [
        {
          version: 1,
          mediaAssetId: 'med-041-v1',
          uploadedAt: '2026-12-22T09:15:00Z',
          captureSource: 'camera',
          imageWidth: 640,
          imageHeight: 400,
          imageDataUrl: createSyntheticRoadScene({
            label: 'Sentetik Sahne #041 · v1',
            roadTone: '#94A3B8',
            potholes: [
              { cx: 315, cy: 215, rx: 64, ry: 38 },
              { cx: 120, cy: 315, rx: 40, ry: 22 },
            ],
            includePrivacyHint: true,
          }),
          cropDataUrl: createSyntheticCropPreview('Esas Kırpım #041 (EXIF yok)'),
          detections: [
            {
              id: 'det-041-1',
              label: 'D40 / Çukur',
              confidence: 0.89,
              x: 0.38,
              y: 0.42,
              width: 0.22,
              height: 0.23,
              isPrimary: true,
            },
            {
              id: 'det-041-2',
              label: 'D40 / Çukur',
              confidence: 0.93,
              x: 0.11,
              y: 0.71,
              width: 0.15,
              height: 0.14,
              isPrimary: false,
            },
          ],
          analysisNote:
            'K01 / ADR-007: Merkeze en yakın kutu (det-041-1) esas tespit seçildi. Kenardaki yüksek güvenli kutu ayrı kayıt açmaz.',
          exifStripped: true,
        },
      ],
      location: {
        gpsLatitude: 41.04282,
        gpsLongitude: 29.00741,
        accuracyMeters: 6.4,
        measuredAt: '2026-12-22T09:14:52Z',
        pinLatitude: 41.04285,
        pinLongitude: 29.00744,
        addressLabel: 'Beşiktaş · Barbaros Blv. çıkışı',
        source: 'gps',
      },
      candidates: [],
      auditLog: [
        {
          id: 'aud-041-1',
          timestamp: '2026-12-22T09:16:30Z',
          actorEmail: 'system@sawflaw.local',
          action: 'Analiz tamamlandı · İncelemeye alındı',
          beforeSummary: 'Processing / Pending',
          afterSummary: 'Succeeded / Review (NoCandidate)',
          reason: 'Yakın aktif aday yok; ADR-009 gereği yayın öncesi yönetici onayı bekleniyor.',
          isMock: true,
        },
      ],
    },
    {
      id: 'sub-042',
      code: 'SUB-2026-042',
      ownerLabel: 'kullanici-034',
      createdAt: '2026-12-22T10:02:00Z',
      updatedAt: '2026-12-22T10:04:10Z',
      description: 'Kavşak girişinde önceki bildirime yakın yeni çökme.',
      reviewReason: 'Çelişkili eşleşme: kullanıcı farklı dedi ancak 2 yakın aktif aday var',
      processingStatus: 'Succeeded',
      publicationStatus: 'Review',
      matchStatus: 'ManualReview',
      caseStatus: 'New',
      activeMediaVersion: 1,
      rephotoRequested: false,
      linkedRoadIssueId: null,
      linkedRoadIssueCode: null,
      mediaVersions: [
        {
          version: 1,
          mediaAssetId: 'med-042-v1',
          uploadedAt: '2026-12-22T10:02:00Z',
          captureSource: 'camera',
          imageWidth: 640,
          imageHeight: 400,
          imageDataUrl: createSyntheticRoadScene({
            label: 'Sentetik Sahne #042 · v1',
            roadTone: '#A1ADB8',
            potholes: [{ cx: 330, cy: 205, rx: 56, ry: 34 }],
          }),
          cropDataUrl: createSyntheticCropPreview('Esas Kırpım #042 (EXIF yok)'),
          detections: [
            {
              id: 'det-042-1',
              label: 'D40 / Çukur',
              confidence: 0.84,
              x: 0.42,
              y: 0.41,
              width: 0.2,
              height: 0.2,
              isPrimary: true,
            },
          ],
          analysisNote: 'Tek geçerli çukur tespiti. 18 m içinde 2 aktif RoadIssue adayı bulundu.',
          exifStripped: true,
        },
      ],
      location: {
        gpsLatitude: 41.00851,
        gpsLongitude: 28.97842,
        accuracyMeters: 9.2,
        measuredAt: '2026-12-22T10:01:45Z',
        pinLatitude: 41.00863,
        pinLongitude: 28.97855,
        addressLabel: 'Fatih · Divanyolu Cad. yanı',
        source: 'pin',
      },
      candidates: [
        {
          roadIssueId: 'iss-108',
          code: 'ISS-108',
          title: 'Divanyolu kavşağı sağ şerit çukuru',
          distanceMeters: 7.5,
          visualScore: 0.78,
          confirmingUsers: 4,
          latitude: 41.00858,
          longitude: 28.97849,
          caseStatus: 'Investigating',
        },
        {
          roadIssueId: 'iss-114',
          code: 'ISS-114',
          title: 'Tramvay geçişi kenarı bozulma',
          distanceMeters: 16.2,
          visualScore: 0.41,
          confirmingUsers: 2,
          latitude: 41.00871,
          longitude: 28.97864,
          caseStatus: 'New',
        },
      ],
      auditLog: [
        {
          id: 'aud-042-1',
          timestamp: '2026-12-22T10:04:10Z',
          actorEmail: 'system@sawflaw.local',
          action: 'Manuel incelemeye yönlendirildi',
          beforeSummary: 'AwaitingUser',
          afterSummary: 'ManualReview / Review',
          reason: 'Kullanıcı "Hiçbiri" seçti; yüksek görsel benzerlik (0.78) nedeniyle denetimli karar gerekli.',
          isMock: true,
        },
      ],
    },
    {
      id: 'sub-043',
      code: 'SUB-2026-043',
      ownerLabel: 'kullanici-011',
      createdAt: '2026-12-21T16:40:00Z',
      updatedAt: '2026-12-22T08:30:00Z',
      description: 'Yeniden fotoğraf yüklendi: gece bulanık çıkan çukurun gündüz çekimi.',
      reviewReason: 'Yeniden fotoğraf (v2) analizi tamamlandı; eski v1 korunuyor',
      processingStatus: 'Succeeded',
      publicationStatus: 'Review',
      matchStatus: 'NoCandidate',
      caseStatus: 'New',
      activeMediaVersion: 2,
      rephotoRequested: false,
      linkedRoadIssueId: null,
      linkedRoadIssueCode: null,
      mediaVersions: [
        {
          version: 1,
          mediaAssetId: 'med-043-v1',
          uploadedAt: '2026-12-21T16:40:00Z',
          captureSource: 'gallery',
          imageWidth: 640,
          imageHeight: 400,
          imageDataUrl: createSyntheticRoadScene({
            label: 'Sentetik Sahne #043 · v1 (Bulanık)',
            roadTone: '#64748B',
            potholes: [{ cx: 310, cy: 210, rx: 45, ry: 25 }],
            blurry: true,
          }),
          cropDataUrl: createSyntheticCropPreview('v1 Kırpım (Düşük kalite)', true),
          detections: [
            {
              id: 'det-043-v1',
              label: 'D40 / Çukur',
              confidence: 0.34,
              x: 0.41,
              y: 0.46,
              width: 0.16,
              height: 0.14,
              isPrimary: true,
            },
          ],
          analysisNote: 'v1 düşük güven (0.34). K08 gereği eski medya korunur.',
          exifStripped: true,
        },
        {
          version: 2,
          mediaAssetId: 'med-043-v2',
          uploadedAt: '2026-12-22T08:28:00Z',
          captureSource: 'camera',
          imageWidth: 640,
          imageHeight: 400,
          imageDataUrl: createSyntheticRoadScene({
            label: 'Sentetik Sahne #043 · v2 (Güncel)',
            roadTone: '#94A3B8',
            potholes: [{ cx: 320, cy: 200, rx: 60, ry: 36 }],
          }),
          cropDataUrl: createSyntheticCropPreview('v2 Esas Kırpım (EXIF yok)'),
          detections: [
            {
              id: 'det-043-v2',
              label: 'D40 / Çukur',
              confidence: 0.91,
              x: 0.4,
              y: 0.4,
              width: 0.21,
              height: 0.2,
              isPrimary: true,
            },
          ],
          analysisNote: 'v2 esas analiz sürümü (0.91). Eski iş yeni sürümü ezmez (AC-11).',
          exifStripped: true,
        },
      ],
      location: {
        gpsLatitude: 40.99012,
        gpsLongitude: 29.02891,
        accuracyMeters: 5.1,
        measuredAt: '2026-12-22T08:27:49Z',
        pinLatitude: 40.99012,
        pinLongitude: 29.02891,
        addressLabel: 'Kadıköy · Söğütlüçeşme Cad.',
        source: 'gps',
      },
      candidates: [],
      auditLog: [
        {
          id: 'aud-043-1',
          timestamp: '2026-12-21T17:10:00Z',
          actorEmail: 'admin@sawflaw.local',
          action: 'Yeniden fotoğraf istendi',
          beforeSummary: 'v1 · Review',
          afterSummary: 'v1 · Yeniden fotoğraf gerekli',
          reason: 'Gece çekimi bulanık, çukur sınırları seçilemiyor.',
          isMock: true,
        },
        {
          id: 'aud-043-2',
          timestamp: '2026-12-22T08:30:00Z',
          actorEmail: 'system@sawflaw.local',
          action: 'Yeni medya (v2) analiz edildi',
          beforeSummary: 'v1 aktif',
          afterSummary: 'v2 aktif · Review',
          reason: 'Aynı Submission altında v2 kaydedildi; v1 arşivde korundu.',
          isMock: true,
        },
      ],
    },
    {
      id: 'sub-044',
      code: 'SUB-2026-044',
      ownerLabel: 'kullanici-052',
      createdAt: '2026-12-20T14:20:00Z',
      updatedAt: '2026-12-21T11:05:00Z',
      description: 'Otobüs durağı önündeki büyük asfalt çukuru.',
      reviewReason: 'Yayımlanmış ve ISS-108 kaydına bağlı aktif bildirim',
      processingStatus: 'Succeeded',
      publicationStatus: 'Published',
      matchStatus: 'LinkedExisting',
      caseStatus: 'Investigating',
      activeMediaVersion: 1,
      rephotoRequested: false,
      linkedRoadIssueId: 'iss-108',
      linkedRoadIssueCode: 'ISS-108',
      mediaVersions: [
        {
          version: 1,
          mediaAssetId: 'med-044-v1',
          uploadedAt: '2026-12-20T14:20:00Z',
          captureSource: 'camera',
          imageWidth: 640,
          imageHeight: 400,
          imageDataUrl: createSyntheticRoadScene({
            label: 'Sentetik Sahne #044 · v1',
            roadTone: '#94A3B8',
            potholes: [{ cx: 300, cy: 205, rx: 70, ry: 42 }],
          }),
          cropDataUrl: createSyntheticCropPreview('Yayımlı Kırpım #044'),
          detections: [
            {
              id: 'det-044-1',
              label: 'D40 / Çukur',
              confidence: 0.94,
              x: 0.35,
              y: 0.4,
              width: 0.24,
              height: 0.24,
              isPrimary: true,
            },
          ],
          analysisNote: 'Onaylı kırpım yayında; ISS-108 kaydına bağlı.',
          exifStripped: true,
        },
      ],
      location: {
        gpsLatitude: 41.00858,
        gpsLongitude: 28.97849,
        accuracyMeters: 4.8,
        measuredAt: '2026-12-20T14:19:50Z',
        pinLatitude: 41.00858,
        pinLongitude: 28.97849,
        addressLabel: 'Fatih · Divanyolu Cad. durak önü',
        source: 'gps',
      },
      candidates: [
        {
          roadIssueId: 'iss-108',
          code: 'ISS-108',
          title: 'Divanyolu kavşağı sağ şerit çukuru',
          distanceMeters: 2.1,
          visualScore: 0.91,
          confirmingUsers: 4,
          latitude: 41.00858,
          longitude: 28.97849,
          caseStatus: 'Investigating',
        },
      ],
      auditLog: [
        {
          id: 'aud-044-1',
          timestamp: '2026-12-21T11:05:00Z',
          actorEmail: 'admin@sawflaw.local',
          action: 'Onaylandı ve ISS-108 kaydına bağlandı',
          beforeSummary: 'Review / CandidateFound',
          afterSummary: 'Published / LinkedExisting',
          reason: 'Yüz/plaka yok; aynı çukura ait gözlem doğrulandı.',
          isMock: true,
        },
      ],
    },
    {
      id: 'sub-045',
      code: 'SUB-2026-045',
      ownerLabel: 'kullanici-067',
      createdAt: '2026-12-22T11:10:00Z',
      updatedAt: '2026-12-22T11:11:12Z',
      description: 'Kaldırım kenarı gölgeli alan; model çukur tespit edemedi.',
      reviewReason: 'Tespit yok (AC-09: otomatik ret yok, yönetici incelemesi)',
      processingStatus: 'Succeeded',
      publicationStatus: 'Review',
      matchStatus: 'NotChecked',
      caseStatus: 'New',
      activeMediaVersion: 1,
      rephotoRequested: false,
      linkedRoadIssueId: null,
      linkedRoadIssueCode: null,
      mediaVersions: [
        {
          version: 1,
          mediaAssetId: 'med-045-v1',
          uploadedAt: '2026-12-22T11:10:00Z',
          captureSource: 'gallery',
          imageWidth: 640,
          imageHeight: 400,
          imageDataUrl: createSyntheticRoadScene({
            label: 'Sentetik Sahne #045 · Tespit Yok',
            roadTone: '#7C8A99',
            potholes: [],
          }),
          cropDataUrl: createSyntheticCropPreview('Kırpım üretilmedi', false),
          detections: [],
          analysisNote: 'Model geçerli D40 tespiti döndürmedi. Otomatik kesin ret uygulanmaz.',
          exifStripped: true,
        },
      ],
      location: {
        gpsLatitude: 41.06041,
        gpsLongitude: 28.98712,
        accuracyMeters: 28.0,
        measuredAt: '2026-12-22T11:09:30Z',
        pinLatitude: 41.06095,
        pinLongitude: 28.98774,
        addressLabel: 'Şişli · Halaskargazi Cad. (elle pin)',
        source: 'gallery_pin',
      },
      candidates: [],
      auditLog: [
        {
          id: 'aud-045-1',
          timestamp: '2026-12-22T11:11:12Z',
          actorEmail: 'system@sawflaw.local',
          action: 'Tespit yok · İncelemeye alındı',
          beforeSummary: 'Processing / Pending',
          afterSummary: 'Succeeded / Review (NotChecked)',
          reason: 'AC-09 gereği tespit yok durumu otomatik reddedilmedi.',
          isMock: true,
        },
      ],
    },
  ];
}

function matchesFilter(item: ReviewSubmission, filter: ReviewFilterKey): boolean {
  switch (filter) {
    case 'all':
      return true;
    case 'review':
      return item.publicationStatus === 'Review';
    case 'awaiting_or_manual':
      return item.matchStatus === 'AwaitingUser' || item.matchStatus === 'ManualReview';
    case 'rephoto':
      return item.rephotoRequested;
    case 'published':
      return item.publicationStatus === 'Published' && item.caseStatus !== 'Resolved';
    case 'rejected':
      return item.publicationStatus === 'Rejected';
    case 'resolved':
      return item.caseStatus === 'Resolved';
  }
}

export function createMockAdminApiClient(
  initialSubmissions: ReviewSubmission[] = buildInitialMockSubmissions(),
): AdminApiClient {
  let submissions = structuredClone(initialSubmissions);

  return {
    isMock: true,
    mockEndpoints: MISSING_ADMIN_ENDPOINTS,

    async listReviewSubmissions(filter: ReviewFilterKey = 'all', query = '') {
      const normalizedQuery = query.trim().toLowerCase();
      return submissions
        .filter((item) => matchesFilter(item, filter))
        .filter((item) => {
          if (!normalizedQuery) return true;
          return (
            item.code.toLowerCase().includes(normalizedQuery) ||
            item.description.toLowerCase().includes(normalizedQuery) ||
            item.location.addressLabel.toLowerCase().includes(normalizedQuery) ||
            item.ownerLabel.toLowerCase().includes(normalizedQuery) ||
            (item.linkedRoadIssueCode?.toLowerCase().includes(normalizedQuery) ?? false)
          );
        })
        .map((item) => structuredClone(item));
    },

    async getSubmissionDetail(id: string) {
      const found = submissions.find((item) => item.id === id);
      return found ? structuredClone(found) : null;
    },

    async submitDecision(
      submissionId: string,
      payload: AdminDecisionPayload,
      actorEmail: string,
    ) {
      const trimmedReason = payload.reason.trim();
      if (!trimmedReason) {
        throw new Error('Karar gerekçesi zorunludur.');
      }

      const index = submissions.findIndex((item) => item.id === submissionId);
      if (index === -1) {
        throw new Error('Başvuru bulunamadı.');
      }

      const current = structuredClone(submissions[index]);
      const now = new Date().toISOString();
      const beforeSummary = `${current.publicationStatus} / ${current.matchStatus} / ${current.caseStatus}`;
      let actionLabel = '';

      switch (payload.type) {
        case 'approve': {
          const activeMedia = current.mediaVersions.find(
            (media) => media.version === current.activeMediaVersion,
          );
          if (!activeMedia?.detections.length) {
            throw new Error('Onay verilemez: etkin medya sürümünde tespit bulunamadı.');
          }
          if (!activeMedia.cropDataUrl.trim()) {
            throw new Error('Onay verilemez: etkin medya sürümünde esas kırpım bulunamadı.');
          }
          if (!payload.privacyVerified) {
            throw new Error(
              'Onay öncesi kırpımda yüz ve plaka bulunmadığı doğrulanmalıdır (ADR-009).',
            );
          }
          current.publicationStatus = 'Published';
          current.rephotoRequested = false;
          if (!current.linkedRoadIssueId) {
            current.linkedRoadIssueId = `iss-new-${current.code.slice(-3)}`;
            current.linkedRoadIssueCode = `ISS-${current.code.slice(-3)}`;
          }
          if (current.caseStatus === 'New') {
            current.caseStatus = 'Investigating';
          }
          actionLabel = 'Onaylandı ve yayımlandı (yüz/plaka kontrol edildi)';
          break;
        }

        case 'reject':
          current.publicationStatus = 'Rejected';
          current.rephotoRequested = false;
          actionLabel = 'Reddedildi';
          break;

        case 'request_rephoto':
          current.publicationStatus = 'Review';
          current.rephotoRequested = true;
          actionLabel = 'Yeniden fotoğraf istendi (eski medya korunur)';
          break;

        case 'link_issue': {
          const targetId = payload.targetRoadIssueId.trim();
          if (!targetId) {
            throw new Error('Bağlanacak hedef RoadIssue kimliği seçilmelidir.');
          }
          const matchedCandidate = current.candidates.find(
            (c) => c.roadIssueId === targetId || c.code === targetId,
          );
          current.linkedRoadIssueId = matchedCandidate?.roadIssueId ?? targetId;
          current.linkedRoadIssueCode = matchedCandidate?.code ?? targetId.toUpperCase();
          current.matchStatus = 'LinkedExisting';
          actionLabel = `Mevcut kayda bağlandı (${current.linkedRoadIssueCode})`;
          break;
        }

        case 'unlink_issue':
          actionLabel = current.linkedRoadIssueCode
            ? `Kayıttan ayrıldı (${current.linkedRoadIssueCode})`
            : 'Bağlantı ayrıldı';
          current.linkedRoadIssueId = null;
          current.linkedRoadIssueCode = null;
          current.matchStatus = 'ConfirmedDifferent';
          break;

        case 'adjust_location': {
          if (
            !Number.isFinite(payload.latitude) ||
            payload.latitude < -90 ||
            payload.latitude > 90 ||
            !Number.isFinite(payload.longitude) ||
            payload.longitude < -180 ||
            payload.longitude > 180
          ) {
            throw new Error('Enlem (-90..90) ve boylam (-180..180) geçerli sayı olmalıdır.');
          }
          current.location.pinLatitude = payload.latitude;
          current.location.pinLongitude = payload.longitude;
          current.location.source = 'pin';
          actionLabel = `Konum düzeltildi (${payload.latitude.toFixed(5)}, ${payload.longitude.toFixed(5)})`;
          break;
        }

        case 'resolve_issue':
          current.caseStatus = 'Resolved';
          actionLabel = 'Çözüldü olarak işaretlendi';
          break;
      }

      const afterSummary = `${current.publicationStatus} / ${current.matchStatus} / ${current.caseStatus}`;
      current.updatedAt = now;
      current.auditLog = [
        {
          id: `aud-${Date.now()}`,
          timestamp: now,
          actorEmail,
          action: actionLabel,
          beforeSummary,
          afterSummary,
          reason: trimmedReason,
          isMock: true,
        },
        ...current.auditLog,
      ];

      submissions = submissions.map((item, i) => (i === index ? current : item));
      return structuredClone(current);
    },
  };
}
