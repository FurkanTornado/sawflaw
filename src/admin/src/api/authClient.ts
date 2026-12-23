import type { AdminSession } from '../types/admin';
import { buildApiUrl, getApiBaseUrl } from './config';

interface LoginApiResponse {
  accessToken: string;
  tokenType: string;
  expiresAt: string;
}

interface JwtPayload {
  sub?: string;
  email?: string;
  role?: string | string[];
  exp?: number;
}

export class AuthError extends Error {
  readonly code: 'invalid_credentials' | 'forbidden_role' | 'network' | 'invalid_response';

  constructor(
    message: string,
    code: 'invalid_credentials' | 'forbidden_role' | 'network' | 'invalid_response',
  ) {
    super(message);
    this.name = 'AuthError';
    this.code = code;
  }
}

export function decodeJwtPayload(token: string): JwtPayload | null {
  const parts = token.split('.');
  if (parts.length < 2) return null;

  try {
    const base64 = parts[1].replace(/-/g, '+').replace(/_/g, '/');
    const padded = base64.padEnd(base64.length + ((4 - (base64.length % 4)) % 4), '=');
    const json = atob(padded);
    return JSON.parse(json) as JwtPayload;
  } catch {
    return null;
  }
}

function extractRoles(payload: JwtPayload | null): string[] {
  if (!payload?.role) return [];
  if (Array.isArray(payload.role)) {
    return payload.role.filter((item): item is string => typeof item === 'string');
  }
  return typeof payload.role === 'string' ? [payload.role] : [];
}

export async function loginWithApi(
  email: string,
  password: string,
  fetchImpl: typeof fetch = fetch,
  apiBaseUrl: string = getApiBaseUrl(),
): Promise<AdminSession> {
  const trimmedEmail = email.trim();
  if (!trimmedEmail || !password) {
    throw new AuthError('E-posta ve parola alanları zorunludur.', 'invalid_credentials');
  }

  let response: Response;
  try {
    response = await fetchImpl(buildApiUrl('/api/auth/login', apiBaseUrl), {
      method: 'POST',
      headers: {
        'Content-Type': 'application/json',
      },
      body: JSON.stringify({ email: trimmedEmail, password }),
    });
  } catch {
    throw new AuthError(
      'API sunucusuna bağlanılamadı (/api/auth/login). Sunucu adresini ve bağlantınızı kontrol edin.',
      'network',
    );
  }

  if (response.status === 401) {
    throw new AuthError('E-posta veya parola hatalı.', 'invalid_credentials');
  }

  if (response.status === 403) {
    throw new AuthError(
      'Bu hesap yönetici (admin) yetkisine sahip değil. Panel yalnızca admin rolüne açıktır.',
      'forbidden_role',
    );
  }

  if (!response.ok) {
    throw new AuthError(
      `Giriş isteği başarısız oldu (HTTP ${response.status}).`,
      'invalid_response',
    );
  }

  let data: Partial<LoginApiResponse>;
  try {
    data = (await response.json()) as Partial<LoginApiResponse>;
  } catch {
    throw new AuthError('Sunucudan geçerli oturum yanıtı alınamadı.', 'invalid_response');
  }

  if (!data.accessToken || !data.expiresAt) {
    throw new AuthError('Sunucudan geçerli oturum yanıtı alınamadı.', 'invalid_response');
  }

  const payload = decodeJwtPayload(data.accessToken);
  const roles = extractRoles(payload);
  if (!roles.includes('admin')) {
    throw new AuthError(
      'Bu hesap yönetici (admin) yetkisine sahip değil. Panel yalnızca admin rolüne açıktır.',
      'forbidden_role',
    );
  }

  return {
    accessToken: data.accessToken,
    email: payload?.email ?? trimmedEmail,
    roles,
    expiresAt: data.expiresAt,
    mode: 'api',
  };
}

export function createMockAdminSession(email = 'admin@sawflaw.local'): AdminSession {
  return {
    accessToken: null,
    email,
    roles: ['admin'],
    expiresAt: new Date(Date.now() + 30 * 60 * 1000).toISOString(),
    mode: 'mock',
  };
}
