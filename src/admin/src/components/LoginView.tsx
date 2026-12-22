import { useState, type FormEvent } from 'react';
import { createMockAdminSession, loginWithApi } from '../api/authClient';
import type { AdminSession } from '../types/admin';

interface LoginViewProps {
  onLogin: (session: AdminSession) => void;
  loginFn?: (email: string, password: string) => Promise<AdminSession>;
}

export function LoginView({ onLogin, loginFn = loginWithApi }: LoginViewProps) {
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function handleSubmit(event: FormEvent) {
    event.preventDefault();
    setError(null);
    setSubmitting(true);
    try {
      const session = await loginFn(email, password);
      onLogin(session);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Giriş sırasında beklenmeyen hata oluştu.');
    } finally {
      setSubmitting(false);
    }
  }

  function handleMockLogin() {
    setError(null);
    onLogin(createMockAdminSession(email.trim() || 'admin@sawflaw.local'));
  }

  return (
    <main className="login-shell">
      <section className="login-card" aria-label="Yönetici girişi">
        <div className="brand-row">
          <span className="brand-mark" aria-hidden="true">
            SF
          </span>
          <div>
            <h1 className="brand-title">SawFlaw Yönetici Paneli</h1>
            <p className="brand-sub">Başvuru inceleme ve yayın onayı (M01-W04-G09)</p>
          </div>
        </div>

        <div className="alert alert-info">
          <strong>Bağlantı durumu:</strong> Giriş gerçek API (<code>POST /api/auth/login</code>) ile
          çalışır. İnceleme listesi ve karar yazımları henüz backend uçları hazır olmadığı için{' '}
          <strong>MOCK</strong> istemci ile gösterilir.
        </div>

        {error && (
          <div className="alert alert-error" role="alert">
            {error}
          </div>
        )}

        <form onSubmit={handleSubmit} noValidate>
          <div className="field">
            <label htmlFor="admin-email">Yönetici e-posta</label>
            <input
              id="admin-email"
              type="email"
              className="input"
              placeholder="admin@sawflaw.local"
              autoComplete="username"
              value={email}
              onChange={(e) => setEmail(e.target.value)}
              disabled={submitting}
              required
            />
          </div>

          <div className="field">
            <label htmlFor="admin-password">Parola</label>
            <input
              id="admin-password"
              type="password"
              className="input"
              placeholder="En az 12 karakter"
              autoComplete="current-password"
              value={password}
              onChange={(e) => setPassword(e.target.value)}
              disabled={submitting}
              required
            />
          </div>

          <button type="submit" className="btn btn-primary btn-full" disabled={submitting}>
            {submitting ? 'Giriş yapılıyor…' : 'Yönetici Girişi Yap'}
          </button>
        </form>

        <hr className="divider" />

        <button
          type="button"
          className="btn btn-full"
          onClick={handleMockLogin}
          disabled={submitting}
        >
          Backend olmadan Mock Oturumla Önizle
        </button>
        <p className="muted small" style={{ marginTop: 8, marginBottom: 0 }}>
          Mock oturum yalnızca arayüz incelemesi içindir; gerçek kimlik doğrulama yerine geçmez.
        </p>
      </section>
    </main>
  );
}
