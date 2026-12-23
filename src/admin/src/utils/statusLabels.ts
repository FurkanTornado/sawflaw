import type {
  CaseStatus,
  LocationSource,
  MatchStatus,
  MediaAnalysisRun,
  MediaVersion,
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

const AUDIT_ACTION_LABELS: Record<string, string> = {
  'approve-new-issue': 'Onaylandı ve yeni çukur yayımlandı',
  'approve-publish': 'Onaylandı ve yayımlandı',
  'approve-linked-crop': 'Bağlı başvurunun kırpımı onaylandı',
  'approve-blocked-candidates-changed': 'Onay durduruldu (yakın adaylar değişti)',
  reject: 'Reddedildi',
  request_rephoto: 'Yeniden fotoğraf istendi',
  link_issue: 'Mevcut çukur kaydına bağlandı',
  unlink_issue: 'Bağlı çukur kaydından ayrıldı',
  adjust_location: 'Konum düzeltildi',
  resolve: 'Çözüldü olarak işaretlendi',
  linked_issue_archived: 'Bağlı kayıt arşivlendi · incelemeye döndü',
  'match-candidates-created': 'Eşleşme aday listesi oluşturuldu',
  'match-list-created': 'Eşleşme aday listesi oluşturuldu',
  'match-list-rescored': 'Aday listesi yeniden puanlandı',
  'match-decision-stale': 'Eski aday listesi kararı reddedildi',
  'match-decision-applied': 'Kullanıcı eşleşme kararı uygulandı',
};

export function shortId(id: string): string {
  return id.length > 8 ? id.slice(0, 8).toUpperCase() : id.toUpperCase();
}

export function formatLocationSource(source: LocationSource | null): string {
  switch (source) {
    case 'gps':
      return 'Cihaz GPS';
    case 'exif':
      return 'Fotoğraf EXIF';
    case 'pin':
      return 'Kullanıcı / Yönetici Pini';
    default:
      return 'Belirtilmedi';
  }
}

export function formatAuditAction(action: string): string {
  return AUDIT_ACTION_LABELS[action] ?? action;
}

export function formatAuditState(state: Record<string, unknown> | null): string | null {
  if (!state) return null;
  const parts = Object.entries(state)
    .filter(([, value]) => value !== undefined && value !== null && value !== '')
    .map(([key, value]) => {
      if (typeof value === 'object') {
        return `${key}: ${JSON.stringify(value)}`;
      }
      return `${key}: ${String(value)}`;
    });
  return parts.length > 0 ? parts.join(', ') : null;
}

export function getLatestAnalysis(media: MediaVersion | undefined): MediaAnalysisRun | null {
  if (!media || media.analyses.length === 0) return null;
  for (let i = media.analyses.length - 1; i >= 0; i -= 1) {
    if (media.analyses[i].status === 'Succeeded') {
      return media.analyses[i];
    }
  }
  return media.analyses[media.analyses.length - 1];
}

export function formatDateTime(iso: string | null): string {
  if (!iso) return 'Belirtilmedi';
  try {
    return new Intl.DateTimeFormat('tr-TR', {
      dateStyle: 'short',
      timeStyle: 'short',
    }).format(new Date(iso));
  } catch {
    return iso;
  }
}

export function formatCoords(lat: number | null, lon: number | null): string {
  if (lat === null || lon === null || !Number.isFinite(lat) || !Number.isFinite(lon)) {
    return 'Konum bilgisi yok';
  }
  return `${lat.toFixed(5)}, ${lon.toFixed(5)}`;
}
