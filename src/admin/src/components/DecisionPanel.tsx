import { useEffect, useRef, useState, type FormEvent } from 'react';
import { generateIdempotencyKey } from '../api/adminClient';
import { AdminApiError } from '../api/errors';
import type {
  AdminDecisionPayload,
  DecisionExecutionResult,
  ReviewSubmissionDetail,
} from '../types/admin';
import { getLatestAnalysis, shortId } from '../utils/statusLabels';

type DecisionActionTab =
  | 'approve'
  | 'reject'
  | 'request_rephoto'
  | 'link_or_unlink'
  | 'adjust_location'
  | 'resolve_issue';

interface DecisionPanelProps {
  submission: ReviewSubmissionDetail;
  isMock: boolean;
  onSubmitDecision: (
    payload: AdminDecisionPayload,
    idempotencyKey: string,
  ) => Promise<DecisionExecutionResult>;
}

const ACTION_TABS: Array<{ key: DecisionActionTab; label: string }> = [
  { key: 'approve', label: 'Onayla' },
  { key: 'reject', label: 'Reddet' },
  { key: 'request_rephoto', label: 'Yeniden Fotoğraf' },
  { key: 'link_or_unlink', label: 'Bağla / Ayır' },
  { key: 'adjust_location', label: 'Konum Düzelt' },
  { key: 'resolve_issue', label: 'Çözüldü' },
];

export function DecisionPanel({
  submission,
  isMock,
  onSubmitDecision,
}: DecisionPanelProps) {
  const activeMedia = submission.mediaVersions.find(
    (media) => media.version === submission.activeMediaVersion,
  );
  const latestAnalysis = getLatestAnalysis(activeMedia);
  const hasPrimaryDetection =
    latestAnalysis?.detections.some((detection) => detection.isPrimary) ?? false;
  const hasCrop = Boolean(activeMedia?.cropUrl?.trim());
  const isLinkedExisting =
    submission.matchStatus === 'LinkedExisting' && submission.linkedRoadIssueId !== null;
  const hasLocation =
    submission.location.latitude !== null && submission.location.longitude !== null;

  let approvalBlockedReason: string | null = null;
  if (submission.publicationStatus === 'Published') {
    approvalBlockedReason = 'Bu başvuru zaten yayımlanmış.';
  } else if (submission.publicationStatus === 'Rejected') {
    approvalBlockedReason = 'Reddedilmiş bir başvuru onaylanamaz.';
  } else if (submission.processingStatus !== 'Succeeded') {
    approvalBlockedReason = 'Onay verilemez: analiz henüz başarıyla tamamlanmadı.';
  } else if (submission.matchStatus === 'AwaitingUser') {
    approvalBlockedReason = 'Onay verilemez: başvuru kullanıcı eşleşme kararını bekliyor.';
  } else if (!hasPrimaryDetection) {
    approvalBlockedReason = 'Onay verilemez: etkin medya sürümünde esas tespit bulunamadı.';
  } else if (!hasCrop) {
    approvalBlockedReason = 'Onay verilemez: etkin medya sürümünde esas kırpım bulunamadı.';
  } else if (!isLinkedExisting && !hasLocation) {
    approvalBlockedReason = 'Onay verilemez: başvurunun geçerli konum koordinatı bulunmuyor.';
  }

  const [activeTab, setActiveTab] = useState<DecisionActionTab>('approve');
  const [reason, setReason] = useState('');
  const [privacyVerified, setPrivacyVerified] = useState(false);
  const [linkMode, setLinkMode] = useState<'link' | 'unlink'>(
    submission.linkedRoadIssueId ? 'unlink' : 'link',
  );
  const [targetIssueId, setTargetIssueId] = useState(
    submission.candidates[0]?.roadIssueId ?? '',
  );
  const [latitude, setLatitude] = useState(
    submission.location.latitude !== null ? String(submission.location.latitude) : '',
  );
  const [longitude, setLongitude] = useState(
    submission.location.longitude !== null ? String(submission.location.longitude) : '',
  );
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [success, setSuccess] = useState<string | null>(null);

  const pendingIdempotencyRef = useRef<{ fingerprint: string; key: string } | null>(null);

  useEffect(() => {
    setLinkMode(submission.linkedRoadIssueId ? 'unlink' : 'link');
  }, [submission.linkedRoadIssueId]);

  useEffect(() => {
    setTargetIssueId((prev) => {
      if (prev && submission.candidates.some((c) => c.roadIssueId === prev)) {
        return prev;
      }
      return submission.candidates[0]?.roadIssueId ?? '';
    });
  }, [submission.candidates, submission.candidateListVersion]);

  useEffect(() => {
    setLatitude(submission.location.latitude !== null ? String(submission.location.latitude) : '');
    setLongitude(
      submission.location.longitude !== null ? String(submission.location.longitude) : '',
    );
  }, [submission.location.latitude, submission.location.longitude]);

  // Gizlilik onayı yalnız bakılan fotoğraf için geçerlidir (ADR-009).
  useEffect(() => {
    setPrivacyVerified(false);
  }, [submission.activeMediaVersion]);

  const showLinkedCreatorWarning =
    submission.caseStatus !== 'Resolved' &&
    submission.linkedRoadIssueId !== null &&
    (activeTab === 'reject' ||
      activeTab === 'request_rephoto' ||
      (activeTab === 'link_or_unlink' && linkMode === 'unlink'));

  const canLinkCandidate =
    submission.candidateListVersion > 0 && submission.candidates.length > 0 && Boolean(targetIssueId);

  const canResolve =
    submission.linkedRoadIssueId !== null && submission.caseStatus !== 'Resolved';

  const isHistoryLocked =
    submission.publicationStatus === 'Published' && submission.caseStatus === 'Resolved';

  const isSubmitDisabled =
    submitting ||
    isHistoryLocked ||
    (activeTab === 'approve' && approvalBlockedReason !== null) ||
    (activeTab === 'link_or_unlink' && linkMode === 'link' && !canLinkCandidate) ||
    (activeTab === 'link_or_unlink' && linkMode === 'unlink' && !submission.linkedRoadIssueId) ||
    (activeTab === 'resolve_issue' && !canResolve);

  function handleTabChange(tab: DecisionActionTab) {
    if (submitting) return;
    setActiveTab(tab);
    setError(null);
    setSuccess(null);
  }

  async function handleSubmit(event: FormEvent) {
    event.preventDefault();
    if (submitting) return;

    setError(null);
    setSuccess(null);

    const trimmedReason = reason.trim();
    if (!trimmedReason) {
      setError('Karar gerekçesi zorunludur. İşlem audit kaydına gerekçesiz yazılamaz.');
      return;
    }
    if (trimmedReason.length > 500) {
      setError('Karar gerekçesi en fazla 500 karakter olabilir.');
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
        payload = {
          type: 'approve',
          reason: trimmedReason,
          privacyVerified: true,
          mediaVersion: submission.activeMediaVersion,
        };
        break;

      case 'reject':
        payload = { type: 'reject', reason: trimmedReason };
        break;

      case 'request_rephoto':
        payload = { type: 'request_rephoto', reason: trimmedReason };
        break;

      case 'link_or_unlink':
        if (linkMode === 'unlink') {
          if (!submission.linkedRoadIssueId) {
            setError('Bu başvuru şu anda herhangi bir çukur kaydına bağlı değil.');
            return;
          }
          payload = { type: 'unlink_issue', reason: trimmedReason };
        } else {
          if (!targetIssueId.trim() || submission.candidateListVersion <= 0) {
            setError('Bağlama için güncel aday listesinden geçerli bir hedef kayıt seçilmelidir.');
            return;
          }
          payload = {
            type: 'link_issue',
            reason: trimmedReason,
            targetRoadIssueId: targetIssueId.trim(),
            candidateListVersion: submission.candidateListVersion,
          };
        }
        break;

      case 'adjust_location': {
        const parsedLat = Number(latitude);
        const parsedLon = Number(longitude);
        if (
          latitude.trim() === '' ||
          longitude.trim() === '' ||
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
        if (!submission.linkedRoadIssueId) {
          setError('Çözüldü işaretlemek için başvurunun bağlı bir RoadIssue kaydı olmalıdır.');
          return;
        }
        payload = {
          type: 'resolve_issue',
          reason: trimmedReason,
          roadIssueId: submission.linkedRoadIssueId,
        };
        break;
    }

    const fingerprint = JSON.stringify({ submissionId: submission.id, payload });
    let idempotencyKey: string;
    if (pendingIdempotencyRef.current?.fingerprint === fingerprint) {
      idempotencyKey = pendingIdempotencyRef.current.key;
    } else {
      idempotencyKey = generateIdempotencyKey();
      pendingIdempotencyRef.current = { fingerprint, key: idempotencyKey };
    }

    setSubmitting(true);
    try {
      await onSubmitDecision(payload, idempotencyKey);
      pendingIdempotencyRef.current = null;
      setReason('');
      setPrivacyVerified(false);
      setSuccess(
        isMock
          ? 'İşlem önizleme (mock) istemcisinde uygulandı ve yerel audit geçmişine eklendi.'
          : 'Karar sunucuya kaydedildi; liste ve başvuru detayı güncellendi.',
      );
    } catch (err) {
      if (err instanceof AdminApiError && err.kind === 'conflict') {
        pendingIdempotencyRef.current = null;
        setPrivacyVerified(false);
      }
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
        {isMock && <span className="badge badge-amber">ÖNİZLEME (MOCK)</span>}
      </div>

      <div className="action-tabs" role="tablist" aria-label="Karar türü">
        {ACTION_TABS.map((tab) => (
          <button
            key={tab.key}
            type="button"
            role="tab"
            aria-selected={activeTab === tab.key}
            className={`chip ${activeTab === tab.key ? 'chip-active' : ''}`}
            disabled={submitting}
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

      {isHistoryLocked && (
        <div className="alert alert-info" role="note">
          Bu başvurunun çukuru çözülmüş. Geçmiş kayıt korunduğu için yeni karar verilemez.
        </div>
      )}

      <form onSubmit={handleSubmit} noValidate>
        {activeTab === 'approve' && (
          <>
            <div className="alert alert-amber">
              <strong>ADR-009 Gizlilik Hatırlatması (Yüz ve Plaka Kontrolü):</strong> Hiçbir
              kırpım yönetici onayı olmadan kamuya veya başka kullanıcıya gösterilmez. Onaylamadan
              önce kırpımda <strong>yüz, plaka veya kişisel veri</strong> bulunmadığını kontrol
              edin. Yayın anında aday listesi ADR-006 kilidi altında yeniden doğrulanır.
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
                disabled={submitting || approvalBlockedReason !== null}
                onChange={(e) => setPrivacyVerified(e.target.checked)}
              />
              <span>
                Kırpımı inceledim; yüz, plaka veya kişisel veri bulunmadığını doğruluyorum.
              </span>
            </label>
          </>
        )}

        {showLinkedCreatorWarning && (
          <div className="alert alert-amber" role="note">
            <strong>Bağlı kayıt uyarısı:</strong> Bu başvuru bağlı olduğu çukuru ilk bildiren
            başvuruysa, bu işlem sonucunda çukur haritadan kalkar ve aynı kayda bağlı diğer
            başvurular incelemeye döner.
          </div>
        )}

        {activeTab === 'request_rephoto' && (
          <div className="alert alert-info">
            Yeniden fotoğraf talebi aynı <code>Submission</code> kaydında kalır, önceki medya
            korunur (K08 / AC-11) ve kullanıcıya uygulama içi bildirim kutusundan iletilir.
            {submission.rephotoRequested && (
              <>
                {' '}
                <strong>Not:</strong> Bu başvuru için hâlihazırda açık bir yeniden fotoğraf talebi
                bulunuyor.
              </>
            )}
          </div>
        )}

        {activeTab === 'link_or_unlink' && (
          <div style={{ marginBottom: 14 }}>
            <div className="alert alert-info">
              Bağlama ve ayırma işlemleri denetimli insan kararıdır; otomatik birleştirme yoktur.
              {submission.linkedRoadIssueId && (
                <>
                  {' '}
                  Şu an bağlı kayıt:{' '}
                  <strong>ISS-{shortId(submission.linkedRoadIssueId)}</strong>.
                </>
              )}
              {submission.candidateListVersion > 0 && (
                <>
                  {' '}
                  Gönderilecek aday listesi sürümü: <strong>v{submission.candidateListVersion}</strong>.
                </>
              )}
            </div>

            <div className="badge-row" style={{ marginBottom: 12 }}>
              <button
                type="button"
                className={`chip ${linkMode === 'link' ? 'chip-active' : ''}`}
                disabled={submitting}
                onClick={() => setLinkMode('link')}
              >
                Mevcut Kayda Bağla
              </button>
              <button
                type="button"
                className={`chip ${linkMode === 'unlink' ? 'chip-active' : ''}`}
                disabled={submitting || !submission.linkedRoadIssueId}
                onClick={() => setLinkMode('unlink')}
              >
                Kayıttan Ayır
              </button>
            </div>

            {linkMode === 'link' && (
              <div className="field">
                <label htmlFor="target-issue-id">Hedef RoadIssue Adayı</label>
                {submission.candidates.length > 0 && submission.candidateListVersion > 0 ? (
                  <select
                    id="target-issue-id"
                    className="select"
                    value={targetIssueId}
                    disabled={submitting}
                    onChange={(e) => setTargetIssueId(e.target.value)}
                  >
                    {submission.candidates.map((c) => (
                      <option key={c.roadIssueId} value={c.roadIssueId}>
                        ISS-{shortId(c.roadIssueId)} — v{c.version} ({c.distanceMeters.toFixed(1)} m)
                      </option>
                    ))}
                  </select>
                ) : (
                  <div className="alert alert-info" style={{ marginBottom: 0 }}>
                    Bu başvuru için güncel aday listesi bulunmuyor; mevcut bir kayda bağlama
                    yalnızca aktif aday listesi varken yapılabilir.
                  </div>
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
                disabled={submitting}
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
                disabled={submitting}
                onChange={(e) => setLongitude(e.target.value)}
              />
            </div>
          </div>
        )}

        {activeTab === 'resolve_issue' && (
          <div className="alert alert-info">
            Çözülen kayıt geçmişte saklanır ve yeni eşleşme adayı olarak sunulmaz. Aynı noktada
            yeniden çukur oluşursa yeni kayıt açılır (K07 / AC-12).
            {!submission.linkedRoadIssueId && (
              <>
                {' '}
                <strong>
                  Çözüldü işaretlenebilmesi için başvurunun bağlı bir çukur (RoadIssue) kaydı
                  olmalıdır.
                </strong>
              </>
            )}
            {submission.caseStatus === 'Resolved' && (
              <>
                {' '}
                <strong>Bağlı çukur kaydı zaten çözüldü olarak işaretlenmiş.</strong>
              </>
            )}
          </div>
        )}

        <div className="field">
          <label htmlFor="decision-reason">Karar Gerekçesi (Zorunlu · Audit kaydı)</label>
          <textarea
            id="decision-reason"
            className="textarea"
            placeholder="Kararınızın kısa ve net gerekçesini yazınız…"
            value={reason}
            disabled={submitting}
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
          disabled={isSubmitDisabled}
        >
          {submitting
            ? 'İşlem gönderiliyor…'
            : activeTab === 'approve'
              ? 'Onayla ve Yayımla'
              : activeTab === 'reject'
                ? 'Başvuruyu Reddet'
                : activeTab === 'request_rephoto'
                  ? 'Yeniden Fotoğraf İste'
                  : activeTab === 'link_or_unlink'
                    ? linkMode === 'unlink'
                      ? 'Mevcut Kayıttan Ayır'
                      : 'Seçili Kayda Bağla'
                    : activeTab === 'adjust_location'
                      ? 'Konumu Güncelle'
                      : 'Çözüldü Olarak İşaretle'}
        </button>
      </form>
    </section>
  );
}
