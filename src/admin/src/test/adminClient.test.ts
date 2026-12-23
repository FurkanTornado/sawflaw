import { afterEach, describe, expect, it, vi } from 'vitest';
import { createHttpAdminApiClient } from '../api/adminClient';
import type { AdminApiError, AdminApiErrorKind } from '../api/errors';

const SUB_ID = '11111111-1111-1111-1111-111111111111';
const ISSUE_ID = '22222222-2222-2222-2222-222222222222';
const TOKEN = 'jwt-secret-test-token';

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

afterEach(() => {
  vi.restoreAllMocks();
});

describe('createHttpAdminApiClient', () => {
  it('requests server-side review list with filter, search, page, pageSize, and bearer header', async () => {
    const fetchMock = vi.fn().mockResolvedValue(
      jsonResponse({ total: 1, page: 2, pageSize: 10, items: [] }),
    );
    const client = createHttpAdminApiClient({
      accessToken: TOKEN,
      apiBaseUrl: 'https://panel-api.example.test',
      fetchImpl: fetchMock,
    });

    const page = await client.listReviewSubmissions({
      filter: 'review',
      search: 'alice@example.test',
      page: 2,
      pageSize: 10,
    });

    expect(page.total).toBe(1);
    expect(fetchMock).toHaveBeenCalledTimes(1);
    const [url, init] = fetchMock.mock.calls[0] as [string, RequestInit];
    expect(url).toBe(
      'https://panel-api.example.test/api/admin/review?filter=review&page=2&pageSize=10&search=alice%40example.test',
    );
    expect(init.method).toBe('GET');
    expect((init.headers as Record<string, string>).Authorization).toBe(`Bearer ${TOKEN}`);
  });

  it('requests submission detail and authenticated media without putting token in URL', async () => {
    const createObjectURL = vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:mock-image-1');
    const fetchMock = vi
      .fn()
      .mockResolvedValueOnce(jsonResponse({ id: SUB_ID, candidateListVersion: 3 }))
      .mockResolvedValueOnce(
        new Response(new Blob(['png-bytes'], { type: 'image/png' }), {
          status: 200,
          headers: { 'Content-Type': 'image/png' },
        }),
      );

    const client = createHttpAdminApiClient({
      accessToken: TOKEN,
      apiBaseUrl: '',
      fetchImpl: fetchMock,
    });

    const detail = await client.getSubmissionDetail(SUB_ID);
    expect(detail.id).toBe(SUB_ID);

    const blobUrl = await client.fetchMediaUrl(`/api/submissions/${SUB_ID}/media/1/crop`);
    expect(blobUrl).toBe('blob:mock-image-1');
    expect(createObjectURL).toHaveBeenCalledTimes(1);

    const [mediaUrl, mediaInit] = fetchMock.mock.calls[1] as [string, RequestInit];
    expect(mediaUrl).toBe(`/api/submissions/${SUB_ID}/media/1/crop`);
    expect(mediaUrl).not.toContain(TOKEN);
    expect((mediaInit.headers as Record<string, string>).Authorization).toBe(`Bearer ${TOKEN}`);
  });

  it('sends exact method, body, Authorization, and Idempotency-Key for every decision type', async () => {
    const fetchMock = vi.fn().mockImplementation(async () =>
      jsonResponse({
        submissionId: SUB_ID,
        roadIssueId: ISSUE_ID,
        reportId: '33333333-3333-3333-3333-333333333333',
        cropAssetId: '44444444-4444-4444-4444-444444444444',
        cropUrl: '/api/media/crops/44444444-4444-4444-4444-444444444444',
        publicationStatus: 'Published',
        matchStatus: 'NoCandidate',
        replayed: false,
        action: 'ok',
        status: 'Resolved',
      }),
    );

    const client = createHttpAdminApiClient({
      accessToken: TOKEN,
      apiBaseUrl: '',
      fetchImpl: fetchMock,
    });

    await client.submitDecision(
      SUB_ID,
      { type: 'approve', reason: 'Kırpım temiz', privacyVerified: true, mediaVersion: 2 },
      { idempotencyKey: 'key-approve' },
    );
    await client.submitDecision(
      SUB_ID,
      { type: 'reject', reason: 'Çukur değil' },
      { idempotencyKey: 'key-reject' },
    );
    await client.submitDecision(
      SUB_ID,
      { type: 'request_rephoto', reason: 'Bulanık fotoğraf' },
      { idempotencyKey: 'key-rephoto' },
    );
    await client.submitDecision(
      SUB_ID,
      {
        type: 'link_issue',
        reason: 'Aynı çukur',
        targetRoadIssueId: ISSUE_ID,
        candidateListVersion: 4,
      },
      { idempotencyKey: 'key-link' },
    );
    await client.submitDecision(
      SUB_ID,
      { type: 'unlink_issue', reason: 'Ayrı çukur' },
      { idempotencyKey: 'key-unlink' },
    );
    await client.submitDecision(
      SUB_ID,
      { type: 'adjust_location', reason: 'Pin düzeltildi', latitude: 41.01, longitude: 28.98 },
      { idempotencyKey: 'key-location' },
    );
    await client.submitDecision(
      SUB_ID,
      { type: 'resolve_issue', reason: 'Belediye onardı', roadIssueId: ISSUE_ID },
      { idempotencyKey: 'key-resolve' },
    );

    const calls = fetchMock.mock.calls.map((args) => {
      const [url, init] = args as [string, RequestInit];
      return {
        url,
        method: init.method,
        headers: init.headers as Record<string, string>,
        body: JSON.parse(String(init.body)),
      };
    });

    expect(calls).toEqual([
      {
        url: `/api/admin/submissions/${SUB_ID}/approve`,
        method: 'POST',
        headers: expect.objectContaining({
          Authorization: `Bearer ${TOKEN}`,
          'Idempotency-Key': 'key-approve',
          'Content-Type': 'application/json',
        }),
        body: { reason: 'Kırpım temiz', mediaVersion: 2 },
      },
      {
        url: `/api/admin/submissions/${SUB_ID}/decision`,
        method: 'PATCH',
        headers: expect.objectContaining({
          Authorization: `Bearer ${TOKEN}`,
          'Idempotency-Key': 'key-reject',
        }),
        body: { type: 'reject', reason: 'Çukur değil' },
      },
      {
        url: `/api/admin/submissions/${SUB_ID}/decision`,
        method: 'PATCH',
        headers: expect.objectContaining({
          Authorization: `Bearer ${TOKEN}`,
          'Idempotency-Key': 'key-rephoto',
        }),
        body: { type: 'request_rephoto', reason: 'Bulanık fotoğraf' },
      },
      {
        url: `/api/admin/submissions/${SUB_ID}/decision`,
        method: 'PATCH',
        headers: expect.objectContaining({
          Authorization: `Bearer ${TOKEN}`,
          'Idempotency-Key': 'key-link',
        }),
        body: {
          type: 'link_issue',
          reason: 'Aynı çukur',
          targetRoadIssueId: ISSUE_ID,
          candidateListVersion: 4,
        },
      },
      {
        url: `/api/admin/submissions/${SUB_ID}/decision`,
        method: 'PATCH',
        headers: expect.objectContaining({
          Authorization: `Bearer ${TOKEN}`,
          'Idempotency-Key': 'key-unlink',
        }),
        body: { type: 'unlink_issue', reason: 'Ayrı çukur' },
      },
      {
        url: `/api/admin/submissions/${SUB_ID}/decision`,
        method: 'PATCH',
        headers: expect.objectContaining({
          Authorization: `Bearer ${TOKEN}`,
          'Idempotency-Key': 'key-location',
        }),
        body: {
          type: 'adjust_location',
          reason: 'Pin düzeltildi',
          latitude: 41.01,
          longitude: 28.98,
        },
      },
      {
        url: `/api/admin/road-issues/${ISSUE_ID}`,
        method: 'PATCH',
        headers: expect.objectContaining({
          Authorization: `Bearer ${TOKEN}`,
          'Idempotency-Key': 'key-resolve',
        }),
        body: { reason: 'Belediye onardı' },
      },
    ]);
  });

  it.each<
    { status: number; body: Record<string, unknown> | null; kind: AdminApiErrorKind; pattern: RegExp }
  >([
    { status: 401, body: null, kind: 'unauthorized', pattern: /oturumunuzun süresi doldu/i },
    { status: 403, body: null, kind: 'forbidden', pattern: /yönetici \(admin\) yetkisi/i },
    { status: 404, body: { errorCode: 'not_found' }, kind: 'not_found', pattern: /bulunamadı/i },
    {
      status: 409,
      body: { errorCode: 'candidates_changed' },
      kind: 'conflict',
      pattern: /aday listesi değiştiği/i,
    },
    {
      status: 409,
      body: { errorCode: 'stale_candidates' },
      kind: 'conflict',
      pattern: /aday listesi güncel değil/i,
    },
    {
      status: 422,
      body: { errorCode: 'missing_crop_file' },
      kind: 'unprocessable',
      pattern: /kırpım dosyası depoda bulunamadı/i,
    },
  ])(
    'maps HTTP $status into understandable Turkish AdminApiError ($kind)',
    async ({ status, body, kind, pattern }) => {
      const fetchMock = vi.fn().mockImplementation(async () =>
        body ? jsonResponse(body, status) : new Response(null, { status }),
      );
      const client = createHttpAdminApiClient({
        accessToken: TOKEN,
        apiBaseUrl: '',
        fetchImpl: fetchMock,
      });

      await expect(client.approveSubmission(SUB_ID, { reason: 'Kontrol edildi', mediaVersion: 1 }, 'k1')).rejects.toMatchObject({
        name: 'AdminApiError',
        status,
        kind,
      } satisfies Partial<AdminApiError>);

      await expect(client.approveSubmission(SUB_ID, { reason: 'Kontrol edildi', mediaVersion: 1 }, 'k1')).rejects.toThrow(
        pattern,
      );
    },
  );

  it('maps fetch failures into Turkish network AdminApiError', async () => {
    const fetchMock = vi.fn().mockRejectedValue(new TypeError('Network unreachable'));
    const client = createHttpAdminApiClient({
      accessToken: TOKEN,
      apiBaseUrl: '',
      fetchImpl: fetchMock,
    });

    await expect(
      client.listReviewSubmissions({ filter: 'all', search: '', page: 1, pageSize: 25 }),
    ).rejects.toMatchObject({
      name: 'AdminApiError',
      status: null,
      kind: 'network',
    } satisfies Partial<AdminApiError>);
  });
});
