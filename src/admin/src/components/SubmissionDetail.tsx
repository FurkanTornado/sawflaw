import type { AdminApiError } from '../api/errors';
import type {
  AdminDecisionPayload,
  DecisionExecutionResult,
  ReviewSubmissionDetail,
} from '../types/admin';
import {
  CASE_LABELS,
  MATCH_LABELS,
  PROCESSING_LABELS,
  PUBLICATION_LABELS,
  formatDateTime,
  shortId,
} from '../utils/statusLabels';
import { AuditHistory } from './AuditHistory';
import { DecisionPanel } from './DecisionPanel';
import { LocationCard } from './LocationCard';
import { MediaInspector } from './MediaInspector';

interface SubmissionDetailProps {
  submission: ReviewSubmissionDetail;
  isMock: boolean;
  fetchMediaUrl: (url: string, signal?: AbortSignal) => Promise<string>;
  onAuthError?: (error: AdminApiError) => void;
  onSubmitDecision: (
    payload: AdminDecisionPayload,
    idempotencyKey: string,
  ) => Promise<DecisionExecutionResult>;
}

export function SubmissionDetail({
  submission,
  isMock,
  fetchMediaUrl,
  onAuthError,
  onSubmitDecision,
}: SubmissionDetailProps) {
  const proc = PROCESSING_LABELS[submission.processingStatus];
  const pub = PUBLICATION_LABELS[submission.publicationStatus];
  const match = MATCH_LABELS[submission.matchStatus];
  const caseMeta = submission.caseStatus ? CASE_LABELS[submission.caseStatus] : null;

  return (
    <div className="detail-stack" aria-label="Başvuru detayı">
      <section className="card">
        <div className="toolbar-row">
          <div>
            <h2 className="brand-title" style={{ fontSize: 19 }}>
              SUB-{shortId(submission.id)}
            </h2>
            <div className="mono-id">{submission.id}</div>
            <p className="muted small" style={{ margin: '4px 0 0' }}>
              Gönderen: {submission.ownerEmail} · Oluşturma: {formatDateTime(submission.createdAt)}{' '}
              · Güncelleme: {formatDateTime(submission.updatedAt)}
            </p>
          </div>

          <div className="badge-row">
            <span className={`badge badge-${proc.tone}`}>{proc.label}</span>
            <span className={`badge badge-${pub.tone}`}>{pub.label}</span>
            <span className={`badge badge-${match.tone}`}>{match.label}</span>
            {caseMeta && <span className={`badge badge-${caseMeta.tone}`}>{caseMeta.label}</span>}
            {submission.rephotoRequested && (
              <span className="badge badge-amber">Yeniden Fotoğraf Bekleniyor</span>
            )}
            {submission.linkedRoadIssueId && (
              <span className="badge badge-blue">
                Bağlı: ISS-{shortId(submission.linkedRoadIssueId)}
              </span>
            )}
          </div>
        </div>
      </section>

      <div className="detail-grid-2">
        <MediaInspector
          key={submission.id}
          submission={submission}
          fetchMediaUrl={fetchMediaUrl}
          onAuthError={onAuthError}
        />
        <LocationCard submission={submission} />
      </div>

      <DecisionPanel
        key={submission.id}
        submission={submission}
        isMock={isMock}
        onSubmitDecision={onSubmitDecision}
      />

      <AuditHistory entries={submission.auditLog} isMock={isMock} />
    </div>
  );
}
