import type { AuditEntry } from '../types/admin';
import { formatAuditAction, formatAuditState, formatDateTime } from '../utils/statusLabels';

interface AuditHistoryProps {
  entries: AuditEntry[];
  isMock?: boolean;
}

export function AuditHistory({ entries, isMock = false }: AuditHistoryProps) {
  return (
    <section className="card" aria-label="Başvuru geçmişi ve audit kayıtları">
      <h3 className="card-title">Geçmiş ve Audit Kayıtları ({entries.length})</h3>

      {entries.length === 0 ? (
        <p className="muted small">Henüz audit kaydı bulunmuyor.</p>
      ) : (
        <div className="audit-list">
          {entries.map((entry) => {
            const beforeText = formatAuditState(entry.before);
            const afterText = formatAuditState(entry.after);

            return (
              <article key={entry.id} className="audit-item">
                <div className="audit-head">
                  <strong>{formatAuditAction(entry.action)}</strong>
                  <div className="badge-row">
                    {isMock && <span className="badge badge-amber">MOCK</span>}
                    <span className="muted small">{formatDateTime(entry.timestamp)}</span>
                  </div>
                </div>
                <div className="small muted" style={{ marginBottom: 4 }}>
                  Aktör: {entry.actorEmail ?? 'Sistem'}
                  {(beforeText || afterText) && (
                    <>
                      {' '}
                      · {beforeText ?? '—'} → {afterText ?? '—'}
                    </>
                  )}
                </div>
                {entry.reason && (
                  <div className="small" style={{ color: 'var(--sf-ink)' }}>
                    <strong>Gerekçe:</strong> {entry.reason}
                  </div>
                )}
              </article>
            );
          })}
        </div>
      )}
    </section>
  );
}
