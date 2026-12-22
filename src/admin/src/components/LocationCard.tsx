import type { ReviewSubmission } from '../types/admin';
import { CASE_LABELS, formatCoords, formatDateTime } from '../utils/statusLabels';

interface LocationCardProps {
  submission: ReviewSubmission;
}

export function LocationCard({ submission }: LocationCardProps) {
  const { location, candidates } = submission;

  const sourceLabel =
    location.source === 'gps'
      ? 'Cihaz GPS'
      : location.source === 'gallery_pin'
        ? 'Galeri + Elle Pin'
        : 'Kullanıcı Pini';

  return (
    <section className="card" aria-label="Konum ve yakın adaylar">
      <h3 className="card-title">Konum ve Yakın Adaylar</h3>

      <div className="mini-map" aria-label="Şematik konum önizlemesi">
        <svg viewBox="0 0 360 170" width="100%" height="100%">
          <rect width="360" height="170" fill="#EAF0EE" />
          <path d="M 0 58 L 360 44" stroke="#D1DFE3" strokeWidth="14" />
          <path d="M 110 0 L 145 170" stroke="#D1DFE3" strokeWidth="10" />
          <path d="M 245 0 L 220 170" stroke="#D1DFE3" strokeWidth="8" />

          {/* GPS accuracy ring */}
          <circle cx="176" cy="88" r="24" fill="#176BF2" opacity="0.14" />
          {/* GPS point */}
          <circle cx="176" cy="88" r="5" fill="#176BF2" />
          {/* Pin point */}
          <circle cx="192" cy="80" r="6" fill="#13243F" stroke="#FFFFFF" strokeWidth="2" />

          {candidates.slice(0, 3).map((candidate, index) => {
            const cx = 235 + index * 32;
            const cy = 62 + index * 26;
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
                  {candidate.code}
                </text>
              </g>
            );
          })}

          <text x="12" y="156" fontSize="10.5" fill="#63738B" fontFamily="Inter, sans-serif">
            Mavi: GPS · Lacivert: Pin · Yeşil: Aktif Aday (şematik)
          </text>
        </svg>
      </div>

      <div className="kv-grid">
        <div>
          <span className="kv-label">Adres / Bölge</span>
          <span className="kv-value">{location.addressLabel}</span>
        </div>
        <div>
          <span className="kv-label">Konum Kaynağı</span>
          <span className="kv-value">{sourceLabel}</span>
        </div>
        <div>
          <span className="kv-label">GPS Koordinatı</span>
          <span className="kv-value">{formatCoords(location.gpsLatitude, location.gpsLongitude)}</span>
        </div>
        <div>
          <span className="kv-label">Düzeltilmiş Pin</span>
          <span className="kv-value">{formatCoords(location.pinLatitude, location.pinLongitude)}</span>
        </div>
        <div>
          <span className="kv-label">GPS Doğruluğu</span>
          <span className="kv-value">±{location.accuracyMeters.toFixed(1)} m</span>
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
              const status = CASE_LABELS[candidate.caseStatus];
              return (
                <div key={candidate.roadIssueId} className="audit-item">
                  <div className="audit-head">
                    <strong>
                      {candidate.code} · {candidate.title}
                    </strong>
                    <span className={`badge badge-${status.tone}`}>{status.label}</span>
                  </div>
                  <div className="small muted">
                    Mesafe: {candidate.distanceMeters} m · Görsel skor:{' '}
                    {Math.round(candidate.visualScore * 100)}% · Doğrulayan kullanıcı:{' '}
                    {candidate.confirmingUsers}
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
