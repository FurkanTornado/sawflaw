import { useEffect, useState } from 'react';
import { AdminApiError, isAbortError } from '../api/errors';
import type { ReviewSubmissionDetail } from '../types/admin';
import {
  PROCESSING_LABELS,
  formatDateTime,
  getLatestAnalysis,
  shortId,
} from '../utils/statusLabels';

interface MediaInspectorProps {
  submission: ReviewSubmissionDetail;
  fetchMediaUrl: (url: string, signal?: AbortSignal) => Promise<string>;
  onAuthError?: (error: AdminApiError) => void;
}

type MediaLoadState =
  | { status: 'idle'; src: null; error: null }
  | { status: 'loading'; src: null; error: null }
  | { status: 'loaded'; src: string; error: null }
  | { status: 'error'; src: null; error: string };

function clampPercent(value: number): number {
  if (!Number.isFinite(value)) return 0;
  return Math.max(0, Math.min(100, value));
}

export function MediaInspector({
  submission,
  fetchMediaUrl,
  onAuthError,
}: MediaInspectorProps) {
  const [selectedVersion, setSelectedVersion] = useState<number>(submission.activeMediaVersion);
  const [viewMode, setViewMode] = useState<'raw' | 'crop'>('raw');
  const [showBoxes, setShowBoxes] = useState(true);
  const [reloadNonce, setReloadNonce] = useState(0);
  const [rawSize, setRawSize] = useState<{ url: string; width: number; height: number } | null>(
    null,
  );
  const [mediaState, setMediaState] = useState<MediaLoadState>({
    status: 'idle',
    src: null,
    error: null,
  });

  useEffect(() => {
    setSelectedVersion(submission.activeMediaVersion);
  }, [submission.id, submission.activeMediaVersion]);

  const currentMedia =
    submission.mediaVersions.find((m) => m.version === selectedVersion) ??
    submission.mediaVersions[submission.mediaVersions.length - 1];

  const targetUrl = currentMedia
    ? viewMode === 'raw'
      ? currentMedia.imageUrl
      : currentMedia.cropUrl
    : null;

  useEffect(() => {
    if (!targetUrl) {
      setMediaState({ status: 'idle', src: null, error: null });
      return;
    }

    const controller = new AbortController();
    let createdBlobUrl: string | null = null;

    setMediaState({ status: 'loading', src: null, error: null });

    fetchMediaUrl(targetUrl, controller.signal)
      .then((resolvedUrl) => {
        if (controller.signal.aborted) {
          if (resolvedUrl.startsWith('blob:')) {
            URL.revokeObjectURL(resolvedUrl);
          }
          return;
        }
        if (resolvedUrl.startsWith('blob:')) {
          createdBlobUrl = resolvedUrl;
        }
        setMediaState({ status: 'loaded', src: resolvedUrl, error: null });
      })
      .catch((error: unknown) => {
        if (controller.signal.aborted || isAbortError(error)) {
          return;
        }
        if (error instanceof AdminApiError && error.kind === 'unauthorized') {
          onAuthError?.(error);
          return;
        }
        setMediaState({
          status: 'error',
          src: null,
          error: error instanceof Error ? error.message : 'Görsel yüklenemedi.',
        });
      });

    return () => {
      controller.abort();
      if (createdBlobUrl) {
        URL.revokeObjectURL(createdBlobUrl);
      }
    };
  }, [targetUrl, fetchMediaUrl, onAuthError, reloadNonce]);

  if (!currentMedia) {
    return (
      <section className="card">
        <h3 className="card-title">Fotoğraf ve Tespit Kutuları</h3>
        <p className="muted">Bu başvuruya ait medya bulunamadı.</p>
      </section>
    );
  }

  const latestAnalysis = getLatestAnalysis(currentMedia);
  const detections = latestAnalysis?.detections ?? [];
  // Telefon fotoğrafı yan kaydedilip EXIF notuyla döndürülebilir. Tespit kutuları döndürülmüş görsele göredir;
  // kayıtlı genişlik/yükseklik ise döndürülmemiştir. Bu yüzden kutular tarayıcının gösterdiği ölçüyle çizilir.
  const shownSize = rawSize?.url === currentMedia.imageUrl ? rawSize : null;
  const imageWidth = shownSize?.width ?? currentMedia.width ?? null;
  const imageHeight = shownSize?.height ?? currentMedia.height ?? null;
  const canRenderBoxes =
    viewMode === 'raw' &&
    showBoxes &&
    mediaState.status === 'loaded' &&
    detections.length > 0 &&
    shownSize !== null &&
    imageWidth !== null &&
    imageWidth > 0 &&
    imageHeight !== null &&
    imageHeight > 0;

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
          <span className="small muted">Medya sürümleri (K08 — eski fotoğraf korunur):</span>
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
        {viewMode === 'crop' && !currentMedia.cropUrl ? (
          <div className="media-placeholder">
            <span>Bu medya sürümü için esas kırpım henüz üretilmedi.</span>
          </div>
        ) : mediaState.status === 'loading' || mediaState.status === 'idle' ? (
          <div className="media-placeholder">
            <span>Görsel yetkili istekle yükleniyor…</span>
          </div>
        ) : mediaState.status === 'error' ? (
          <div className="media-placeholder" role="alert">
            <span>{mediaState.error}</span>
            <button
              type="button"
              className="btn"
              onClick={() => setReloadNonce((prev) => prev + 1)}
            >
              Görseli Tekrar Yükle
            </button>
          </div>
        ) : (
          <>
            <img
              src={mediaState.src}
              alt={
                viewMode === 'raw'
                  ? `SUB-${shortId(submission.id)} ham görsel v${currentMedia.version}`
                  : `SUB-${shortId(submission.id)} esas tespit kırpımı v${currentMedia.version}`
              }
              onLoad={(event) => {
                const img = event.currentTarget;
                if (viewMode === 'raw' && img.naturalWidth > 0 && img.naturalHeight > 0) {
                  setRawSize({
                    url: currentMedia.imageUrl,
                    width: img.naturalWidth,
                    height: img.naturalHeight,
                  });
                }
              }}
            />

            {canRenderBoxes && (
              <div className="bbox-overlay" aria-label="AI tespit kutuları">
                {detections.map((box) => (
                  <div
                    key={box.id}
                    className={`bbox-rect ${box.isPrimary ? 'bbox-rect-primary' : ''}`}
                    style={{
                      left: `${clampPercent((box.x / imageWidth) * 100)}%`,
                      top: `${clampPercent((box.y / imageHeight) * 100)}%`,
                      width: `${clampPercent((box.width / imageWidth) * 100)}%`,
                      height: `${clampPercent((box.height / imageHeight) * 100)}%`,
                    }}
                  >
                    <span className="bbox-tag">
                      {box.isPrimary ? 'Esas · ' : ''}
                      D40 ({Math.round(box.confidence * 100)}%)
                    </span>
                  </div>
                ))}
              </div>
            )}
          </>
        )}
      </div>

      <div className="kv-grid" style={{ marginTop: 12 }}>
        <div>
          <span className="kv-label">Medya Sürümü</span>
          <span className="kv-value">
            v{currentMedia.version}
            {currentMedia.version === submission.activeMediaVersion ? ' (Aktif)' : ' (Arşiv)'}
          </span>
        </div>
        <div>
          <span className="kv-label">Yükleme Zamanı</span>
          <span className="kv-value">{formatDateTime(currentMedia.uploadedAt)}</span>
        </div>
        <div>
          <span className="kv-label">Analiz / Model</span>
          <span className="kv-value">
            {latestAnalysis
              ? `${PROCESSING_LABELS[latestAnalysis.status].label}${latestAnalysis.modelVersion ? ` · ${latestAnalysis.modelVersion}` : ''}`
              : 'Analiz kaydı yok'}
          </span>
        </div>
        <div>
          <span className="kv-label">Tespit Sayısı</span>
          <span className="kv-value">
            {detections.length === 0
              ? '0 tespit (otomatik ret yok)'
              : `${detections.length} tespit kutusu`}
          </span>
        </div>
        <div>
          <span className="kv-label">Görsel Boyutu</span>
          <span className="kv-value">
            {imageWidth && imageHeight ? `${imageWidth} × ${imageHeight} px` : 'Bilinmiyor'}
          </span>
        </div>
        <div>
          <span className="kv-label">Esas Kırpım</span>
          <span className="kv-value">
            {currentMedia.cropUrl ? 'Hazır (EXIF temiz · yetkili erişim)' : 'Henüz üretilmedi'}
          </span>
        </div>
      </div>
    </section>
  );
}
