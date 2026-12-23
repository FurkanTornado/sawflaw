import { describe, expect, it, vi } from 'vitest';
import { AuthError, loginWithApi } from '../api/authClient';

function createFakeJwt(payload: Record<string, unknown>): string {
  const header = btoa(JSON.stringify({ alg: 'HS256', typ: 'JWT' }));
  const body = btoa(JSON.stringify(payload));
  return `${header}.${body}.signature`;
}

describe('loginWithApi', () => {
  it('authenticates an admin user via POST /api/auth/login using configured base URL', async () => {
    const token = createFakeJwt({
      sub: '00000000-0000-0000-0000-000000000001',
      email: 'admin@sawflaw.local',
      role: 'admin',
    });

    const fetchMock = vi.fn().mockResolvedValue(
      new Response(
        JSON.stringify({
          accessToken: token,
          tokenType: 'Bearer',
          expiresAt: '2026-12-22T23:30:00Z',
        }),
        { status: 200, headers: { 'Content-Type': 'application/json' } },
      ),
    );

    const session = await loginWithApi(
      'admin@sawflaw.local',
      'super-secret-password',
      fetchMock,
      'https://api.example.test/',
    );

    expect(fetchMock).toHaveBeenCalledWith(
      'https://api.example.test/api/auth/login',
      expect.objectContaining({ method: 'POST' }),
    );
    expect(session.mode).toBe('api');
    expect(session.email).toBe('admin@sawflaw.local');
    expect(session.roles).toContain('admin');
  });

  it('rejects a logged-in account without the admin role', async () => {
    const token = createFakeJwt({
      sub: '00000000-0000-0000-0000-000000000002',
      email: 'member@sawflaw.local',
      role: 'user',
    });

    const fetchMock = vi.fn().mockResolvedValue(
      new Response(
        JSON.stringify({
          accessToken: token,
          tokenType: 'Bearer',
          expiresAt: '2026-12-22T23:30:00Z',
        }),
        { status: 200, headers: { 'Content-Type': 'application/json' } },
      ),
    );

    await expect(
      loginWithApi('member@sawflaw.local', 'super-secret-password', fetchMock),
    ).rejects.toMatchObject({
      name: 'AuthError',
      code: 'forbidden_role',
    } satisfies Partial<AuthError>);
  });

  it('returns invalid_credentials on HTTP 401 and network error when unreachable', async () => {
    const unauthorizedFetch = vi.fn().mockResolvedValue(new Response(null, { status: 401 }));
    await expect(
      loginWithApi('admin@sawflaw.local', 'wrong-password', unauthorizedFetch),
    ).rejects.toMatchObject({
      name: 'AuthError',
      code: 'invalid_credentials',
    } satisfies Partial<AuthError>);

    const offlineFetch = vi.fn().mockRejectedValue(new TypeError('Failed to fetch'));
    await expect(
      loginWithApi('admin@sawflaw.local', 'super-secret-password', offlineFetch),
    ).rejects.toMatchObject({
      name: 'AuthError',
      code: 'network',
    } satisfies Partial<AuthError>);
  });
});
