import { useState } from 'react';
import type { ReviewSubmission } from '../types/admin';
import { formatDateTime } from '../utils/statusLabels';

interface MediaInspectorProps {
  submission: ReviewSubmission;
}

export function MediaInspector({ submission }: MediaInspectorProps) {
  const [selectedVersion, setSelectedVersion] = useState<number>(submission.activeMediaVersion);
  const [viewMode, setViewMode] = useState<'raw' | 'crop'>('raw');
  const [showBoxes, setShowBoxes] = useState(true);

  const currentMedia =
    submission.mediaVersions.find((m) => m.version === selectedVersion) ??
    submission.mediaVersions[submission.mediaVersions.length - 1];

  if (!currentMedia) {
    return (
      <section className="card">
        <h3 className="card-title">Fotoğraf ve Tespit Kutuları</h3>
        <p className="muted">Bu başvuruya ait medya bulunamadı.</p>
      </section>
    );
  }

  return (
    <section className="card" aria-label="Fotoğraf ve tespit kutuları">
      <div className="toolbar-row">
        <h3 className="card-title" style={{ marginBottom: 0 }}>
          Fotoğraf ve Tespit Kutuları
        </h3>

        <div className="badge-row">
          <button
            type="button"
            className={`chip ${viewMode === 'raw' ? 'chip-active' : ''}`}
            onClick={() => setViewMode('raw')}
          >
            Ham Görsel (Yönetici Özel)
          </button>
          <button
            type="button"
            className={`chip ${viewMode === 'crop' ? 'chip-active' : ''}`}
            onClick={() => setViewMode('crop')}
          >
            Esas Kırpım (Kamu Adayı)
          </button>
          {viewMode === 'raw' && (
            <button
              type="button"
              className={`chip ${showBoxes ? 'chip-active' : ''}`}
              onClick={() => setShowBoxes((prev) => !prev)}
            >
              {showBoxes ? 'Kutuları Gizle' : 'Kutuları Göster'}
            </button>
          )}
        </div>
      </div>

      {submission.mediaVersions.length > 1 && (
        <div className="toolbar-row" style={{ marginBottom: 12 }}>
          <span className="small muted">
            Medya sürümleri (K08 — eski fotoğraf korunur):
          </span>
          <div className="badge-row">
            {submission.mediaVersions.map((media) => (
              <button
                key={media.version}
                type="button"
                className={`chip ${currentMedia.version === media.version ? 'chip-active' : ''}`}
                onClick={() => setSelectedVersion(media.version)}
              >
                v{media.version}
                {media.version === submission.activeMediaVersion ? ' (Aktif)' : ' (Arşiv)'}
              </button>
            ))}
          </div>
        </div>
      )}

      <div className="media-stage">
        <img
          src={viewMode === 'raw' ? currentMedia.imageDataUrl : currentMedia.cropDataUrl}
          alt={
            viewMode === 'raw'
              ? `${submission.code} ham sentetik görsel v${currentMedia.version}`
              : `${submission.code} esas tespit kırpım önizlemesi`
          }
        />

        {viewMode === 'raw' && showBoxes && currentMedia.detections.length > 0 && (
          <div className="bbox-overlay" aria-label="AI tespit kutuları">
            {currentMedia.detections.map((box) => (
              <div
                key={box.id}
                className={`bbox-rect ${box.isPrimary ? 'bbox-rect-primary' : ''}`}
                style={{
                  left: `${box.x * 100}%`,
                  top: `${box.y * 100}%`,
                  width: `${box.width * 100}%`,
                  height: `${box.height * 100}%`,
                }}
              >
                <span className="bbox-tag">
                  {box.isPrimary ? 'Esas · ' : ''}
                  {box.label} ({Math.round(box.confidence * 100)}%)
                </span>
              </div>
            ))}
          </div>
        )}
      </div>

      <div className="small muted" style={{ marginTop: 10 }}>
        {currentMedia.analysisNote}
      </div>

      <div className="kv-grid" style={{ marginTop: 12 }}>
        <div>
          <span className="kv-label">Kaynak / Sürüm</span>
          <span className="kv-value">
            {currentMedia.captureSource === 'camera' ? 'Kamera' : 'Galeri'} · v{currentMedia.version}
          </span>
        </div>
        <div>
          <span className="kv-label">Yükleme / EXIF</span>
          <span className="kv-value">
            {formatDateTime(currentMedia.uploadedAt)} ·{' '}
            {currentMedia.exifStripped ? 'EXIF temizlendi' : 'EXIF kontrol bekleniyor'}
          </span>
        </div>
        <div>
          <span className="kv-label">Tespit Sayısı</span>
          <span className="kv-value">
            {currentMedia.detections.length === 0
              ? '0 tespit (otomatik ret yok)'
              : `${currentMedia.detections.length} tespit kutusu`}
          </span>
        </div>
        <div>
          <span className="kv-label">Görsel Boyutu</span>
          <span className="kv-value">
            {currentMedia.imageWidth} × {currentMedia.imageHeight} px (sentetik)
          </span>
        </div>
      </div>
    </section>
  );
}
