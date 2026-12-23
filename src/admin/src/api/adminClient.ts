import type {
  AdminDecisionPayload,
  ApproveResponse,
  CaseStatus,
  DecisionExecutionResult,
  ResolveIssueResponse,
  ReviewDecisionResponse,
  ReviewFilterKey,
  ReviewListItem,
  ReviewListPage,
  ReviewListQuery,
  ReviewSubmissionDetail,
} from '../types/admin';
import { createSyntheticCropPreview, createSyntheticRoadScene } from '../utils/syntheticImages';
import { buildApiUrl, getApiBaseUrl } from './config';
import { AdminApiError, createNetworkError, isAbortError, parseApiErrorResponse } from './errors';

export interface AdminApiClient {
  readonly isMock: boolean;
  listReviewSubmissions(query: ReviewListQuery, signal?: AbortSignal): Promise<ReviewListPage>;
  getSubmissionDetail(id: string, signal?: AbortSignal): Promise<ReviewSubmissionDetail>;
  fetchMediaUrl(url: string, signal?: AbortSignal): Promise<string>;
  approveSubmission(
    submissionId: string,
    body: { reason: string; mediaVersion: number },
    idempotencyKey: string,
  ): Promise<ApproveResponse>;
  rejectSubmission(
    submissionId: string,
    reason: string,
    idempotencyKey: string,
  ): Promise<ReviewDecisionResponse>;
  requestRephoto(
    submissionId: string,
    reason: string,
    idempotencyKey: string,
  ): Promise<ReviewDecisionResponse>;
  linkSubmission(
    submissionId: string,
    body: { reason: string; targetRoadIssueId: string; candidateListVersion: number },
    idempotencyKey: string,
  ): Promise<ReviewDecisionResponse>;
  unlinkSubmission(
    submissionId: string,
    reason: string,
    idempotencyKey: string,
  ): Promise<ReviewDecisionResponse>;
  adjustSubmissionLocation(
    submissionId: string,
    body: { reason: string; latitude: number; longitude: number },
    idempotencyKey: string,
  ): Promise<ReviewDecisionResponse>;
  resolveRoadIssue(
    roadIssueId: string,
    reason: string,
    idempotencyKey: string,
  ): Promise<ResolveIssueResponse>;
  submitDecision(
    submissionId: string,
    payload: AdminDecisionPayload,
    options: { idempotencyKey: string; actorEmail?: string },
  ): Promise<DecisionExecutionResult>;
}

export interface HttpAdminApiClientOptions {
  accessToken: string;
  apiBaseUrl?: string;
  fetchImpl?: typeof fetch;
}

export function generateIdempotencyKey(): string {
  if (typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function') {
    return crypto.randomUUID();
  }
  return `adm-${Date.now()}-${Math.random().toString(36).slice(2, 12)}`;
}

export function createHttpAdminApiClient(options: HttpAdminApiClientOptions): AdminApiClient {
  const token = options.accessToken.trim();
  const apiBaseUrl = options.apiBaseUrl ?? getApiBaseUrl();
  const fetchImpl = options.fetchImpl ?? fetch;

  function ensureToken(): string {
    if (!token) {
      throw new AdminApiError(
        'Oturumunuzun süresi doldu veya kimlik doğrulaması geçersiz. Lütfen yeniden yönetici girişi yapın.',
        { status: 401, kind: 'unauthorized', errorCode: 'missing_token' },
      );
    }
    return token;
  }

  async function requestJson<T>(
    path: string,
    init: {
      method: 'GET' | 'POST' | 'PATCH';
      body?: unknown;
      idempotencyKey?: string;
      signal?: AbortSignal;
    },
  ): Promise<T> {
    const headers: Record<string, string> = {
      Authorization: `Bearer ${ensureToken()}`,
      Accept: 'application/json',
    };

    if (init.idempotencyKey) {
      headers['Idempotency-Key'] = init.idempotencyKey;
    }

    let serializedBody: string | undefined;
    if (init.body !== undefined) {
      headers['Content-Type'] = 'application/json';
      serializedBody = JSON.stringify(init.body);
    }

    let response: Response;
    try {
      response = await fetchImpl(buildApiUrl(path, apiBaseUrl), {
        method: init.method,
        headers,
        body: serializedBody,
        signal: init.signal,
      });
    } catch (error) {
      if (isAbortError(error)) {
        throw error;
      }
      throw createNetworkError();
    }

    if (!response.ok) {
      throw await parseApiErrorResponse(response);
    }

    try {
      return (await response.json()) as T;
    } catch {
      throw new AdminApiError('Sunucudan geçerli JSON yanıtı alınamadı.', {
        status: response.status,
        kind: 'server',
        errorCode: 'invalid_json_response',
      });
    }
  }

  const client: AdminApiClient = {
    isMock: false,

    async listReviewSubmissions(query: ReviewListQuery, signal?: AbortSignal) {
      const params = new URLSearchParams({
        filter: query.filter,
        page: String(query.page),
        pageSize: String(query.pageSize),
      });
      const trimmedSearch = query.search.trim();
      if (trimmedSearch) {
        params.set('search', trimmedSearch);
      }

      return requestJson<ReviewListPage>(`/api/admin/review?${params.toString()}`, {
        method: 'GET',
        signal,
      });
    },

    async getSubmissionDetail(id: string, signal?: AbortSignal) {
      return requestJson<ReviewSubmissionDetail>(
        `/api/admin/submissions/${encodeURIComponent(id)}`,
        {
          method: 'GET',
          signal,
        },
      );
    },

    async fetchMediaUrl(url: string, signal?: AbortSignal) {
      let response: Response;
      try {
        response = await fetchImpl(buildApiUrl(url, apiBaseUrl), {
          method: 'GET',
          headers: {
            Authorization: `Bearer ${ensureToken()}`,
          },
          signal,
        });
      } catch (error) {
        if (isAbortError(error)) {
          throw error;
        }
        throw createNetworkError('görsel');
      }

      if (!response.ok) {
        throw await parseApiErrorResponse(response);
      }

      const blob = await response.blob();
      return URL.createObjectURL(blob);
    },

    async approveSubmission(
      submissionId: string,
      body: { reason: string; mediaVersion: number },
      idempotencyKey: string,
    ) {
      return requestJson<ApproveResponse>(
        `/api/admin/submissions/${encodeURIComponent(submissionId)}/approve`,
        {
          method: 'POST',
          idempotencyKey,
          body: { reason: body.reason, mediaVersion: body.mediaVersion },
        },
      );
    },

    async rejectSubmission(submissionId: string, reason: string, idempotencyKey: string) {
      return requestJson<ReviewDecisionResponse>(
        `/api/admin/submissions/${encodeURIComponent(submissionId)}/decision`,
        {
          method: 'PATCH',
          idempotencyKey,
          body: { type: 'reject', reason },
        },
      );
    },

    async requestRephoto(submissionId: string, reason: string, idempotencyKey: string) {
      return requestJson<ReviewDecisionResponse>(
        `/api/admin/submissions/${encodeURIComponent(submissionId)}/decision`,
        {
          method: 'PATCH',
          idempotencyKey,
          body: { type: 'request_rephoto', reason },
        },
      );
    },

    async linkSubmission(
      submissionId: string,
      body: { reason: string; targetRoadIssueId: string; candidateListVersion: number },
      idempotencyKey: string,
    ) {
      return requestJson<ReviewDecisionResponse>(
        `/api/admin/submissions/${encodeURIComponent(submissionId)}/decision`,
        {
          method: 'PATCH',
          idempotencyKey,
          body: {
            type: 'link_issue',
            reason: body.reason,
            targetRoadIssueId: body.targetRoadIssueId,
            candidateListVersion: body.candidateListVersion,
          },
        },
      );
    },

    async unlinkSubmission(submissionId: string, reason: string, idempotencyKey: string) {
      return requestJson<ReviewDecisionResponse>(
        `/api/admin/submissions/${encodeURIComponent(submissionId)}/decision`,
        {
          method: 'PATCH',
          idempotencyKey,
          body: { type: 'unlink_issue', reason },
        },
      );
    },

    async adjustSubmissionLocation(
      submissionId: string,
      body: { reason: string; latitude: number; longitude: number },
      idempotencyKey: string,
    ) {
      return requestJson<ReviewDecisionResponse>(
        `/api/admin/submissions/${encodeURIComponent(submissionId)}/decision`,
        {
          method: 'PATCH',
          idempotencyKey,
          body: {
            type: 'adjust_location',
            reason: body.reason,
            latitude: body.latitude,
            longitude: body.longitude,
          },
        },
      );
    },

    async resolveRoadIssue(roadIssueId: string, reason: string, idempotencyKey: string) {
      return requestJson<ResolveIssueResponse>(
        `/api/admin/road-issues/${encodeURIComponent(roadIssueId)}`,
        {
          method: 'PATCH',
          idempotencyKey,
          body: { reason },
        },
      );
    },

    async submitDecision(submissionId, payload, opts): Promise<DecisionExecutionResult> {
      const key = opts.idempotencyKey;
      switch (payload.type) {
        case 'approve': {
          const result = await client.approveSubmission(
            submissionId,
            { reason: payload.reason, mediaVersion: payload.mediaVersion },
            key,
          );
          return {
            action: 'approve',
            roadIssueId: result.roadIssueId,
            reportId: result.reportId,
            replayed: result.replayed,
          };
        }
        case 'reject':
          await client.rejectSubmission(submissionId, payload.reason, key);
          return { action: 'reject' };
        case 'request_rephoto':
          await client.requestRephoto(submissionId, payload.reason, key);
          return { action: 'request_rephoto' };
        case 'link_issue':
          await client.linkSubmission(
            submissionId,
            {
              reason: payload.reason,
              targetRoadIssueId: payload.targetRoadIssueId,
              candidateListVersion: payload.candidateListVersion,
            },
            key,
          );
          return { action: 'link_issue' };
        case 'unlink_issue':
          await client.unlinkSubmission(submissionId, payload.reason, key);
          return { action: 'unlink_issue' };
        case 'adjust_location':
          await client.adjustSubmissionLocation(
            submissionId,
            {
              reason: payload.reason,
              latitude: payload.latitude,
              longitude: payload.longitude,
            },
            key,
          );
          return { action: 'adjust_location' };
        case 'resolve_issue': {
          const result = await client.resolveRoadIssue(payload.roadIssueId, payload.reason, key);
          return { action: 'resolve_issue', roadIssueId: result.roadIssueId };
        }
      }
    },
  };

  return client;
}

function buildInitialMockSubmissions(): ReviewSubmissionDetail[] {
  return [
    {
      id: '10000000-0000-0000-0000-000000000041',
      ownerUserId: '20000000-0000-0000-0000-000000000018',
      ownerEmail: 'kullanici-018@preview.local',
      createdAt: '2026-12-22T09:15:00Z',
      updatedAt: '2026-12-22T09:16:30Z',
      processingStatus: 'Succeeded',
      publicationStatus: 'Review',
      matchStatus: 'NoCandidate',
      caseStatus: 'New',
      activeMediaVersion: 1,
      rephotoRequested: false,
      linkedRoadIssueId: null,
      candidateListVersion: 0,
      mediaVersions: [
        {
          version: 1,
          mediaAssetId: '30000000-0000-0000-0000-000000000041',
          uploadedAt: '2026-12-22T09:15:00Z',
          width: 640,
          height: 400,
          imageUrl: createSyntheticRoadScene({
            label: 'Önizleme Sahnesi #041 · v1',
            roadTone: '#94A3B8',
            potholes: [
              { cx: 315, cy: 215, rx: 64, ry: 38 },
              { cx: 120, cy: 315, rx: 40, ry: 22 },
            ],
            includePrivacyHint: true,
          }),
          cropUrl: createSyntheticCropPreview('Esas Kırpım #041 (EXIF yok)'),
          analyses: [
            {
              id: '40000000-0000-0000-0000-000000000041',
              status: 'Succeeded',
              modelVersion: 'preview-mock-v1',
              detections: [
                {
                  id: 'det-041-1',
                  detectionIndex: 0,
                  confidence: 0.89,
                  x: 243,
                  y: 168,
                  width: 141,
                  height: 92,
                  isPrimary: true,
                },
                {
                  id: 'det-041-2',
                  detectionIndex: 1,
                  confidence: 0.93,
                  x: 70,
                  y: 284,
                  width: 96,
                  height: 56,
                  isPrimary: false,
                },
              ],
            },
          ],
        },
      ],
      location: {
        latitude: 41.04285,
        longitude: 29.00744,
        source: 'gps',
        accuracyMeters: 6.4,
        measuredAt: '2026-12-22T09:14:52Z',
      },
      candidates: [],
      auditLog: [
        {
          id: 'aud-041-1',
          timestamp: '2026-12-22T09:16:30Z',
          actorEmail: null,
          action: 'analysis_completed',
          reason: 'Yakın aktif aday yok; ADR-009 gereği yayın öncesi yönetici onayı bekleniyor.',
          before: { processingStatus: 'Processing', publicationStatus: 'Pending' },
          after: { processingStatus: 'Succeeded', publicationStatus: 'Review' },
        },
      ],
    },
    {
      id: '10000000-0000-0000-0000-000000000042',
      ownerUserId: '20000000-0000-0000-0000-000000000034',
      ownerEmail: 'kullanici-034@preview.local',
      createdAt: '2026-12-22T10:02:00Z',
      updatedAt: '2026-12-22T10:04:10Z',
      processingStatus: 'Succeeded',
      publicationStatus: 'Review',
      matchStatus: 'ManualReview',
      caseStatus: 'New',
      activeMediaVersion: 1,
      rephotoRequested: false,
      linkedRoadIssueId: null,
      candidateListVersion: 2,
      mediaVersions: [
        {
          version: 1,
          mediaAssetId: '30000000-0000-0000-0000-000000000042',
          uploadedAt: '2026-12-22T10:02:00Z',
          width: 640,
          height: 400,
          imageUrl: createSyntheticRoadScene({
            label: 'Önizleme Sahnesi #042 · v1',
            roadTone: '#A1ADB8',
            potholes: [{ cx: 330, cy: 205, rx: 56, ry: 34 }],
          }),
          cropUrl: createSyntheticCropPreview('Esas Kırpım #042 (EXIF yok)'),
          analyses: [
            {
              id: '40000000-0000-0000-0000-000000000042',
              status: 'Succeeded',
              modelVersion: 'preview-mock-v1',
              detections: [
                {
                  id: 'det-042-1',
                  detectionIndex: 0,
                  confidence: 0.84,
                  x: 269,
                  y: 164,
                  width: 128,
                  height: 80,
                  isPrimary: true,
                },
              ],
            },
          ],
        },
      ],
      location: {
        latitude: 41.00863,
        longitude: 28.97855,
        source: 'pin',
        accuracyMeters: 9.2,
        measuredAt: '2026-12-22T10:01:45Z',
      },
      candidates: [
        {
          roadIssueId: '50000000-0000-0000-0000-000000000108',
          version: 1,
          status: 'Investigating',
          latitude: 41.00858,
          longitude: 28.97849,
          distanceMeters: 7.5,
          visualScore: 0.78,
        },
        {
          roadIssueId: '50000000-0000-0000-0000-000000000114',
          version: 1,
          status: 'New',
          latitude: 41.00871,
          longitude: 28.97864,
          distanceMeters: 16.2,
          visualScore: 0.41,
        },
      ],
      auditLog: [
        {
          id: 'aud-042-1',
          timestamp: '2026-12-22T10:04:10Z',
          actorEmail: null,
          action: 'match_manual_review',
          reason: 'Yakın aktif adaylar mevcut; denetimli yönetici kararı bekleniyor.',
          before: { matchStatus: 'AwaitingUser' },
          after: { matchStatus: 'ManualReview', publicationStatus: 'Review' },
        },
      ],
    },
    {
      id: '10000000-0000-0000-0000-000000000043',
      ownerUserId: '20000000-0000-0000-0000-000000000011',
      ownerEmail: 'kullanici-011@preview.local',
      createdAt: '2026-12-21T16:40:00Z',
      updatedAt: '2026-12-22T08:30:00Z',
      processingStatus: 'Succeeded',
      publicationStatus: 'Review',
      matchStatus: 'NoCandidate',
      caseStatus: 'New',
      activeMediaVersion: 2,
      rephotoRequested: false,
      linkedRoadIssueId: null,
      candidateListVersion: 0,
      mediaVersions: [
        {
          version: 1,
          mediaAssetId: '30000000-0000-0000-0000-000000000431',
          uploadedAt: '2026-12-21T16:40:00Z',
          width: 640,
          height: 400,
          imageUrl: createSyntheticRoadScene({
            label: 'Önizleme Sahnesi #043 · v1 (Bulanık)',
            roadTone: '#64748B',
            potholes: [{ cx: 310, cy: 210, rx: 45, ry: 25 }],
            blurry: true,
          }),
          cropUrl: createSyntheticCropPreview('v1 Kırpım (Düşük kalite)', true),
          analyses: [
            {
              id: '40000000-0000-0000-0000-000000000431',
              status: 'Succeeded',
              modelVersion: 'preview-mock-v1',
              detections: [
                {
                  id: 'det-043-v1',
                  detectionIndex: 0,
                  confidence: 0.34,
                  x: 262,
                  y: 184,
                  width: 102,
                  height: 56,
                  isPrimary: true,
                },
              ],
            },
          ],
        },
        {
          version: 2,
          mediaAssetId: '30000000-0000-0000-0000-000000000432',
          uploadedAt: '2026-12-22T08:28:00Z',
          width: 640,
          height: 400,
          imageUrl: createSyntheticRoadScene({
            label: 'Önizleme Sahnesi #043 · v2 (Güncel)',
            roadTone: '#94A3B8',
            potholes: [{ cx: 320, cy: 200, rx: 60, ry: 36 }],
          }),
          cropUrl: createSyntheticCropPreview('v2 Esas Kırpım (EXIF yok)'),
          analyses: [
            {
              id: '40000000-0000-0000-0000-000000000432',
              status: 'Succeeded',
              modelVersion: 'preview-mock-v1',
              detections: [
                {
                  id: 'det-043-v2',
                  detectionIndex: 0,
                  confidence: 0.91,
                  x: 256,
                  y: 160,
                  width: 134,
                  height: 80,
                  isPrimary: true,
                },
              ],
            },
          ],
        },
      ],
      location: {
        latitude: 40.99012,
        longitude: 29.02891,
        source: 'gps',
        accuracyMeters: 5.1,
        measuredAt: '2026-12-22T08:27:49Z',
      },
      candidates: [],
      auditLog: [
        {
          id: 'aud-043-2',
          timestamp: '2026-12-22T08:30:00Z',
          actorEmail: null,
          action: 'media_version_analyzed',
          reason: 'Aynı Submission altında v2 analiz edildi; v1 arşivde korundu.',
          before: { activeMediaVersion: 1 },
          after: { activeMediaVersion: 2, publicationStatus: 'Review' },
        },
        {
          id: 'aud-043-1',
          timestamp: '2026-12-21T17:10:00Z',
          actorEmail: 'admin@sawflaw.local',
          action: 'request_rephoto',
          reason: 'Gece çekimi bulanık, çukur sınırları seçilemiyor.',
          before: { rephotoRequested: false },
          after: { rephotoRequested: true },
        },
      ],
    },
    {
      id: '10000000-0000-0000-0000-000000000044',
      ownerUserId: '20000000-0000-0000-0000-000000000052',
      ownerEmail: 'kullanici-052@preview.local',
      createdAt: '2026-12-20T14:20:00Z',
      updatedAt: '2026-12-21T11:05:00Z',
      processingStatus: 'Succeeded',
      publicationStatus: 'Published',
      matchStatus: 'LinkedExisting',
      caseStatus: 'Investigating',
      activeMediaVersion: 1,
      rephotoRequested: false,
      linkedRoadIssueId: '50000000-0000-0000-0000-000000000108',
      candidateListVersion: 1,
      mediaVersions: [
        {
          version: 1,
          mediaAssetId: '30000000-0000-0000-0000-000000000044',
          uploadedAt: '2026-12-20T14:20:00Z',
          width: 640,
          height: 400,
          imageUrl: createSyntheticRoadScene({
            label: 'Önizleme Sahnesi #044 · v1',
            roadTone: '#94A3B8',
            potholes: [{ cx: 300, cy: 205, rx: 70, ry: 42 }],
          }),
          cropUrl: createSyntheticCropPreview('Yayımlı Kırpım #044'),
          analyses: [
            {
              id: '40000000-0000-0000-0000-000000000044',
              status: 'Succeeded',
              modelVersion: 'preview-mock-v1',
              detections: [
                {
                  id: 'det-044-1',
                  detectionIndex: 0,
                  confidence: 0.94,
                  x: 224,
                  y: 160,
                  width: 154,
                  height: 96,
                  isPrimary: true,
                },
              ],
            },
          ],
        },
      ],
      location: {
        latitude: 41.00858,
        longitude: 28.97849,
        source: 'gps',
        accuracyMeters: 4.8,
        measuredAt: '2026-12-20T14:19:50Z',
      },
      candidates: [
        {
          roadIssueId: '50000000-0000-0000-0000-000000000108',
          version: 1,
          status: 'Investigating',
          latitude: 41.00858,
          longitude: 28.97849,
          distanceMeters: 2.1,
          visualScore: 0.91,
        },
      ],
      auditLog: [
        {
          id: 'aud-044-1',
          timestamp: '2026-12-21T11:05:00Z',
          actorEmail: 'admin@sawflaw.local',
          action: 'approve-linked-crop',
          reason: 'Yüz/plaka yok; aynı çukura ait gözlem doğrulandı.',
          before: { publicationStatus: 'Review' },
          after: { publicationStatus: 'Published' },
        },
      ],
    },
    {
      id: '10000000-0000-0000-0000-000000000045',
      ownerUserId: '20000000-0000-0000-0000-000000000067',
      ownerEmail: 'kullanici-067@preview.local',
      createdAt: '2026-12-22T11:10:00Z',
      updatedAt: '2026-12-22T11:11:12Z',
      processingStatus: 'Succeeded',
      publicationStatus: 'Review',
      matchStatus: 'NotChecked',
      caseStatus: 'New',
      activeMediaVersion: 1,
      rephotoRequested: false,
      linkedRoadIssueId: null,
      candidateListVersion: 0,
      mediaVersions: [
        {
          version: 1,
          mediaAssetId: '30000000-0000-0000-0000-000000000045',
          uploadedAt: '2026-12-22T11:10:00Z',
          width: 640,
          height: 400,
          imageUrl: createSyntheticRoadScene({
            label: 'Önizleme Sahnesi #045 · Tespit Yok',
            roadTone: '#7C8A99',
            potholes: [],
          }),
          cropUrl: null,
          analyses: [
            {
              id: '40000000-0000-0000-0000-000000000045',
              status: 'Succeeded',
              modelVersion: 'preview-mock-v1',
              detections: [],
            },
          ],
        },
      ],
      location: {
        latitude: 41.06095,
        longitude: 28.98774,
        source: 'pin',
        accuracyMeters: 28.0,
        measuredAt: '2026-12-22T11:09:30Z',
      },
      candidates: [],
      auditLog: [
        {
          id: 'aud-045-1',
          timestamp: '2026-12-22T11:11:12Z',
          actorEmail: null,
          action: 'no_detection_review',
          reason: 'AC-09 gereği tespit yok durumu otomatik reddedilmedi.',
          before: { processingStatus: 'Processing' },
          after: { processingStatus: 'Succeeded', publicationStatus: 'Review' },
        },
      ],
    },
  ];
}

function matchesFilter(item: ReviewSubmissionDetail, filter: ReviewFilterKey): boolean {
  const caseStatus = item.caseStatus ?? 'New';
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
      return item.publicationStatus === 'Published' && (caseStatus === 'New' || caseStatus === 'Investigating');
    case 'rejected':
      return item.publicationStatus === 'Rejected';
    case 'resolved':
      return caseStatus === 'Resolved';
  }
}

function toListItem(item: ReviewSubmissionDetail): ReviewListItem {
  return {
    id: item.id,
    processingStatus: item.processingStatus,
    publicationStatus: item.publicationStatus,
    matchStatus: item.matchStatus,
    activeMediaVersion: item.activeMediaVersion,
    rephotoRequested: item.rephotoRequested,
    linkedRoadIssueId: item.linkedRoadIssueId,
    createdAt: item.createdAt,
    updatedAt: item.updatedAt,
    latitude: item.location.latitude,
    longitude: item.location.longitude,
    caseStatus: item.caseStatus ?? 'New',
    ownerEmail: item.ownerEmail,
  };
}

/**
 * Local preview / unit-test mock client.
 * Never used for authenticated real API sessions.
 */
export function createMockAdminApiClient(
  initialSubmissions: ReviewSubmissionDetail[] = buildInitialMockSubmissions(),
): AdminApiClient {
  let submissions = structuredClone(initialSubmissions);

  function findIndexOrThrow(id: string): number {
    const idx = submissions.findIndex((item) => item.id === id);
    if (idx === -1) {
      throw new AdminApiError('İstenen başvuru bulunamadı.', {
        status: 404,
        kind: 'not_found',
        errorCode: 'not_found',
      });
    }
    return idx;
  }

  function requireReason(reason: string): string {
    const trimmed = reason.trim();
    if (!trimmed) {
      throw new AdminApiError('Karar gerekçesi zorunludur.', {
        status: 400,
        kind: 'bad_request',
        errorCode: 'reason_required',
      });
    }
    return trimmed;
  }

  const client: AdminApiClient = {
    isMock: true,

    async listReviewSubmissions(query: ReviewListQuery) {
      const normalizedSearch = query.search.trim().toLowerCase();
      const filtered = submissions
        .filter((item) => matchesFilter(item, query.filter))
        .filter((item) => {
          if (!normalizedSearch) return true;
          return (
            item.id.toLowerCase().includes(normalizedSearch) ||
            item.ownerEmail.toLowerCase().includes(normalizedSearch)
          );
        })
        .sort((a, b) => b.createdAt.localeCompare(a.createdAt));

      const start = (query.page - 1) * query.pageSize;
      const items = filtered.slice(start, start + query.pageSize).map(toListItem);

      return {
        total: filtered.length,
        page: query.page,
        pageSize: query.pageSize,
        items,
      };
    },

    async getSubmissionDetail(id: string) {
      const idx = findIndexOrThrow(id);
      return structuredClone(submissions[idx]);
    },

    async fetchMediaUrl(url: string) {
      return url;
    },

    async approveSubmission(submissionId, { reason }) {
      const trimmedReason = requireReason(reason);
      const idx = findIndexOrThrow(submissionId);
      const current = structuredClone(submissions[idx]);
      const activeMedia = current.mediaVersions.find(
        (m) => m.version === current.activeMediaVersion,
      );
      const latestRun =
        [...(activeMedia?.analyses ?? [])]
          .reverse()
          .find((a) => a.status === 'Succeeded') ?? activeMedia?.analyses.at(-1);
      const hasPrimary = latestRun?.detections.some((d) => d.isPrimary) ?? false;

      if (!hasPrimary) {
        throw new AdminApiError(
          'Onay verilemez: etkin medya sürümünde esas çukur tespiti bulunmuyor.',
          { status: 422, kind: 'unprocessable', errorCode: 'missing_primary_detection' },
        );
      }
      if (!activeMedia?.cropUrl) {
        throw new AdminApiError(
          'Onay verilemez: etkin medya sürümünde onaylanabilir kırpım görseli bulunmuyor.',
          { status: 422, kind: 'unprocessable', errorCode: 'missing_crop_asset' },
        );
      }

      const now = new Date().toISOString();
      const before = {
        publicationStatus: current.publicationStatus,
        matchStatus: current.matchStatus,
      };
      current.publicationStatus = 'Published';
      current.rephotoRequested = false;
      if (!current.linkedRoadIssueId) {
        current.linkedRoadIssueId = `50000000-0000-0000-0000-${current.id.slice(-12)}`;
      }
      if (!current.caseStatus || current.caseStatus === 'New') {
        current.caseStatus = 'Investigating';
      }
      current.updatedAt = now;
      current.auditLog.unshift({
        id: `aud-${Date.now()}`,
        timestamp: now,
        actorEmail: 'admin@sawflaw.local',
        action: 'approve-new-issue',
        reason: trimmedReason,
        before,
        after: { publicationStatus: current.publicationStatus, roadIssueId: current.linkedRoadIssueId },
      });
      submissions[idx] = current;

      return {
        submissionId: current.id,
        roadIssueId: current.linkedRoadIssueId,
        reportId: `60000000-0000-0000-0000-${current.id.slice(-12)}`,
        cropAssetId: activeMedia.mediaAssetId,
        cropUrl: activeMedia.cropUrl,
        publicationStatus: current.publicationStatus,
        matchStatus: current.matchStatus,
        replayed: false,
      };
    },

    async rejectSubmission(submissionId, reason) {
      const trimmedReason = requireReason(reason);
      const idx = findIndexOrThrow(submissionId);
      const current = structuredClone(submissions[idx]);
      const now = new Date().toISOString();
      const before = {
        publicationStatus: current.publicationStatus,
        linkedRoadIssueId: current.linkedRoadIssueId,
      };
      current.publicationStatus = 'Rejected';
      current.rephotoRequested = false;
      current.linkedRoadIssueId = null;
      current.matchStatus = 'NotChecked';
      current.updatedAt = now;
      current.auditLog.unshift({
        id: `aud-${Date.now()}`,
        timestamp: now,
        actorEmail: 'admin@sawflaw.local',
        action: 'reject',
        reason: trimmedReason,
        before,
        after: { publicationStatus: 'Rejected' },
      });
      submissions[idx] = current;
      return { submissionId: current.id, action: 'reject' };
    },

    async requestRephoto(submissionId, reason) {
      const trimmedReason = requireReason(reason);
      const idx = findIndexOrThrow(submissionId);
      const current = structuredClone(submissions[idx]);
      const now = new Date().toISOString();
      const before = { rephotoRequested: current.rephotoRequested };
      current.publicationStatus = 'Review';
      current.rephotoRequested = true;
      current.linkedRoadIssueId = null;
      current.matchStatus = 'NotChecked';
      current.updatedAt = now;
      current.auditLog.unshift({
        id: `aud-${Date.now()}`,
        timestamp: now,
        actorEmail: 'admin@sawflaw.local',
        action: 'request_rephoto',
        reason: trimmedReason,
        before,
        after: { rephotoRequested: true },
      });
      submissions[idx] = current;
      return { submissionId: current.id, action: 'request_rephoto' };
    },

    async linkSubmission(submissionId, body) {
      const trimmedReason = requireReason(body.reason);
      const idx = findIndexOrThrow(submissionId);
      const current = structuredClone(submissions[idx]);
      if (body.candidateListVersion !== current.candidateListVersion || current.candidateListVersion <= 0) {
        throw new AdminApiError(
          'Ekrandaki aday listesi güncel değil; bağlama yapılmadı. Güncel başvuru detayı yeniden yüklendi.',
          { status: 409, kind: 'conflict', errorCode: 'stale_candidates' },
        );
      }
      const now = new Date().toISOString();
      const before = {
        linkedRoadIssueId: current.linkedRoadIssueId,
        matchStatus: current.matchStatus,
      };
      current.linkedRoadIssueId = body.targetRoadIssueId;
      current.matchStatus = 'LinkedExisting';
      current.publicationStatus = 'Review';
      current.rephotoRequested = false;
      current.updatedAt = now;
      current.auditLog.unshift({
        id: `aud-${Date.now()}`,
        timestamp: now,
        actorEmail: 'admin@sawflaw.local',
        action: 'link_issue',
        reason: trimmedReason,
        before,
        after: { linkedRoadIssueId: body.targetRoadIssueId, matchStatus: 'LinkedExisting' },
      });
      submissions[idx] = current;
      return { submissionId: current.id, action: 'link_issue' };
    },

    async unlinkSubmission(submissionId, reason) {
      const trimmedReason = requireReason(reason);
      const idx = findIndexOrThrow(submissionId);
      const current = structuredClone(submissions[idx]);
      const now = new Date().toISOString();
      const before = {
        linkedRoadIssueId: current.linkedRoadIssueId,
        matchStatus: current.matchStatus,
      };
      current.linkedRoadIssueId = null;
      current.matchStatus = 'ConfirmedDifferent';
      current.publicationStatus = 'Review';
      current.updatedAt = now;
      current.auditLog.unshift({
        id: `aud-${Date.now()}`,
        timestamp: now,
        actorEmail: 'admin@sawflaw.local',
        action: 'unlink_issue',
        reason: trimmedReason,
        before,
        after: { linkedRoadIssueId: null, matchStatus: 'ConfirmedDifferent' },
      });
      submissions[idx] = current;
      return { submissionId: current.id, action: 'unlink_issue' };
    },

    async adjustSubmissionLocation(submissionId, body) {
      const trimmedReason = requireReason(body.reason);
      const idx = findIndexOrThrow(submissionId);
      const current = structuredClone(submissions[idx]);
      const now = new Date().toISOString();
      const before = {
        latitude: current.location.latitude,
        longitude: current.location.longitude,
      };
      current.location.latitude = body.latitude;
      current.location.longitude = body.longitude;
      current.location.source = 'pin';
      current.updatedAt = now;
      current.auditLog.unshift({
        id: `aud-${Date.now()}`,
        timestamp: now,
        actorEmail: 'admin@sawflaw.local',
        action: 'adjust_location',
        reason: trimmedReason,
        before,
        after: { latitude: body.latitude, longitude: body.longitude },
      });
      submissions[idx] = current;
      return { submissionId: current.id, action: 'adjust_location' };
    },

    async resolveRoadIssue(roadIssueId, reason) {
      const trimmedReason = requireReason(reason);
      const now = new Date().toISOString();
      let matched = false;
      submissions = submissions.map((item) => {
        if (item.linkedRoadIssueId !== roadIssueId) return item;
        matched = true;
        const copy = structuredClone(item);
        const before = { caseStatus: copy.caseStatus ?? 'New' };
        copy.caseStatus = 'Resolved';
        copy.updatedAt = now;
        copy.auditLog.unshift({
          id: `aud-${Date.now()}`,
          timestamp: now,
          actorEmail: 'admin@sawflaw.local',
          action: 'resolve',
          reason: trimmedReason,
          before,
          after: { caseStatus: 'Resolved' as CaseStatus },
        });
        return copy;
      });
      if (!matched) {
        throw new AdminApiError('Bu çukur kaydı bulunamadı.', {
          status: 404,
          kind: 'not_found',
          errorCode: 'not_found',
        });
      }
      return { roadIssueId, status: 'Resolved' };
    },

    async submitDecision(submissionId, payload, opts): Promise<DecisionExecutionResult> {
      const key = opts.idempotencyKey;
      switch (payload.type) {
        case 'approve': {
          const result = await client.approveSubmission(
            submissionId,
            { reason: payload.reason, mediaVersion: payload.mediaVersion },
            key,
          );
          return {
            action: 'approve',
            roadIssueId: result.roadIssueId,
            reportId: result.reportId,
            replayed: result.replayed,
          };
        }
        case 'reject':
          await client.rejectSubmission(submissionId, payload.reason, key);
          return { action: 'reject' };
        case 'request_rephoto':
          await client.requestRephoto(submissionId, payload.reason, key);
          return { action: 'request_rephoto' };
        case 'link_issue':
          await client.linkSubmission(
            submissionId,
            {
              reason: payload.reason,
              targetRoadIssueId: payload.targetRoadIssueId,
              candidateListVersion: payload.candidateListVersion,
            },
            key,
          );
          return { action: 'link_issue' };
        case 'unlink_issue':
          await client.unlinkSubmission(submissionId, payload.reason, key);
          return { action: 'unlink_issue' };
        case 'adjust_location':
          await client.adjustSubmissionLocation(
            submissionId,
            {
              reason: payload.reason,
              latitude: payload.latitude,
              longitude: payload.longitude,
            },
            key,
          );
          return { action: 'adjust_location' };
        case 'resolve_issue': {
          const result = await client.resolveRoadIssue(payload.roadIssueId, payload.reason, key);
          return { action: 'resolve_issue', roadIssueId: result.roadIssueId };
        }
      }
    },
  };

  return client;
}
