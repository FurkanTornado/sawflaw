export type AdminApiErrorKind =
  | 'unauthorized'
  | 'forbidden'
  | 'not_found'
  | 'conflict'
  | 'unprocessable'
  | 'bad_request'
  | 'network'
  | 'server';

interface ErrorBodyShape {
  errorCode?: unknown;
  error?: unknown;
  title?: unknown;
  [key: string]: unknown;
}

export class AdminApiError extends Error {
  readonly status: number | null;
  readonly kind: AdminApiErrorKind;
  readonly errorCode: string | null;
  readonly payload: Record<string, unknown> | null;

  constructor(
    message: string,
    options: {
      status: number | null;
      kind: AdminApiErrorKind;
      errorCode?: string | null;
      payload?: Record<string, unknown> | null;
    },
  ) {
    super(message);
    this.name = 'AdminApiError';
    this.status = options.status;
    this.kind = options.kind;
    this.errorCode = options.errorCode ?? null;
    this.payload = options.payload ?? null;
  }
}

export function isAbortError(error: unknown): boolean {
  return error instanceof DOMException
    ? error.name === 'AbortError'
    : error instanceof Error && error.name === 'AbortError';
}

export function createNetworkError(context?: string): AdminApiError {
  const suffix = context ? ` (${context})` : '';
  return new AdminApiError(
    `API sunucusuna bağlanılamadı${suffix}. Ağ bağlantısını ve sunucunun çalıştığını kontrol edin.`,
    { status: null, kind: 'network', errorCode: 'network_error' },
  );
}

function mapConflictMessage(errorCode: string | null): string {
  switch (errorCode) {
    case 'candidates_changed':
      return 'Yakın aktif aday listesi değiştiği için onay tamamlanmadı. Başvuru güncel aday listesiyle kullanıcı onayına döndü; güncel detay yenilendi.';
    case 'stale_candidates':
      return 'Ekrandaki aday listesi güncel değil; bağlama yapılmadı. Güncel başvuru detayı yeniden yüklendi.';
    case 'inactive_target':
      return 'Bağlı veya hedef çukur kaydı artık aktif değil. Güncel başvuru detayı yeniden yüklendi.';
    case 'media_changed':
      return 'Başvurunun fotoğrafı siz incelerken değişti; onay verilmedi. Yeni fotoğraf yüklendi, kırpımı yeniden inceleyin.';
    case 'already_published':
      return 'Bu başvuru zaten yayımlanmış. Güncel başvuru detayı yeniden yüklendi.';
    case 'submission_rejected':
      return 'Reddedilmiş bir başvuru onaylanamaz. Güncel başvuru detayı yeniden yüklendi.';
    case 'analysis_not_succeeded':
      return 'Analiz başarıyla tamamlanmadan onay verilemez. Güncel başvuru detayı yeniden yüklendi.';
    case 'awaiting_user_decision':
      return 'Başvuru kullanıcı eşleşme kararını bekliyor; kullanıcı yanıtı olmadan onaylanamaz. Güncel detay yenilendi.';
    case 'unchanged_decision':
      return 'Bu karar başvurunun mevcut durumuyla aynı olduğu için uygulanmadı. Güncel detay yenilendi.';
    case 'already_requested':
      return 'Bu başvuru için zaten açık bir yeniden fotoğraf talebi var. Güncel detay yenilendi.';
    case 'analysis_in_progress':
      return 'Analiz sürerken konum düzeltilemez. Analiz tamamlandıktan sonra tekrar deneyin; güncel detay yenilendi.';
    case 'issue_resolved':
      return 'Bu başvurunun çukuru çözülmüş; geçmiş kayıt değiştirilemez. Güncel detay yenilendi.';
    case 'not_active':
      return 'Bu çukur kaydı artık aktif değil (çözülmüş veya arşivlenmiş). Güncel detay yenilendi.';
    case 'idempotency_conflict':
      return 'Aynı istek anahtarı daha önce farklı bir karar içeriğiyle kullanılmış. Güncel detay yenilendi; yeni bir karar gönderebilirsiniz.';
    default:
      return 'Kayıt başka bir işlemle değiştiği için karar uygulanamadı (çakışma). Güncel detay yeniden yüklendi.';
  }
}

function mapUnprocessableMessage(errorCode: string | null): string {
  switch (errorCode) {
    case 'missing_primary_detection':
      return 'Onay verilemez: etkin medya sürümünde esas çukur tespiti bulunmuyor.';
    case 'missing_crop_asset':
      return 'Onay verilemez: etkin medya sürümünde onaylanabilir kırpım görseli bulunmuyor.';
    case 'missing_crop_file':
      return 'Onay verilemez: kırpım dosyası depoda bulunamadı veya bütünlük doğrulamasından geçemedi.';
    case 'missing_location':
      return 'Onay verilemez: başvurunun geçerli konum koordinatı bulunmuyor.';
    default:
      return 'İstek sunucu doğrulama kurallarını sağlamadığı için işlenemedi.';
  }
}

function mapBadRequestMessage(errorCode: string | null): string {
  switch (errorCode) {
    case 'missing_idempotency_key':
      return 'İstek anahtarı (Idempotency-Key) eksik veya geçersiz.';
    case 'reason_required':
    case 'reason_too_long':
      return 'Karar gerekçesi 1 ile 500 karakter arasında olmalıdır.';
    case 'invalid_location':
      return 'Geçerli enlem (-90..90) ve boylam (-180..180) koordinatları girilmelidir.';
    case 'missing_target':
      return 'Bağlanacak hedef çukur kaydı seçilmelidir.';
    case 'invalid_query':
      return 'Liste filtresi, arama veya sayfalama parametreleri geçersiz.';
    case 'invalid_decision':
      return 'Karar türü veya gerekçesi geçersiz.';
    default:
      return 'Gönderilen istek parametreleri geçersiz.';
  }
}

export async function parseApiErrorResponse(response: Response): Promise<AdminApiError> {
  let payload: ErrorBodyShape | null = null;
  const contentType = response.headers.get('content-type') ?? '';

  if (contentType.includes('json')) {
    try {
      const parsed: unknown = await response.json();
      if (parsed && typeof parsed === 'object' && !Array.isArray(parsed)) {
        payload = parsed as ErrorBodyShape;
      }
    } catch {
      payload = null;
    }
  }

  const errorCode =
    payload && typeof payload.errorCode === 'string' && payload.errorCode.trim()
      ? payload.errorCode.trim()
      : null;

  switch (response.status) {
    case 401:
      return new AdminApiError(
        'Oturumunuzun süresi doldu veya kimlik doğrulaması geçersiz. Lütfen yeniden yönetici girişi yapın.',
        { status: 401, kind: 'unauthorized', errorCode, payload },
      );
    case 403:
      return new AdminApiError(
        'Bu işlem için yönetici (admin) yetkisi gerekiyor. Hesabınızın yetkisini kontrol edin.',
        { status: 403, kind: 'forbidden', errorCode, payload },
      );
    case 404:
      return new AdminApiError('İstenen başvuru, kayıt veya görsel sunucuda bulunamadı.', {
        status: 404,
        kind: 'not_found',
        errorCode,
        payload,
      });
    case 409:
      return new AdminApiError(mapConflictMessage(errorCode), {
        status: 409,
        kind: 'conflict',
        errorCode,
        payload,
      });
    case 422:
      return new AdminApiError(mapUnprocessableMessage(errorCode), {
        status: 422,
        kind: 'unprocessable',
        errorCode,
        payload,
      });
    case 400:
      return new AdminApiError(mapBadRequestMessage(errorCode), {
        status: 400,
        kind: 'bad_request',
        errorCode,
        payload,
      });
    default:
      return new AdminApiError(
        `Sunucu beklenmeyen bir hata döndürdü (HTTP ${response.status}). Lütfen tekrar deneyin.`,
        { status: response.status, kind: 'server', errorCode, payload },
      );
  }
}
