import type { ReviewFilterKey, ReviewSubmission } from '../types/admin';
import {
  CASE_LABELS,
  MATCH_LABELS,
  PUBLICATION_LABELS,
  formatDateTime,
} from '../utils/statusLabels';

interface ReviewQueueProps {
  submissions: ReviewSubmission[];
  selectedId: string | null;
  filter: ReviewFilterKey;
  query: string;
  loading: boolean;
  onSelect: (id: string) => void;
  onFilterChange: (filter: ReviewFilterKey) => void;
  onQueryChange: (query: string) => void;
}

const FILTER_OPTIONS: Array<{ key: ReviewFilterKey; label: string }> = [
  { key: 'all', label: 'Tümü' },
  { key: 'review', label: 'İnceleme' },
  { key: 'awaiting_or_manual', label: 'Eşleşme' },
  { key: 'rephoto', label: 'Yeniden Fotoğraf' },
  { key: 'published', label: 'Yayımlandı' },
  { key: 'rejected', label: 'Reddedildi' },
  { key: 'resolved', label: 'Çözüldü' },
];

export function ReviewQueue({
  submissions,
  selectedId,
  filter,
  query,
  loading,
  onSelect,
  onFilterChange,
  onQueryChange,
}: ReviewQueueProps) {
  return (
    <aside className="card" aria-label="İnceleme listesi">
      <div className="toolbar-row">
        <h2 className="card-title" style={{ marginBottom: 0 }}>
          İnceleme Listesi ({submissions.length})
        </h2>
        <span className="badge badge-amber">MOCK VERİ</span>
      </div>

      <input
        type="search"
        className="input"
        aria-label="Başvuru ara"
        placeholder="Kod, konum, açıklama veya kayıt ara…"
        value={query}
        onChange={(e) => onQueryChange(e.target.value)}
      />

      <div className="filter-chips" role="group" aria-label="Durum filtresi">
        {FILTER_OPTIONS.map((option) => (
          <button
            key={option.key}
            type="button"
            className={`chip ${filter === option.key ? 'chip-active' : ''}`}
            onClick={() => onFilterChange(option.key)}
          >
            {option.label}
          </button>
        ))}
      </div>

      {loading ? (
        <p className="muted">Başvurular yükleniyor…</p>
      ) : submissions.length === 0 ? (
        <p className="muted">Bu filtreye uyan başvuru bulunamadı.</p>
      ) : (
        <div className="queue-list" role="list">
          {submissions.map((item) => {
            const pub = PUBLICATION_LABELS[item.publicationStatus];
            const match = MATCH_LABELS[item.matchStatus];
            const caseMeta = CASE_LABELS[item.caseStatus];
            const isSelected = item.id === selectedId;

            return (
              <button
                key={item.id}
                type="button"
                role="listitem"
                className={`queue-item ${isSelected ? 'queue-item-active' : ''}`}
                aria-current={isSelected ? 'true' : undefined}
                onClick={() => onSelect(item.id)}
              >
                <div className="queue-item-head">
                  <span className="queue-code">{item.code}</span>
                  <span className={`badge badge-${pub.tone}`}>{pub.label}</span>
                </div>

                <div className="small" style={{ marginBottom: 6, color: 'var(--sf-ink)' }}>
                  {item.location.addressLabel}
                </div>

                <div className="muted small" style={{ marginBottom: 8 }}>
                  {item.reviewReason}
                </div>

                <div className="badge-row">
                  <span className={`badge badge-${match.tone}`}>{match.label}</span>
                  {item.caseStatus === 'Resolved' && (
                    <span className={`badge badge-${caseMeta.tone}`}>{caseMeta.label}</span>
                  )}
                  {item.rephotoRequested && (
                    <span className="badge badge-amber">Yeniden Fotoğraf</span>
                  )}
                  {item.mediaVersions.length > 1 && (
                    <span className="badge badge-neutral">v{item.activeMediaVersion}</span>
                  )}
                </div>

                <div className="muted small" style={{ marginTop: 6 }}>
                  {formatDateTime(item.updatedAt)} · {item.ownerLabel}
                </div>
              </button>
            );
          })}
        </div>
      )}
    </aside>
  );
}
