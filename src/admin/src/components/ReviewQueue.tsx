import type { ReviewFilterKey, ReviewListItem } from '../types/admin';
import {
  CASE_LABELS,
  MATCH_LABELS,
  PUBLICATION_LABELS,
  formatCoords,
  formatDateTime,
  shortId,
} from '../utils/statusLabels';

interface ReviewQueueProps {
  items: ReviewListItem[];
  total: number;
  page: number;
  pageSize: number;
  selectedId: string | null;
  filter: ReviewFilterKey;
  search: string;
  loading: boolean;
  error: string | null;
  isMock: boolean;
  onSelect: (id: string) => void;
  onFilterChange: (filter: ReviewFilterKey) => void;
  onSearchChange: (search: string) => void;
  onPageChange: (page: number) => void;
  onRetry: () => void;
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
  items,
  total,
  page,
  pageSize,
  selectedId,
  filter,
  search,
  loading,
  error,
  isMock,
  onSelect,
  onFilterChange,
  onSearchChange,
  onPageChange,
  onRetry,
}: ReviewQueueProps) {
  const totalPages = Math.max(1, Math.ceil(total / pageSize));

  return (
    <aside className="card" aria-label="İnceleme listesi">
      <div className="toolbar-row">
        <h2 className="card-title" style={{ marginBottom: 0 }}>
          İnceleme Listesi ({total})
        </h2>
        {isMock && <span className="badge badge-amber">ÖNİZLEME (MOCK)</span>}
      </div>

      <input
        type="search"
        className="input"
        aria-label="Başvuru ara"
        placeholder="Başvuru kimliği veya e-posta ara…"
        value={search}
        onChange={(e) => onSearchChange(e.target.value)}
      />

      <div className="filter-chips" role="group" aria-label="Durum filtresi">
        {FILTER_OPTIONS.map((option) => (
          <button
            key={option.key}
            type="button"
            className={`chip ${filter === option.key ? 'chip-active' : ''}`}
            disabled={loading}
            onClick={() => onFilterChange(option.key)}
          >
            {option.label}
          </button>
        ))}
      </div>

      {error && (
        <div className="alert alert-error" role="alert">
          <div style={{ marginBottom: 8 }}>{error}</div>
          <button type="button" className="btn" onClick={onRetry} disabled={loading}>
            Yeniden Dene
          </button>
        </div>
      )}

      {loading ? (
        <p className="muted">Başvurular yükleniyor…</p>
      ) : items.length === 0 ? (
        <p className="muted">Bu filtreye uyan başvuru bulunamadı.</p>
      ) : (
        <div className="queue-list" role="list">
          {items.map((item) => {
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
                  <span className="queue-code">SUB-{shortId(item.id)}</span>
                  <span className={`badge badge-${pub.tone}`}>{pub.label}</span>
                </div>

                <div className="small" style={{ marginBottom: 4, color: 'var(--sf-ink)' }}>
                  {item.ownerEmail}
                </div>

                <div className="muted small" style={{ marginBottom: 8 }}>
                  {formatCoords(item.latitude, item.longitude)}
                </div>

                <div className="badge-row">
                  <span className={`badge badge-${match.tone}`}>{match.label}</span>
                  {(item.caseStatus === 'Resolved' || item.caseStatus === 'Archived') && (
                    <span className={`badge badge-${caseMeta.tone}`}>{caseMeta.label}</span>
                  )}
                  {item.rephotoRequested && (
                    <span className="badge badge-amber">Yeniden Fotoğraf</span>
                  )}
                  {item.linkedRoadIssueId && (
                    <span className="badge badge-blue">ISS-{shortId(item.linkedRoadIssueId)}</span>
                  )}
                  {item.activeMediaVersion > 1 && (
                    <span className="badge badge-neutral">v{item.activeMediaVersion}</span>
                  )}
                </div>

                <div className="muted small" style={{ marginTop: 6 }}>
                  {formatDateTime(item.updatedAt)}
                </div>
              </button>
            );
          })}
        </div>
      )}

      <div className="pagination-row" aria-label="Sayfalama">
        <button
          type="button"
          className="btn"
          disabled={loading || page <= 1}
          onClick={() => onPageChange(page - 1)}
        >
          Önceki
        </button>
        <span className="small muted">
          Sayfa {page} / {totalPages}
        </span>
        <button
          type="button"
          className="btn"
          disabled={loading || page >= totalPages}
          onClick={() => onPageChange(page + 1)}
        >
          Sonraki
        </button>
      </div>
    </aside>
  );
}
