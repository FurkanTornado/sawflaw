import type {
  CaseStatus,
  MatchStatus,
  ProcessingStatus,
  PublicationStatus,
} from '../types/admin';

export type BadgeTone = 'blue' | 'green' | 'amber' | 'red' | 'neutral';

export const PUBLICATION_LABELS: Record<PublicationStatus, { label: string; tone: BadgeTone }> = {
  Pending: { label: 'Beklemede', tone: 'neutral' },
  Review: { label: 'İnceleme Bekliyor', tone: 'amber' },
  Published: { label: 'Yayımlandı', tone: 'green' },
  Rejected: { label: 'Reddedildi', tone: 'red' },
};

export const PROCESSING_LABELS: Record<ProcessingStatus, { label: string; tone: BadgeTone }> = {
  Queued: { label: 'Kuyrukta', tone: 'neutral' },
  Processing: { label: 'İşleniyor', tone: 'blue' },
  Succeeded: { label: 'Analiz Tamam', tone: 'green' },
  Failed: { label: 'İşlenemedi', tone: 'red' },
};

export const MATCH_LABELS: Record<MatchStatus, { label: string; tone: BadgeTone }> = {
  NotChecked: { label: 'Kontrol Edilmedi', tone: 'neutral' },
  NoCandidate: { label: 'Aday Yok', tone: 'neutral' },
  CandidateFound: { label: 'Aday Bulundu', tone: 'blue' },
  AwaitingUser: { label: 'Kullanıcı Onayı Bekliyor', tone: 'amber' },
  LinkedExisting: { label: 'Mevcut Kayda Bağlı', tone: 'blue' },
  ConfirmedDifferent: { label: 'Farklı Onaylandı', tone: 'neutral' },
  ManualReview: { label: 'Manuel İnceleme', tone: 'amber' },
};

export const CASE_LABELS: Record<CaseStatus, { label: string; tone: BadgeTone }> = {
  New: { label: 'Yeni', tone: 'blue' },
  Investigating: { label: 'Takipte', tone: 'amber' },
  Resolved: { label: 'Çözüldü', tone: 'green' },
  Archived: { label: 'Arşivlendi', tone: 'neutral' },
};

export function formatDateTime(iso: string): string {
  try {
    return new Intl.DateTimeFormat('tr-TR', {
      dateStyle: 'short',
      timeStyle: 'short',
    }).format(new Date(iso));
  } catch {
    return iso;
  }
}

export function formatCoords(lat: number, lon: number): string {
  return `${lat.toFixed(5)}, ${lon.toFixed(5)}`;
}
