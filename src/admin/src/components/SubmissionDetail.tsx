import type { AdminDecisionPayload, ReviewSubmission } from '../types/admin';
import {
  CASE_LABELS,
  MATCH_LABELS,
  PROCESSING_LABELS,
  PUBLICATION_LABELS,
  formatDateTime,
} from '../utils/statusLabels';
import { AuditHistory } from './AuditHistory';
import { DecisionPanel } from './DecisionPanel';
import { LocationCard } from './LocationCard';
import { MediaInspector } from './MediaInspector';

interface SubmissionDetailProps {
  submission: ReviewSubmission;
  onSubmitDecision: (payload: AdminDecisionPayload) => Promise<void>;
}

export function SubmissionDetail({ submission, onSubmitDecision }: SubmissionDetailProps) {
  const proc = PROCESSING_LABELS[submission.processingStatus];
  const pub = PUBLICATION_LABELS[submission.publicationStatus];
  const match = MATCH_LABELS[submission.matchStatus];
  const caseMeta = CASE_LABELS[submission.caseStatus];

  return (
    <div className="detail-stack" aria-label="Başvuru detayı">
      <section className="card">
        <div className="toolbar-row">
          <div>
            <h2 className="brand-title" style={{ fontSize: 19 }}>
              {submission.code}
            </h2>
            <p className="muted small" style={{ margin: '2px 0 0' }}>
              Gönderen: {submission.ownerLabel} · Oluşturma: {formatDateTime(submission.createdAt)}{' '}
              · Güncelleme: {formatDateTime(submission.updatedAt)}
            </p>
          </div>

          <div className="badge-row">
            <span className={`badge badge-${proc.tone}`}>{proc.label}</span>
            <span className={`badge badge-${pub.tone}`}>{pub.label}</span>
            <span className={`badge badge-${match.tone}`}>{match.label}</span>
            <span className={`badge badge-${caseMeta.tone}`}>{caseMeta.label}</span>
            {submission.linkedRoadIssueCode && (
              <span className="badge badge-blue">Bağlı: {submission.linkedRoadIssueCode}</span>
            )}
          </div>
        </div>

        <p style={{ margin: '8px 0 6px', color: 'var(--sf-ink)' }}>{submission.description}</p>
        <p className="muted small" style={{ margin: 0 }}>
          <strong>İnceleme nedeni:</strong> {submission.reviewReason}
        </p>
      </section>

      <div className="detail-grid-2">
        <MediaInspector key={submission.id} submission={submission} />
        <LocationCard submission={submission} />
      </div>

      <DecisionPanel
        key={`${submission.id}-${submission.updatedAt}`}
        submission={submission}
        onSubmitDecision={onSubmitDecision}
      />

      <AuditHistory entries={submission.auditLog} />
    </div>
  );
}
