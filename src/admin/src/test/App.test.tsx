import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { App } from '../App';
import { createHttpAdminApiClient, createMockAdminApiClient } from '../api/adminClient';
import { DecisionPanel } from '../components/DecisionPanel';
import { MediaInspector } from '../components/MediaInspector';
import type {
  AdminSession,
  ReviewListItem,
  ReviewSubmissionDetail,
} from '../types/admin';

const SUB_A = 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa';
const SUB_B = 'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb';
const ISSUE_1 = 'cccccccc-cccc-cccc-cccc-cccccccccccc';

const apiSession: AdminSession = {
  accessToken: 'real-api-jwt-token',
  email: 'admin@sawflaw.local',
  roles: ['admin'],
  expiresAt: '2026-12-23T23:30:00Z',
  mode: 'api',
};

function makeDetail(overrides: Partial<ReviewSubmissionDetail> = {}): ReviewSubmissionDetail {
  return {
    id: SUB_A,
    ownerUserId: '99999999-9999-9999-9999-999999999999',
    ownerEmail: 'vatandas@example.test',
    createdAt: '2026-12-23T10:00:00Z',
    updatedAt: '2026-12-23T10:05:00Z',
    processingStatus: 'Succeeded',
    publicationStatus: 'Review',
    matchStatus: 'NoCandidate',
    activeMediaVersion: 1,
    rephotoRequested: false,
    linkedRoadIssueId: null,
    candidateListVersion: 0,
    location: {
      latitude: 41.0082,
      longitude: 28.9784,
      source: 'gps',
      accuracyMeters: 5.0,
      measuredAt: '2026-12-23T09:59:00Z',
    },
    mediaVersions: [
      {
        version: 1,
        mediaAssetId: '77777777-7777-7777-7777-777777777777',
        uploadedAt: '2026-12-23T10:00:00Z',
        width: 100,
        height: 100,
        imageUrl: `/api/submissions/${SUB_A}/media/1`,
        cropUrl: `/api/submissions/${SUB_A}/media/1/crop`,
        analyses: [
          {
            id: '88888888-8888-8888-8888-888888888888',
            status: 'Succeeded',
            modelVersion: 'fixture-v1',
            detections: [
              {
                id: 'det-1',
                detectionIndex: 0,
                confidence: 0.91,
                x: 40,
                y: 40,
                width: 20,
                height: 20,
                isPrimary: true,
              },
            ],
          },
        ],
      },
    ],
    candidates: [],
    auditLog: [],
    ...overrides,
  };
}

function makeListItem(detail: ReviewSubmissionDetail, caseStatus: ReviewListItem['caseStatus'] = 'New'): ReviewListItem {
  return {
    id: detail.id,
    processingStatus: detail.processingStatus,
    publicationStatus: detail.publicationStatus,
    matchStatus: detail.matchStatus,
    activeMediaVersion: detail.activeMediaVersion,
    rephotoRequested: detail.rephotoRequested,
    linkedRoadIssueId: detail.linkedRoadIssueId,
    createdAt: detail.createdAt,
    updatedAt: detail.updatedAt,
    latitude: detail.location.latitude,
    longitude: detail.location.longitude,
    caseStatus,
    ownerEmail: detail.ownerEmail,
  };
}

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

afterEach(() => {
  vi.restoreAllMocks();
});

describe('SawFlaw Admin Panel — Real API integration & behavior', () => {
  it('never falls back to mock data when a real API session encounters a network failure', async () => {
    const fetchMock = vi.fn().mockRejectedValue(new TypeError('Failed to fetch'));
    const httpClient = createHttpAdminApiClient({
      accessToken: apiSession.accessToken!,
      apiBaseUrl: '',
      fetchImpl: fetchMock,
    });

    render(<App apiClient={httpClient} initialSession={apiSession} />);

    expect(await screen.findByRole('alert')).toHaveTextContent(/API sunucusuna bağlanılamadı/i);
    expect(screen.queryByText(/MOCK/i)).not.toBeInTheDocument();
    expect(screen.queryByText(/preview\.local/i)).not.toBeInTheDocument();
    expect(screen.getByText('Canlı API')).toBeInTheDocument();
  });

  it('returns to login with Turkish 401 alert and never falls back to mock on unauthorized response', async () => {
    const fetchMock = vi.fn().mockResolvedValue(new Response(null, { status: 401 }));
    const httpClient = createHttpAdminApiClient({
      accessToken: apiSession.accessToken!,
      apiBaseUrl: '',
      fetchImpl: fetchMock,
    });

    render(<App apiClient={httpClient} initialSession={apiSession} />);

    expect(await screen.findByRole('alert')).toHaveTextContent(/oturumunuzun süresi doldu/i);
    expect(screen.getByRole('button', { name: /yönetici girişi yap/i })).toBeInTheDocument();
    expect(screen.queryByText(/preview\.local/i)).not.toBeInTheDocument();
  });

  it('queries server-side filter, search, and pagination and reloads list+detail after approval', async () => {
    const user = userEvent.setup();
    vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:img-1');
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => {});

    let approved = false;
    const subA = makeDetail();
    const subB = makeDetail({
      id: SUB_B,
      ownerEmail: 'ikinci@example.test',
      publicationStatus: 'Review',
    });

    const fetchMock = vi.fn().mockImplementation(async (url: string, init?: RequestInit) => {
      if (url.startsWith('/api/admin/review?')) {
        const parsed = new URL(url, 'http://localhost');
        const page = Number(parsed.searchParams.get('page') ?? '1');
        const items =
          page === 2
            ? [makeListItem(subB)]
            : [
                makeListItem(
                  approved ? { ...subA, publicationStatus: 'Published', linkedRoadIssueId: ISSUE_1 } : subA,
                  approved ? 'Investigating' : 'New',
                ),
              ];
        return jsonResponse({ total: 2, page, pageSize: 1, items });
      }
      if (url === `/api/admin/submissions/${SUB_A}`) {
        return jsonResponse(
          approved
            ? {
                ...subA,
                publicationStatus: 'Published',
                linkedRoadIssueId: ISSUE_1,
                auditLog: [
                  {
                    id: 'aud-new',
                    timestamp: '2026-12-23T10:10:00Z',
                    actorEmail: 'admin@sawflaw.local',
                    action: 'approve-new-issue',
                    reason: 'Kırpım kontrol edildi.',
                    before: { publicationStatus: 'Review' },
                    after: { publicationStatus: 'Published' },
                  },
                ],
              }
            : subA,
        );
      }
      if (url === `/api/admin/submissions/${SUB_B}`) {
        return jsonResponse(subB);
      }
      if (url === `/api/admin/submissions/${SUB_A}/approve` && init?.method === 'POST') {
        approved = true;
        return jsonResponse({
          submissionId: SUB_A,
          roadIssueId: ISSUE_1,
          reportId: 'dddddddd-dddd-dddd-dddd-dddddddddddd',
          cropAssetId: '77777777-7777-7777-7777-777777777777',
          cropUrl: '/api/media/crops/77777777-7777-7777-7777-777777777777',
          publicationStatus: 'Published',
          matchStatus: 'NoCandidate',
          replayed: false,
        });
      }
      if (url.includes('/media/')) {
        return new Response(new Blob(['img'], { type: 'image/png' }), { status: 200 });
      }
      return new Response(null, { status: 404 });
    });

    const httpClient = createHttpAdminApiClient({
      accessToken: apiSession.accessToken!,
      apiBaseUrl: '',
      fetchImpl: fetchMock,
    });

    render(<App apiClient={httpClient} initialSession={apiSession} pageSize={1} />);

    expect(await screen.findByRole('heading', { name: 'SUB-AAAAAAAA' })).toBeInTheDocument();
    expect(screen.getByText('Sayfa 1 / 2')).toBeInTheDocument();

    // Pagination triggers server query with page=2
    await user.click(screen.getByRole('button', { name: 'Sonraki' }));
    expect(await screen.findByRole('heading', { name: 'SUB-BBBBBBBB' })).toBeInTheDocument();
    expect(
      fetchMock.mock.calls.some(([u]) => String(u).includes('/api/admin/review?filter=all&page=2&pageSize=1')),
    ).toBe(true);

    // Go back to page 1 and approve
    await user.click(screen.getByRole('button', { name: 'Önceki' }));
    expect(await screen.findByRole('heading', { name: 'SUB-AAAAAAAA' })).toBeInTheDocument();

    await user.click(screen.getByRole('checkbox'));
    await user.type(screen.getByLabelText(/karar gerekçesi/i), 'Kırpım kontrol edildi.');
    await user.click(screen.getByRole('button', { name: /onayla ve yayımla/i }));

    expect(await screen.findByText(/Karar sunucuya kaydedildi/i)).toBeInTheDocument();
    const auditSection = screen.getByRole('region', { name: /Başvuru geçmişi ve audit/i });
    expect(within(auditSection).getByText(/Onaylandı ve yeni çukur yayımlandı/i)).toBeInTheDocument();

    // Filter chip sends server query with filter=published
    await user.click(screen.getByRole('button', { name: 'Yayımlandı' }));
    await waitFor(() => {
      expect(
        fetchMock.mock.calls.some(([u]) =>
          String(u).includes('/api/admin/review?filter=published&page=1&pageSize=1'),
        ),
      ).toBe(true);
    });
  });

  it('reloads detail and displays error (not success) on 409 conflict, and shows Turkish error on 422', async () => {
    const user = userEvent.setup();
    vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:img-conflict');
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => {});

    let detailFetches = 0;
    const initialDetail = makeDetail({
      candidateListVersion: 1,
      candidates: [
        {
          roadIssueId: ISSUE_1,
          version: 1,
          status: 'New',
          latitude: 41.0082,
          longitude: 28.9784,
          distanceMeters: 4.2,
          visualScore: 0.85,
        },
      ],
    });
    const refreshedDetail = makeDetail({
      candidateListVersion: 2,
      matchStatus: 'AwaitingUser',
      publicationStatus: 'Pending',
      candidates: [
        {
          roadIssueId: ISSUE_1,
          version: 2,
          status: 'Investigating',
          latitude: 41.0082,
          longitude: 28.9784,
          distanceMeters: 4.2,
          visualScore: 0.9,
        },
      ],
    });

    const fetchMock = vi.fn().mockImplementation(async (url: string, init?: RequestInit) => {
      if (url.startsWith('/api/admin/review?')) {
        return jsonResponse({
          total: 1,
          page: 1,
          pageSize: 25,
          items: [makeListItem(detailFetches > 1 ? refreshedDetail : initialDetail)],
        });
      }
      if (url === `/api/admin/submissions/${SUB_A}`) {
        detailFetches += 1;
        return jsonResponse(detailFetches === 1 ? initialDetail : refreshedDetail);
      }
      if (url === `/api/admin/submissions/${SUB_A}/decision` && init?.method === 'PATCH') {
        return jsonResponse({ errorCode: 'stale_candidates' }, 409);
      }
      if (url === `/api/admin/submissions/${SUB_A}/approve` && init?.method === 'POST') {
        return jsonResponse({ errorCode: 'missing_crop_file' }, 422);
      }
      if (url.includes('/media/')) {
        return new Response(new Blob(['img'], { type: 'image/png' }), { status: 200 });
      }
      return new Response(null, { status: 404 });
    });

    const httpClient = createHttpAdminApiClient({
      accessToken: apiSession.accessToken!,
      apiBaseUrl: '',
      fetchImpl: fetchMock,
    });

    render(<App apiClient={httpClient} initialSession={apiSession} />);

    expect(await screen.findByRole('heading', { name: 'SUB-AAAAAAAA' })).toBeInTheDocument();

    // First test 422 on approve
    await user.click(screen.getByRole('checkbox'));
    await user.type(screen.getByLabelText(/karar gerekçesi/i), 'Kırpım kontrol edildi.');
    await user.click(screen.getByRole('button', { name: /onayla ve yayımla/i }));

    expect(await screen.findByRole('alert')).toHaveTextContent(/kırpım dosyası depoda bulunamadı/i);
    expect(screen.queryByText(/Karar sunucuya kaydedildi/i)).not.toBeInTheDocument();

    // Now test 409 on link_issue — verify candidateListVersion=1 was sent, error shown, NOT success, and detail reloaded to v2!
    await user.click(screen.getByRole('tab', { name: /bağla \/ ayır/i }));
    const reasonInput = screen.getByLabelText(/karar gerekçesi/i);
    await user.clear(reasonInput);
    await user.type(reasonInput, 'Aynı çukur.');
    await user.click(screen.getByRole('button', { name: /seçili kayda bağla/i }));

    expect(await screen.findByRole('alert')).toHaveTextContent(/aday listesi güncel değil/i);
    expect(screen.queryByText(/Karar sunucuya kaydedildi/i)).not.toBeInTheDocument();
    expect(await screen.findByText(/Aday Sürümü: v2/i)).toBeInTheDocument();

    const patchCall = fetchMock.mock.calls.find(
      ([u, i]) => u === `/api/admin/submissions/${SUB_A}/decision` && i?.method === 'PATCH',
    );
    expect(patchCall).toBeDefined();
    expect(JSON.parse(String(patchCall![1].body))).toEqual({
      type: 'link_issue',
      reason: 'Aynı çukur.',
      targetRoadIssueId: ISSUE_1,
      candidateListVersion: 1,
    });
  });

  it('does not carry the privacy check over when the photo changed during review', async () => {
    const user = userEvent.setup();
    const oldDetail = makeDetail();
    const base = oldDetail.mediaVersions[0];
    const newDetail: ReviewSubmissionDetail = {
      ...oldDetail,
      activeMediaVersion: 2,
      mediaVersions: [
        base,
        {
          ...base,
          version: 2,
          imageUrl: `/api/submissions/${SUB_A}/media/2`,
          cropUrl: `/api/submissions/${SUB_A}/media/2/crop`,
        },
      ],
    };
    let changed = false;
    const fetchMock = vi.fn().mockImplementation(async (url: string, init?: RequestInit) => {
      if (url.startsWith('/api/admin/review?')) {
        return jsonResponse({ total: 1, page: 1, pageSize: 25, items: [makeListItem(oldDetail)] });
      }
      if (url === `/api/admin/submissions/${SUB_A}`) {
        return jsonResponse(changed ? newDetail : oldDetail);
      }
      if (url.endsWith('/approve') && init?.method === 'POST') {
        changed = true;
        return jsonResponse({ errorCode: 'media_changed' }, 409);
      }
      return new Response(new Blob(['img'], { type: 'image/png' }), { status: 200 });
    });

    render(
      <App
        apiClient={createHttpAdminApiClient({
          accessToken: apiSession.accessToken!,
          apiBaseUrl: '',
          fetchImpl: fetchMock,
        })}
        initialSession={apiSession}
      />,
    );

    await user.click(await screen.findByRole('checkbox'));
    await user.type(screen.getByLabelText(/karar gerekçesi/i), 'Kırpım temiz.');
    await user.click(screen.getByRole('button', { name: /onayla ve yayımla/i }));

    expect(await screen.findByRole('alert')).toHaveTextContent(/fotoğrafı siz incelerken değişti/i);
    expect(screen.getByRole('checkbox')).not.toBeChecked();
    await waitFor(() =>
      expect(fetchMock.mock.calls.some(([u]) => String(u).includes('/media/2'))).toBe(true),
    );

    const approvals = () => fetchMock.mock.calls.filter(([u]) => String(u).endsWith('/approve'));
    expect(JSON.parse(String(approvals()[0][1].body)).mediaVersion).toBe(1);
    await user.click(screen.getByRole('button', { name: /onayla ve yayımla/i }));
    expect(approvals()).toHaveLength(1);
  });

  it('reuses Idempotency-Key on retry of same failed decision, generates a new key on new decision, and disables controls while submitting', async () => {
    const user = userEvent.setup();
    const keys: string[] = [];
    let resolveInFlight: ((value: { action: 'reject' }) => void) | null = null;
    let attempt = 0;

    const onSubmitDecision = vi.fn().mockImplementation((_payload, key: string) => {
      keys.push(key);
      attempt += 1;
      if (attempt === 1) {
        return Promise.reject(new Error('Bağlantı zaman aşımı'));
      }
      if (attempt === 2) {
        return new Promise<{ action: 'reject' }>((resolve) => {
          resolveInFlight = resolve;
        });
      }
      return Promise.resolve({ action: 'reject' as const });
    });

    render(
      <DecisionPanel submission={makeDetail()} isMock={false} onSubmitDecision={onSubmitDecision} />,
    );

    await user.click(screen.getByRole('tab', { name: 'Reddet' }));
    await user.type(screen.getByLabelText(/karar gerekçesi/i), 'Yol çukuru değil.');
    await user.click(screen.getByRole('button', { name: /başvuruyu reddet/i }));

    expect(await screen.findByRole('alert')).toHaveTextContent('Bağlantı zaman aşımı');

    // Retry identical request: must reuse exact same Idempotency-Key and disable buttons while in flight
    await user.click(screen.getByRole('button', { name: /başvuruyu reddet/i }));
    expect(screen.getByRole('button', { name: /gönderiliyor/i })).toBeDisabled();
    expect(screen.getByRole('tab', { name: 'Onayla' })).toBeDisabled();

    resolveInFlight!({ action: 'reject' });
    expect(await screen.findByText(/Karar sunucuya kaydedildi/i)).toBeInTheDocument();

    // New decision after success: must generate a fresh Idempotency-Key
    await user.type(screen.getByLabelText(/karar gerekçesi/i), 'Yol çukuru değil.');
    await user.click(screen.getByRole('button', { name: /başvuruyu reddet/i }));
    await screen.findByText(/Karar sunucuya kaydedildi/i);

    expect(keys).toHaveLength(3);
    expect(keys[0]).toBe(keys[1]);
    expect(keys[2]).not.toBe(keys[1]);
  });

  it('shows conditional linked-issue warning before reject, unlink, and request_rephoto when linkedRoadIssueId is present', async () => {
    const user = userEvent.setup();
    const linkedSub = makeDetail({
      publicationStatus: 'Published',
      matchStatus: 'LinkedExisting',
      linkedRoadIssueId: ISSUE_1,
    });

    render(
      <DecisionPanel
        submission={linkedSub}
        isMock={false}
        onSubmitDecision={vi.fn().mockResolvedValue({ action: 'reject' })}
      />,
    );

    // Reject tab -> warning shown
    await user.click(screen.getByRole('tab', { name: 'Reddet' }));
    expect(screen.getByRole('note')).toHaveTextContent(
      /çukur haritadan kalkar ve aynı kayda bağlı diğer başvurular incelemeye döner/i,
    );

    // Request rephoto tab -> warning shown
    await user.click(screen.getByRole('tab', { name: 'Yeniden Fotoğraf' }));
    expect(screen.getByRole('note')).toHaveTextContent(/çukur haritadan kalkar/i);

    // Unlink mode -> warning shown
    await user.click(screen.getByRole('tab', { name: 'Bağla / Ayır' }));
    expect(screen.getByRole('note')).toHaveTextContent(/çukur haritadan kalkar/i);
  });

  it('revokes temporary blob URLs when toggling raw/crop and on unmount', async () => {
    const user = userEvent.setup();
    const revokeSpy = vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => {});
    let seq = 0;
    const fetchMediaUrl = vi.fn().mockImplementation(async () => `blob:media-${++seq}`);

    const { unmount } = render(
      <MediaInspector submission={makeDetail()} fetchMediaUrl={fetchMediaUrl} />,
    );

    expect(await screen.findByAltText(/ham görsel/i)).toHaveAttribute('src', 'blob:media-1');

    await user.click(screen.getByRole('button', { name: /esas kırpım/i }));
    expect(await screen.findByAltText(/esas tespit kırpımı/i)).toHaveAttribute(
      'src',
      'blob:media-2',
    );
    expect(revokeSpy).toHaveBeenCalledWith('blob:media-1');

    unmount();
    expect(revokeSpy).toHaveBeenCalledWith('blob:media-2');
  });

  it('draws boxes against the displayed size of a rotated phone photo', async () => {
    const detail = makeDetail();
    const media = detail.mediaVersions[0];
    media.width = 2560; // stored sideways, shown upright through its EXIF orientation
    media.height = 1920;
    media.analyses[0].detections = [
      { ...media.analyses[0].detections[0], x: 192, y: 1280, width: 960, height: 640 },
    ];
    render(
      <MediaInspector
        submission={detail}
        fetchMediaUrl={vi.fn().mockResolvedValue('blob:upright')}
      />,
    );

    const image = await screen.findByAltText(/ham görsel/i);
    expect(screen.queryByLabelText('AI tespit kutuları')).not.toBeInTheDocument();
    Object.defineProperty(image, 'naturalWidth', { value: 1920 });
    Object.defineProperty(image, 'naturalHeight', { value: 2560 });
    fireEvent.load(image);

    const box = screen.getByLabelText('AI tespit kutuları').firstElementChild as HTMLElement;
    expect(box.style.left).toBe('10%');
    expect(box.style.top).toBe('50%');
    expect(box.style.width).toBe('50%');
    expect(box.style.height).toBe('25%');
    expect(screen.getByText('1920 × 2560 px')).toBeInTheDocument();
  });

  it('locks every decision for a published submission of a resolved issue', async () => {
    const user = userEvent.setup();
    const onSubmitDecision = vi.fn();
    render(
      <DecisionPanel
        submission={makeDetail({
          publicationStatus: 'Published',
          linkedRoadIssueId: ISSUE_1,
          caseStatus: 'Resolved',
        })}
        isMock={false}
        onSubmitDecision={onSubmitDecision}
      />,
    );

    expect(screen.getByText(/geçmiş kayıt korunduğu için/i)).toBeInTheDocument();
    for (const tab of screen.getAllByRole('tab')) {
      await user.click(tab);
      const submit = document.querySelector('form button[type="submit"]');
      expect(submit).toBeDisabled();
    }
    expect(onSubmitDecision).not.toHaveBeenCalled();
  });

  it('disables approval when active media lacks primary detection or crop and keeps mock mode explicitly labeled', async () => {
    const user = userEvent.setup();
    const noCropSub = makeDetail();
    noCropSub.mediaVersions[0].cropUrl = null;

    render(
      <DecisionPanel
        submission={noCropSub}
        isMock={false}
        onSubmitDecision={vi.fn().mockResolvedValue({ action: 'approve' })}
      />,
    );

    expect(screen.getByRole('alert')).toHaveTextContent(/esas kırpım bulunamadı/i);
    expect(screen.getByRole('button', { name: /onayla ve yayımla/i })).toBeDisabled();

    // Explicit mock preview mode via login button
    render(<App mockClient={createMockAdminApiClient()} />);
    await user.click(screen.getByRole('button', { name: /Mock Oturumla Önizle/i }));
    expect(await screen.findByText(/ÖNİZLEME \(MOCK\) MODU AKTİF/i)).toBeInTheDocument();
  });
});
