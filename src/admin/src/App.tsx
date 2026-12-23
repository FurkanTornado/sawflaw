import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  createHttpAdminApiClient,
  createMockAdminApiClient,
  type AdminApiClient,
} from './api/adminClient';
import { loginWithApi } from './api/authClient';
import { AdminApiError, isAbortError } from './api/errors';
import { LoginView } from './components/LoginView';
import { ReviewQueue } from './components/ReviewQueue';
import { SubmissionDetail } from './components/SubmissionDetail';
import type {
  AdminDecisionPayload,
  AdminSession,
  CaseStatus,
  DecisionExecutionResult,
  ReviewFilterKey,
  ReviewListItem,
  ReviewSubmissionDetail,
} from './types/admin';

const DEFAULT_PAGE_SIZE = 25;
const SEARCH_DEBOUNCE_MS = 180;

export interface AppProps {
  /** Optional API client override for tests (used only for api sessions). */
  apiClient?: AdminApiClient;
  /** Optional API client factory for tests (used only for api sessions). */
  createApiClient?: (session: AdminSession) => AdminApiClient;
  /** Optional mock client override for tests or preview mode. */
  mockClient?: AdminApiClient;
  loginFn?: (email: string, password: string) => Promise<AdminSession>;
  initialSession?: AdminSession | null;
  pageSize?: number;
}

export function App({
  apiClient,
  createApiClient,
  mockClient,
  loginFn = loginWithApi,
  initialSession = null,
  pageSize = DEFAULT_PAGE_SIZE,
}: AppProps) {
  const [session, setSession] = useState<AdminSession | null>(initialSession);
  const [sessionNotice, setSessionNotice] = useState<string | null>(null);

  const [filter, setFilter] = useState<ReviewFilterKey>('all');
  const [searchInput, setSearchInput] = useState('');
  const [debouncedSearch, setDebouncedSearch] = useState('');
  const [page, setPage] = useState(1);

  const [listItems, setListItems] = useState<ReviewListItem[]>([]);
  const [total, setTotal] = useState(0);
  const [listLoading, setListLoading] = useState(false);
  const [listError, setListError] = useState<string | null>(null);

  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [selectedDetail, setSelectedDetail] = useState<ReviewSubmissionDetail | null>(null);
  const [detailLoading, setDetailLoading] = useState(false);
  const [detailError, setDetailError] = useState<string | null>(null);

  const listItemsRef = useRef<ReviewListItem[]>([]);
  listItemsRef.current = listItems;

  const client = useMemo<AdminApiClient | null>(() => {
    if (!session) return null;
    if (session.mode === 'mock') {
      return mockClient ?? createMockAdminApiClient();
    }
    if (!session.accessToken?.trim()) {
      return null;
    }
    if (createApiClient) {
      return createApiClient(session);
    }
    if (apiClient) {
      return apiClient;
    }
    return createHttpAdminApiClient({ accessToken: session.accessToken });
  }, [session, apiClient, createApiClient, mockClient]);

  const handleUnauthorized = useCallback((error: AdminApiError) => {
    setSession(null);
    setSessionNotice(error.message);
    setListItems([]);
    setTotal(0);
    setSelectedId(null);
    setSelectedDetail(null);
    setListError(null);
    setDetailError(null);
  }, []);

  useEffect(() => {
    if (session?.mode === 'api' && !session.accessToken?.trim()) {
      handleUnauthorized(
        new AdminApiError(
          'Geçerli bir oturum anahtarı bulunamadı. Lütfen yeniden yönetici girişi yapın.',
          { status: 401, kind: 'unauthorized', errorCode: 'missing_token' },
        ),
      );
    }
  }, [session, handleUnauthorized]);

  useEffect(() => {
    const trimmed = searchInput.trim();
    if (trimmed === debouncedSearch) return;
    if (trimmed === '') {
      setDebouncedSearch('');
      return;
    }
    const timer = window.setTimeout(() => {
      setDebouncedSearch(trimmed);
    }, SEARCH_DEBOUNCE_MS);
    return () => window.clearTimeout(timer);
  }, [searchInput, debouncedSearch]);

  const loadList = useCallback(
    async (signal?: AbortSignal, preserveSelection = false) => {
      if (!client) return null;
      setListLoading(true);
      setListError(null);
      try {
        const result = await client.listReviewSubmissions(
          { filter, search: debouncedSearch, page, pageSize },
          signal,
        );
        if (signal?.aborted) return null;
        setListItems(result.items);
        setTotal(result.total);
        setSelectedId((prev) => {
          if (preserveSelection && prev) {
            return prev;
          }
          if (prev && result.items.some((item) => item.id === prev)) {
            return prev;
          }
          return result.items[0]?.id ?? null;
        });
        return result;
      } catch (error) {
        if (signal?.aborted || isAbortError(error)) {
          return null;
        }
        if (error instanceof AdminApiError && error.kind === 'unauthorized') {
          handleUnauthorized(error);
          return null;
        }
        setListError(
          error instanceof Error ? error.message : 'İnceleme listesi sunucudan alınamadı.',
        );
        return null;
      } finally {
        if (!signal?.aborted) {
          setListLoading(false);
        }
      }
    },
    [client, filter, debouncedSearch, page, pageSize, handleUnauthorized],
  );

  const loadDetail = useCallback(
    async (
      id: string,
      signal?: AbortSignal,
      caseStatusHint?: CaseStatus | null,
    ): Promise<ReviewSubmissionDetail | null> => {
      if (!client) return null;
      setDetailLoading(true);
      setDetailError(null);
      try {
        const detail = await client.getSubmissionDetail(id, signal);
        if (signal?.aborted) return null;
        const matchedItem = listItemsRef.current.find((item) => item.id === id);
        const enriched: ReviewSubmissionDetail = {
          ...detail,
          caseStatus: detail.caseStatus ?? caseStatusHint ?? matchedItem?.caseStatus ?? null,
        };
        setSelectedDetail(enriched);
        return enriched;
      } catch (error) {
        if (signal?.aborted || isAbortError(error)) {
          return null;
        }
        if (error instanceof AdminApiError && error.kind === 'unauthorized') {
          handleUnauthorized(error);
          return null;
        }
        setDetailError(
          error instanceof Error ? error.message : 'Başvuru detayı sunucudan alınamadı.',
        );
        setSelectedDetail((prev) => (prev?.id === id ? prev : null));
        return null;
      } finally {
        if (!signal?.aborted) {
          setDetailLoading(false);
        }
      }
    },
    [client, handleUnauthorized],
  );

  useEffect(() => {
    if (!session || !client) return;
    const controller = new AbortController();
    void loadList(controller.signal, false);
    return () => controller.abort();
  }, [session, client, loadList]);

  useEffect(() => {
    if (!session || !client) return;
    if (!selectedId) {
      setSelectedDetail(null);
      setDetailError(null);
      return;
    }
    const controller = new AbortController();
    void loadDetail(selectedId, controller.signal);
    return () => controller.abort();
  }, [session, client, selectedId, loadDetail]);

  const refreshListAndDetail = useCallback(
    async (submissionId: string, caseStatusOverride?: CaseStatus | null) => {
      if (!client) return;
      const [listResult] = await Promise.all([
        loadList(undefined, true),
        loadDetail(submissionId, undefined, caseStatusOverride),
      ]);
      if (listResult) {
        const matched = listResult.items.find((item) => item.id === submissionId);
        if (matched) {
          setSelectedDetail((prev) =>
            prev && prev.id === submissionId
              ? { ...prev, caseStatus: caseStatusOverride ?? matched.caseStatus }
              : prev,
          );
        }
      }
    },
    [client, loadList, loadDetail],
  );

  const handleDecision = useCallback(
    async (
      payload: AdminDecisionPayload,
      idempotencyKey: string,
    ): Promise<DecisionExecutionResult> => {
      if (!session || !client || !selectedDetail) {
        throw new Error('Aktif oturum veya seçili başvuru bulunmuyor.');
      }

      const targetSubmissionId = selectedDetail.id;
      try {
        const result = await client.submitDecision(targetSubmissionId, payload, {
          idempotencyKey,
          actorEmail: session.email,
        });
        const caseOverride: CaseStatus | null =
          payload.type === 'resolve_issue' ? 'Resolved' : null;
        await refreshListAndDetail(targetSubmissionId, caseOverride);
        return result;
      } catch (error) {
        if (error instanceof AdminApiError) {
          if (error.kind === 'unauthorized') {
            handleUnauthorized(error);
          } else if (error.kind === 'conflict') {
            await refreshListAndDetail(targetSubmissionId);
          }
        }
        throw error;
      }
    },
    [session, client, selectedDetail, refreshListAndDetail, handleUnauthorized],
  );

  const fetchMediaUrl = useCallback(
    (url: string, signal?: AbortSignal) => {
      if (!client) {
        return Promise.reject(new Error('Aktif API istemcisi bulunmuyor.'));
      }
      return client.fetchMediaUrl(url, signal);
    },
    [client],
  );

  function handleLogin(nextSession: AdminSession) {
    setSessionNotice(null);
    setFilter('all');
    setSearchInput('');
    setDebouncedSearch('');
    setPage(1);
    setSelectedId(null);
    setSelectedDetail(null);
    setListError(null);
    setDetailError(null);
    setSession(nextSession);
  }

  function handleLogout() {
    setSession(null);
    setSessionNotice(null);
    setListItems([]);
    setTotal(0);
    setSelectedId(null);
    setSelectedDetail(null);
    setListError(null);
    setDetailError(null);
  }

  function handleFilterChange(nextFilter: ReviewFilterKey) {
    setFilter(nextFilter);
    setPage(1);
  }

  function handleSearchChange(nextSearch: string) {
    setSearchInput(nextSearch);
    setPage(1);
  }

  if (!session || !client) {
    return (
      <LoginView
        onLogin={handleLogin}
        loginFn={loginFn}
        sessionNotice={sessionNotice}
      />
    );
  }

  return (
    <div className="app-shell">
      <header className="topbar">
        <div className="brand-row" style={{ marginBottom: 0 }}>
          <span className="brand-mark" aria-hidden="true">
            SF
          </span>
          <div>
            <h1 className="brand-title" style={{ fontSize: 16 }}>
              SawFlaw Yönetici Paneli
            </h1>
            <p className="brand-sub">İnceleme, yayın onayı ve denetim</p>
          </div>
        </div>

        <div className="topbar-meta">
          <span className={`badge ${client.isMock ? 'badge-amber' : 'badge-green'}`}>
            {client.isMock ? 'Önizleme Modu (Mock)' : 'Canlı API'}
          </span>
          <span className="small muted">{session.email}</span>
          <button type="button" className="btn" onClick={handleLogout}>
            Çıkış Yap
          </button>
        </div>
      </header>

      {client.isMock && (
        <div className="mock-banner" role="status">
          <span>
            <strong>ÖNİZLEME (MOCK) MODU AKTİF:</strong> Yalnızca yerel sahte veri gösteriliyor;
            hiçbir karar sunucuya kaydedilmez.
          </span>
          <span className="badge badge-amber">Sahte Veri</span>
        </div>
      )}

      <main className="workspace">
        <ReviewQueue
          items={listItems}
          total={total}
          page={page}
          pageSize={pageSize}
          selectedId={selectedId}
          filter={filter}
          search={searchInput}
          loading={listLoading}
          error={listError}
          isMock={client.isMock}
          onSelect={setSelectedId}
          onFilterChange={handleFilterChange}
          onSearchChange={handleSearchChange}
          onPageChange={setPage}
          onRetry={() => void loadList(undefined, false)}
        />

        {detailError && !selectedDetail ? (
          <section className="card" role="alert">
            <h2 className="card-title">Başvuru detayı yüklenemedi</h2>
            <p className="alert alert-error">{detailError}</p>
            {selectedId && (
              <button
                type="button"
                className="btn"
                onClick={() => void loadDetail(selectedId)}
                disabled={detailLoading}
              >
                Yeniden Dene
              </button>
            )}
          </section>
        ) : detailLoading && !selectedDetail ? (
          <section className="card">
            <h2 className="card-title">Başvuru detayı yükleniyor…</h2>
            <p className="muted">Sunucudan başvuru ayrıntıları ve geçmişi alınıyor.</p>
          </section>
        ) : selectedDetail ? (
          <div>
            {detailError && (
              <div className="alert alert-error" role="alert">
                {detailError}
              </div>
            )}
            <SubmissionDetail
              submission={selectedDetail}
              isMock={client.isMock}
              fetchMediaUrl={fetchMediaUrl}
              onAuthError={handleUnauthorized}
              onSubmitDecision={handleDecision}
            />
          </div>
        ) : (
          <section className="card">
            <h2 className="card-title">Başvuru seçilmedi</h2>
            <p className="muted">
              İncelemek için soldaki listeden bir başvuru seçin veya filtreyi temizleyin.
            </p>
          </section>
        )}
      </main>
    </div>
  );
}

export default App;
