import type { ReviewSubmissionDetail } from '../types/admin';
import {
  CASE_LABELS,
  formatCoords,
  formatDateTime,
  formatLocationSource,
  shortId,
} from '../utils/statusLabels';

interface LocationCardProps {
  submission: ReviewSubmissionDetail;
}

export function LocationCard({ submission }: LocationCardProps) {
  const { location, candidates } = submission;
  const hasCoordinates = location.latitude !== null && location.longitude !== null;

  return (
    <section className="card" aria-label="Konum ve yakın adaylar">
      <div className="toolbar-row">
        <h3 className="card-title" style={{ marginBottom: 0 }}>
          Konum ve Yakın Adaylar
        </h3>
        {submission.candidateListVersion > 0 && (
          <span className="badge badge-neutral">
            Aday Sürümü: v{submission.candidateListVersion}
          </span>
        )}
      </div>

      <div className="mini-map" aria-label="Şematik konum önizlemesi">
        <svg viewBox="0 0 360 170" width="100%" height="100%">
          <rect width="360" height="170" fill="#EAF0EE" />
          <path d="M 0 58 L 360 44" stroke="#D1DFE3" strokeWidth="14" />
          <path d="M 110 0 L 145 170" stroke="#D1DFE3" strokeWidth="10" />
          <path d="M 245 0 L 220 170" stroke="#D1DFE3" strokeWidth="8" />

          {hasCoordinates ? (
            <>
              <circle cx="176" cy="84" r="24" fill="#176BF2" opacity="0.14" />
              <circle cx="176" cy="84" r="6" fill="#13243F" stroke="#FFFFFF" strokeWidth="2" />

              {candidates.slice(0, 3).map((candidate, index) => {
                const cx = 232 + index * 34;
                const cy = 58 + index * 26;
                return (
                  <g key={candidate.roadIssueId}>
                    <circle cx={cx} cy={cy} r="6" fill="#0D956A" stroke="#FFFFFF" strokeWidth="2" />
                    <text
                      x={cx + 9}
                      y={cy + 4}
                      fontSize="10"
                      fontWeight="600"
                      fill="#13243F"
                      fontFamily="Inter, sans-serif"
                    >
                      {shortId(candidate.roadIssueId)}
                    </text>
                  </g>
                );
              })}

              <text x="12" y="156" fontSize="10.5" fill="#63738B" fontFamily="Inter, sans-serif">
                Lacivert: Başvuru konumu · Yeşil: Aktif Aday (şematik)
              </text>
            </>
          ) : (
            <text
              x="180"
              y="90"
              textAnchor="middle"
              fontSize="12"
              fill="#63738B"
              fontFamily="Inter, sans-serif"
            >
              Başvuruda konum koordinatı bulunmuyor
            </text>
          )}
        </svg>
      </div>

      <div className="kv-grid">
        <div>
          <span className="kv-label">Koordinat</span>
          <span className="kv-value">{formatCoords(location.latitude, location.longitude)}</span>
        </div>
        <div>
          <span className="kv-label">Konum Kaynağı</span>
          <span className="kv-value">{formatLocationSource(location.source)}</span>
        </div>
        <div>
          <span className="kv-label">GPS Doğruluğu</span>
          <span className="kv-value">
            {location.accuracyMeters !== null
              ? `±${location.accuracyMeters.toFixed(1)} m`
              : 'Belirtilmedi'}
          </span>
        </div>
        <div>
          <span className="kv-label">Ölçüm Zamanı</span>
          <span className="kv-value">{formatDateTime(location.measuredAt)}</span>
        </div>
      </div>

      <hr className="divider" />

      <div>
        <div className="small" style={{ fontWeight: 700, marginBottom: 8 }}>
          Yakın Aktif Adaylar (en fazla 3 · K02)
        </div>
        {candidates.length === 0 ? (
          <p className="muted small" style={{ margin: 0 }}>
            Yakın aktif RoadIssue adayı bulunmuyor.
          </p>
        ) : (
          <div className="audit-list">
            {candidates.slice(0, 3).map((candidate) => {
              const status = CASE_LABELS[candidate.status];
              return (
                <div key={candidate.roadIssueId} className="audit-item">
                  <div className="audit-head">
                    <strong>
                      ISS-{shortId(candidate.roadIssueId)} · v{candidate.version}
                    </strong>
                    <span className={`badge badge-${status.tone}`}>{status.label}</span>
                  </div>
                  <div className="small muted">
                    Mesafe: {candidate.distanceMeters.toFixed(1)} m · Görsel skor:{' '}
                    {candidate.visualScore !== null
                      ? `${Math.round(candidate.visualScore * 100)}%`
                      : 'Hesaplanmadı'}
                  </div>
                  <div className="mono-id" style={{ marginTop: 4 }}>
                    {candidate.roadIssueId} · {formatCoords(candidate.latitude, candidate.longitude)}
                  </div>
                </div>
              );
            })}
          </div>
        )}
      </div>
    </section>
  );
}
