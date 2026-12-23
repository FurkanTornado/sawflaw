export type ProcessingStatus = 'Queued' | 'Processing' | 'Succeeded' | 'Failed';
export type PublicationStatus = 'Pending' | 'Review' | 'Published' | 'Rejected';
export type MatchStatus =
  | 'NotChecked'
  | 'NoCandidate'
  | 'CandidateFound'
  | 'AwaitingUser'
  | 'LinkedExisting'
  | 'ConfirmedDifferent'
  | 'ManualReview';
export type CaseStatus = 'New' | 'Investigating' | 'Resolved' | 'Archived';
export type LocationSource = 'gps' | 'exif' | 'pin';

export type ReviewFilterKey =
  | 'all'
  | 'review'
  | 'awaiting_or_manual'
  | 'rephoto'
  | 'published'
  | 'rejected'
  | 'resolved';

export interface ReviewListQuery {
  filter: ReviewFilterKey;
  search: string;
  page: number;
  pageSize: number;
}

export interface ReviewListItem {
  id: string;
  processingStatus: ProcessingStatus;
  publicationStatus: PublicationStatus;
  matchStatus: MatchStatus;
  activeMediaVersion: number;
  rephotoRequested: boolean;
  linkedRoadIssueId: string | null;
  createdAt: string;
  updatedAt: string;
  latitude: number | null;
  longitude: number | null;
  caseStatus: CaseStatus;
  ownerEmail: string;
}

export interface ReviewListPage {
  total: number;
  page: number;
  pageSize: number;
  items: ReviewListItem[];
}

export interface DetectionBox {
  id: string;
  detectionIndex: number;
  confidence: number;
  /** Pixel coordinates in orientation-corrected image space */
  x: number;
  y: number;
  width: number;
  height: number;
  isPrimary: boolean;
}

export interface MediaAnalysisRun {
  id: string;
  status: ProcessingStatus;
  modelVersion: string | null;
  detections: DetectionBox[];
}

export interface MediaVersion {
  version: number;
  mediaAssetId: string;
  uploadedAt: string;
  width: number | null;
  height: number | null;
  imageUrl: string;
  cropUrl: string | null;
  analyses: MediaAnalysisRun[];
}

export interface SubmissionLocation {
  latitude: number | null;
  longitude: number | null;
  source: LocationSource | null;
  accuracyMeters: number | null;
  measuredAt: string | null;
}

export interface NearbyCandidate {
  roadIssueId: string;
  version: number;
  status: CaseStatus;
  latitude: number;
  longitude: number;
  distanceMeters: number;
  visualScore: number | null;
}

export interface AuditEntry {
  id: string;
  timestamp: string;
  actorEmail: string | null;
  action: string;
  reason: string | null;
  before: Record<string, unknown> | null;
  after: Record<string, unknown> | null;
}

export interface ReviewSubmissionDetail {
  id: string;
  ownerUserId: string;
  ownerEmail: string;
  createdAt: string;
  updatedAt: string;
  processingStatus: ProcessingStatus;
  publicationStatus: PublicationStatus;
  matchStatus: MatchStatus;
  activeMediaVersion: number;
  rephotoRequested: boolean;
  linkedRoadIssueId: string | null;
  candidateListVersion: number;
  /** Enriched from list response when detail endpoint omits RoadIssue status */
  caseStatus?: CaseStatus | null;
  location: SubmissionLocation;
  mediaVersions: MediaVersion[];
  candidates: NearbyCandidate[];
  auditLog: AuditEntry[];
}

export type AdminDecisionPayload =
  | { type: 'approve'; reason: string; privacyVerified: true; mediaVersion: number }
  | { type: 'reject'; reason: string }
  | { type: 'request_rephoto'; reason: string }
  | {
      type: 'link_issue';
      reason: string;
      targetRoadIssueId: string;
      candidateListVersion: number;
    }
  | { type: 'unlink_issue'; reason: string }
  | { type: 'adjust_location'; reason: string; latitude: number; longitude: number }
  | { type: 'resolve_issue'; reason: string; roadIssueId: string };

export interface ApproveResponse {
  submissionId: string;
  roadIssueId: string | null;
  reportId: string | null;
  cropAssetId: string | null;
  cropUrl: string | null;
  publicationStatus: PublicationStatus;
  matchStatus: MatchStatus;
  replayed: boolean;
}

export interface ReviewDecisionResponse {
  submissionId: string;
  action: string;
}

export interface ResolveIssueResponse {
  roadIssueId: string;
  status: CaseStatus;
}

export interface DecisionExecutionResult {
  action: AdminDecisionPayload['type'];
  roadIssueId?: string | null;
  reportId?: string | null;
  replayed?: boolean;
}

export interface AdminSession {
  accessToken: string | null;
  email: string;
  roles: string[];
  expiresAt: string;
  mode: 'api' | 'mock';
}
