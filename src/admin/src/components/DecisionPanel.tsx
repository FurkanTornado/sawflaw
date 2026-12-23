import { useState, type FormEvent } from 'react';
import type { AdminDecisionPayload, ReviewSubmission } from '../types/admin';

type DecisionActionTab =
  | 'approve'
  | 'reject'
  | 'request_rephoto'
  | 'link_or_unlink'
  | 'adjust_location'
  | 'resolve_issue';

interface DecisionPanelProps {
  submission: ReviewSubmission;
  onSubmitDecision: (payload: AdminDecisionPayload) => Promise<void>;
}

const ACTION_TABS: Array<{ key: DecisionActionTab; label: string }> = [
  { key: 'approve', label: 'Onayla' },
  { key: 'reject', label: 'Reddet' },
  { key: 'request_rephoto', label: 'Yeniden Fotoğraf' },
  { key: 'link_or_unlink', label: 'Bağla / Ayır' },
  { key: 'adjust_location', label: 'Konum Düzelt' },
  { key: 'resolve_issue', label: 'Çözüldü' },
];

export function DecisionPanel({ submission, onSubmitDecision }: DecisionPanelProps) {
  const activeMedia = submission.mediaVersions.find(
    (media) => media.version === submission.activeMediaVersion,
  );
  const approvalBlockedReason = !activeMedia?.detections.length
    ? 'Onay verilemez: etkin medya sürümünde tespit bulunamadı.'
    : !activeMedia.cropDataUrl.trim()
      ? 'Onay verilemez: etkin medya sürümünde esas kırpım bulunamadı.'
      : null;
  const [activeTab, setActiveTab] = useState<DecisionActionTab>('approve');
  const [reason, setReason] = useState('');
  const [privacyVerified, setPrivacyVerified] = useState(false);
  const [linkMode, setLinkMode] = useState<'link' | 'unlink'>(
    submission.linkedRoadIssueId ? 'unlink' : 'link',
  );
  const [targetIssueId, setTargetIssueId] = useState(
    submission.candidates[0]?.roadIssueId ?? 'iss-108',
  );
  const [latitude, setLatitude] = useState(String(submission.location.pinLatitude));
  const [longitude, setLongitude] = useState(String(submission.location.pinLongitude));
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [success, setSuccess] = useState<string | null>(null);

  function handleTabChange(tab: DecisionActionTab) {
    setActiveTab(tab);
    setError(null);
    setSuccess(null);
  }

  async function handleSubmit(event: FormEvent) {
    event.preventDefault();
    setError(null);
    setSuccess(null);

    const trimmedReason = reason.trim();
    if (!trimmedReason) {
      setError('Karar gerekçesi zorunludur. İşlem audit kaydına gerekçesiz yazılamaz.');
      return;
    }

    let payload: AdminDecisionPayload;
    switch (activeTab) {
      case 'approve':
        if (!privacyVerified) {
          setError(
            'Onay vermeden önce kırpımda yüz ve plaka bulunmadığını işaretlemeniz gerekir (ADR-009).',
          );
          return;
        }
        payload = { type: 'approve', reason: trimmedReason, privacyVerified: true };
        break;

      case 'reject':
        payload = { type: 'reject', reason: trimmedReason };
        break;

      case 'request_rephoto':
        payload = { type: 'request_rephoto', reason: trimmedReason };
        break;

      case 'link_or_unlink':
        if (linkMode === 'unlink') {
          payload = { type: 'unlink_issue', reason: trimmedReason };
        } else {
          if (!targetIssueId.trim()) {
            setError('Bağlanacak hedef RoadIssue kimliği girilmelidir.');
            return;
          }
          payload = {
            type: 'link_issue',
            reason: trimmedReason,
            targetRoadIssueId: targetIssueId.trim(),
          };
        }
        break;

      case 'adjust_location': {
        const parsedLat = Number(latitude);
        const parsedLon = Number(longitude);
        if (
          !Number.isFinite(parsedLat) ||
          parsedLat < -90 ||
          parsedLat > 90 ||
          !Number.isFinite(parsedLon) ||
          parsedLon < -180 ||
          parsedLon > 180
        ) {
          setError('Geçerli enlem (-90..90) ve boylam (-180..180) koordinatları giriniz.');
          return;
        }
        payload = {
          type: 'adjust_location',
          reason: trimmedReason,
          latitude: parsedLat,
          longitude: parsedLon,
        };
        break;
      }

      case 'resolve_issue':
        payload = { type: 'resolve_issue', reason: trimmedReason };
        break;
    }

    setSubmitting(true);
    try {
      await onSubmitDecision(payload);
      setReason('');
      setPrivacyVerified(false);
      setSuccess(
        'İşlem mock istemcide uygulandı ve yerel audit geçmişine eklendi. Gerçek backend yazımı G08/G09 API sonrası bağlanacaktır.',
      );
    } catch (err) {
      setError(err instanceof Error ? err.message : 'İşlem uygulanamadı.');
    } finally {
      setSubmitting(false);
    }
  }

  return (
    <section className="card" aria-label="Yönetici karar işlemleri">
      <div className="toolbar-row">
        <h3 className="card-title" style={{ marginBottom: 0 }}>
          Yönetici Kararı
        </h3>
        <span className="badge badge-amber">MOCK YAZIM</span>
      </div>

      <div className="action-tabs" role="tablist" aria-label="Karar türü">
        {ACTION_TABS.map((tab) => (
          <button
            key={tab.key}
            type="button"
            role="tab"
            aria-selected={activeTab === tab.key}
            className={`chip ${activeTab === tab.key ? 'chip-active' : ''}`}
            onClick={() => handleTabChange(tab.key)}
          >
            {tab.label}
          </button>
        ))}
      </div>

      {error && (
        <div className="alert alert-error" role="alert">
          {error}
        </div>
      )}

      {success && (
        <div className="alert alert-success" role="status">
          {success}
        </div>
      )}

      <form onSubmit={handleSubmit} noValidate>
        {activeTab === 'approve' && (
          <>
            <div className="alert alert-amber">
              <strong>ADR-009 Gizlilik Hatırlatması (Yüz ve Plaka Kontrolü):</strong> Hiçbir
              kırpım yönetici onayı olmadan kamuya veya başka kullanıcıya gösterilmez. Onaylamadan
              önce kırpımda <strong>yüz, plaka veya kişisel veri</strong> bulunmadığını kontrol
              edin. Gerçek yayında aday listesi ADR-006 kilidi altında yeniden doğrulanır.
            </div>

            {approvalBlockedReason && (
              <div className="alert alert-error" role="alert">
                {approvalBlockedReason}
              </div>
            )}

            <label className="checkbox-row">
              <input
                type="checkbox"
                checked={privacyVerified}
                onChange={(e) => setPrivacyVerified(e.target.checked)}
              />
              <span>
                Kırpımı inceledim; yüz, plaka veya kişisel veri bulunmadığını doğruluyorum.
              </span>
            </label>
          </>
        )}

        {activeTab === 'request_rephoto' && (
          <div className="alert alert-info">
            Yeniden fotoğraf talebi aynı <code>Submission</code> kaydında kalır, önceki medya
            korunur (K08 / AC-11) ve kullanıcıya uygulama içi bildirim kutusundan iletilir.
          </div>
        )}

        {activeTab === 'link_or_unlink' && (
          <div style={{ marginBottom: 14 }}>
            <div className="alert alert-info">
              Bağlama ve ayırma işlemleri denetimli insan kararıdır; otomatik birleştirme yoktur.
              {submission.linkedRoadIssueCode && (
                <>
                  {' '}
                  Şu an bağlı kayıt: <strong>{submission.linkedRoadIssueCode}</strong>.
                </>
              )}
            </div>

            <div className="badge-row" style={{ marginBottom: 12 }}>
              <button
                type="button"
                className={`chip ${linkMode === 'link' ? 'chip-active' : ''}`}
                onClick={() => setLinkMode('link')}
              >
                Mevcut Kayda Bağla
              </button>
              <button
                type="button"
                className={`chip ${linkMode === 'unlink' ? 'chip-active' : ''}`}
                onClick={() => setLinkMode('unlink')}
                disabled={!submission.linkedRoadIssueId}
              >
                Kayıttan Ayır
              </button>
            </div>

            {linkMode === 'link' && (
              <div className="field">
                <label htmlFor="target-issue-id">Hedef RoadIssue Kimliği</label>
                {submission.candidates.length > 0 ? (
                  <select
                    id="target-issue-id"
                    className="select"
                    value={targetIssueId}
                    onChange={(e) => setTargetIssueId(e.target.value)}
                  >
                    {submission.candidates.map((c) => (
                      <option key={c.roadIssueId} value={c.roadIssueId}>
                        {c.code} — {c.title} ({c.distanceMeters} m)
                      </option>
                    ))}
                  </select>
                ) : (
                  <input
                    id="target-issue-id"
                    type="text"
                    className="input"
                    placeholder="Örn: iss-108"
                    value={targetIssueId}
                    onChange={(e) => setTargetIssueId(e.target.value)}
                  />
                )}
              </div>
            )}
          </div>
        )}

        {activeTab === 'adjust_location' && (
          <div className="kv-grid" style={{ marginBottom: 14 }}>
            <div className="field" style={{ marginBottom: 0 }}>
              <label htmlFor="adjust-lat">Yeni Enlem (Latitude)</label>
              <input
                id="adjust-lat"
                type="number"
                step="0.00001"
                className="input"
                value={latitude}
                onChange={(e) => setLatitude(e.target.value)}
              />
            </div>
            <div className="field" style={{ marginBottom: 0 }}>
              <label htmlFor="adjust-lon">Yeni Boylam (Longitude)</label>
              <input
                id="adjust-lon"
                type="number"
                step="0.00001"
                className="input"
                value={longitude}
                onChange={(e) => setLongitude(e.target.value)}
              />
            </div>
          </div>
        )}

        {activeTab === 'resolve_issue' && (
          <div className="alert alert-info">
            Çözülen kayıt geçmişte saklanır ve yeni eşleşme adayı olarak sunulmaz. Aynı noktada
            yeniden çukur oluşursa yeni kayıt açılır (K07 / AC-12).
          </div>
        )}

        <div className="field">
          <label htmlFor="decision-reason">Karar Gerekçesi (Zorunlu · Audit kaydı)</label>
          <textarea
            id="decision-reason"
            className="textarea"
            placeholder="Kararınızın kısa ve net gerekçesini yazınız…"
            value={reason}
            onChange={(e) => setReason(e.target.value)}
            required
          />
        </div>

        <button
          type="submit"
          className={`btn ${
            activeTab === 'approve'
              ? 'btn-success'
              : activeTab === 'reject'
                ? 'btn-danger'
                : 'btn-primary'
          }`}
          disabled={submitting || (activeTab === 'approve' && approvalBlockedReason !== null)}
        >
          {activeTab === 'approve' && 'Onayla ve Yayımla'}
          {activeTab === 'reject' && 'Başvuruyu Reddet'}
          {activeTab === 'request_rephoto' && 'Yeniden Fotoğraf İste'}
          {activeTab === 'link_or_unlink' &&
            (linkMode === 'unlink' ? 'Mevcut Kayıttan Ayır' : 'Seçili Kayda Bağla')}
          {activeTab === 'adjust_location' && 'Konumu Güncelle'}
          {activeTab === 'resolve_issue' && 'Çözüldü Olarak İşaretle'}
        </button>
      </form>
    </section>
  );
}
