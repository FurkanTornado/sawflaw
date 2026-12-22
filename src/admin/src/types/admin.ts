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

export type CaptureSource = 'camera' | 'gallery';

export interface DetectionBox {
  id: string;
  label: string;
  confidence: number;
  /** Normalized 0..1 coordinates in orientation-corrected image space */
  x: number;
  y: number;
  width: number;
  height: number;
  isPrimary: boolean;
}

export interface MediaVersion {
  version: number;
  mediaAssetId: string;
  uploadedAt: string;
  captureSource: CaptureSource;
  imageWidth: number;
  imageHeight: number;
  imageDataUrl: string;
  cropDataUrl: string;
  detections: DetectionBox[];
  analysisNote: string;
  exifStripped: boolean;
}

export interface LocationInfo {
  gpsLatitude: number;
  gpsLongitude: number;
  accuracyMeters: number;
  measuredAt: string;
  pinLatitude: number;
  pinLongitude: number;
  addressLabel: string;
  source: 'gps' | 'pin' | 'gallery_pin';
}

export interface NearbyCandidate {
  roadIssueId: string;
  code: string;
  title: string;
  distanceMeters: number;
  visualScore: number;
  confirmingUsers: number;
  latitude: number;
  longitude: number;
  caseStatus: CaseStatus;
}

export interface AuditEntry {
  id: string;
  timestamp: string;
  actorEmail: string;
  action: string;
  beforeSummary: string;
  afterSummary: string;
  reason: string;
  isMock: boolean;
}

export interface ReviewSubmission {
  id: string;
  code: string;
  ownerLabel: string;
  createdAt: string;
  updatedAt: string;
  description: string;
  reviewReason: string;
  processingStatus: ProcessingStatus;
  publicationStatus: PublicationStatus;
  matchStatus: MatchStatus;
  caseStatus: CaseStatus;
  activeMediaVersion: number;
  rephotoRequested: boolean;
  linkedRoadIssueId: string | null;
  linkedRoadIssueCode: string | null;
  mediaVersions: MediaVersion[];
  location: LocationInfo;
  candidates: NearbyCandidate[];
  auditLog: AuditEntry[];
}

export type ReviewFilterKey =
  | 'all'
  | 'review'
  | 'awaiting_or_manual'
  | 'rephoto'
  | 'published'
  | 'rejected'
  | 'resolved';

export type AdminDecisionPayload =
  | { type: 'approve'; reason: string; privacyVerified: boolean }
  | { type: 'reject'; reason: string }
  | { type: 'request_rephoto'; reason: string }
  | { type: 'link_issue'; reason: string; targetRoadIssueId: string }
  | { type: 'unlink_issue'; reason: string }
  | { type: 'adjust_location'; reason: string; latitude: number; longitude: number }
  | { type: 'resolve_issue'; reason: string };

export interface AdminSession {
  accessToken: string | null;
  email: string;
  roles: string[];
  expiresAt: string;
  mode: 'api' | 'mock';
}
