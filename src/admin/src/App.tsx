import { useCallback, useEffect, useMemo, useState } from 'react';
import { createMockAdminApiClient, type AdminApiClient } from './api/adminClient';
import { loginWithApi } from './api/authClient';
import { LoginView } from './components/LoginView';
import { ReviewQueue } from './components/ReviewQueue';
import { SubmissionDetail } from './components/SubmissionDetail';
import type {
  AdminDecisionPayload,
  AdminSession,
  ReviewFilterKey,
  ReviewSubmission,
} from './types/admin';

interface AppProps {
  apiClient?: AdminApiClient;
  loginFn?: (email: string, password: string) => Promise<AdminSession>;
  initialSession?: AdminSession | null;
}

export function App({
  apiClient,
  loginFn = loginWithApi,
  initialSession = null,
}: AppProps) {
  const client = useMemo(() => apiClient ?? createMockAdminApiClient(), [apiClient]);
  const [session, setSession] = useState<AdminSession | null>(initialSession);
  const [filter, setFilter] = useState<ReviewFilterKey>('all');
  const [query, setQuery] = useState('');
  const [submissions, setSubmissions] = useState<ReviewSubmission[]>([]);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);

  const loadSubmissions = useCallback(async () => {
    setLoading(true);
    try {
      const list = await client.listReviewSubmissions(filter, query);
      setSubmissions(list);
      setSelectedId((prev) => {
        if (prev && list.some((item) => item.id === prev)) {
          return prev;
        }
        return list[0]?.id ?? null;
      });
    } finally {
      setLoading(false);
    }
  }, [client, filter, query]);

  useEffect(() => {
    if (!session) return;
    void loadSubmissions();
  }, [session, loadSubmissions]);

  const selectedSubmission = useMemo(
    () => submissions.find((item) => item.id === selectedId) ?? null,
    [submissions, selectedId],
  );

  async function handleDecision(payload: AdminDecisionPayload) {
    if (!session || !selectedSubmission) return;
    const updated = await client.submitDecision(selectedSubmission.id, payload, session.email);
    setSubmissions((prev) =>
      prev.map((item) => (item.id === updated.id ? updated : item)),
    );
  }

  function handleLogout() {
    setSession(null);
    setSubmissions([]);
    setSelectedId(null);
  }

  if (!session) {
    return <LoginView onLogin={setSession} loginFn={loginFn} />;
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
          <span className={`badge ${session.mode === 'api' ? 'badge-green' : 'badge-amber'}`}>
            {session.mode === 'api' ? 'Giriş: Gerçek API' : 'Giriş: Mock Oturum'}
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
            <strong>MOCK İSTEMCİ AKTİF:</strong> İnceleme listesi, detay ve karar yazımları
            henüz backend uçları (<code>{client.mockEndpoints.join(', ')}</code>) hazır olmadığı
            için yerel mock veriyle çalışır. Değişiklikler sunucuya kaydedilmez.
          </span>
          <span className="badge badge-amber">G08/G09 API Bekleniyor</span>
        </div>
      )}

      <main className="workspace">
        <ReviewQueue
          submissions={submissions}
          selectedId={selectedId}
          filter={filter}
          query={query}
          loading={loading}
          onSelect={setSelectedId}
          onFilterChange={setFilter}
          onQueryChange={setQuery}
        />

        {selectedSubmission ? (
          <SubmissionDetail
            submission={selectedSubmission}
            onSubmitDecision={handleDecision}
          />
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
