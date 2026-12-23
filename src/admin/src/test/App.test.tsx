import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { App } from '../App';
import { createMockAdminApiClient } from '../api/adminClient';
import { DecisionPanel } from '../components/DecisionPanel';
import type { AdminSession, ReviewSubmission } from '../types/admin';

const apiSession: AdminSession = {
  accessToken: 'fake-token',
  email: 'admin@sawflaw.local',
  roles: ['admin'],
  expiresAt: '2026-12-22T23:30:00Z',
  mode: 'api',
};

const approvalBlockedCases = [
  {
    name: 'no detections',
    expectedReason: /etkin medya sürümünde tespit bulunamadı/i,
    makeInvalid: (submission: ReviewSubmission) => {
      submission.mediaVersions[0].detections = [];
    },
  },
  {
    name: 'no crop',
    expectedReason: /etkin medya sürümünde esas kırpım bulunamadı/i,
    makeInvalid: (submission: ReviewSubmission) => {
      submission.mediaVersions[0].cropDataUrl = '';
    },
  },
];

describe('SawFlaw Admin Panel', () => {
  it('logs in through real login callback and shows visible mock indicator banner', async () => {
    const user = userEvent.setup();
    const loginFn = vi.fn().mockResolvedValue(apiSession);

    render(<App apiClient={createMockAdminApiClient()} loginFn={loginFn} />);

    await user.type(screen.getByLabelText(/yönetici e-posta/i), 'admin@sawflaw.local');
    await user.type(screen.getByLabelText(/parola/i), 'valid-password-123');
    await user.click(screen.getByRole('button', { name: /yönetici girişi yap/i }));

    expect(loginFn).toHaveBeenCalledWith('admin@sawflaw.local', 'valid-password-123');
    expect(await screen.findByText(/MOCK İSTEMCİ AKTİF/i)).toBeInTheDocument();
    expect(screen.getByText(/Giriş: Gerçek API/i)).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'SUB-2026-041' })).toBeInTheDocument();
  });

  it('requires both face/plate privacy confirmation and reason before approving (ADR-009)', async () => {
    const user = userEvent.setup();
    render(<App apiClient={createMockAdminApiClient()} initialSession={apiSession} />);

    await screen.findByRole('heading', { name: 'SUB-2026-041' });

    // ADR-009 privacy reminder is visible
    expect(screen.getByText(/yüz ve plaka kontrolü/i)).toBeInTheDocument();

    // Missing reason blocks submit
    await user.click(screen.getByRole('button', { name: /onayla ve yayımla/i }));
    expect(screen.getByRole('alert')).toHaveTextContent(/gerekçesi zorunludur/i);

    // Reason provided, but privacy checkbox unchecked blocks submit
    await user.type(screen.getByLabelText(/karar gerekçesi/i), 'Kırpım net, çukur doğrulandı.');
    await user.click(screen.getByRole('button', { name: /onayla ve yayımla/i }));
    expect(screen.getByRole('alert')).toHaveTextContent(/yüz ve plaka/i);

    // Check privacy confirmation and submit
    await user.click(screen.getByRole('checkbox'));
    await user.click(screen.getByRole('button', { name: /onayla ve yayımla/i }));

    expect(await screen.findByText(/yerel audit geçmişine eklendi/)).toBeInTheDocument();
    expect(screen.getByLabelText(/karar gerekçesi/i)).toHaveValue('');
    expect(screen.getByRole('checkbox')).not.toBeChecked();

    const auditSection = screen.getByRole('region', { name: /Başvuru geçmişi ve audit/i });
    expect(within(auditSection).getByText(/Onaylandı ve yayımlandı/i)).toBeInTheDocument();
    expect(within(auditSection).getByText(/Kırpım net, çukur doğrulandı\./i)).toBeInTheDocument();
  });

  it.each(approvalBlockedCases)(
    'disables approval and rejects mock approval when the active media has $name',
    async ({ makeInvalid, expectedReason }) => {
      const seedClient = createMockAdminApiClient();
      const submission = await seedClient.getSubmissionDetail('sub-041');
      expect(submission).not.toBeNull();
      makeInvalid(submission!);

      const apiClient = createMockAdminApiClient([submission!]);
      const onSubmitDecision = vi.fn().mockResolvedValue(undefined);
      render(<DecisionPanel submission={submission!} onSubmitDecision={onSubmitDecision} />);

      expect(screen.getByRole('alert')).toHaveTextContent(expectedReason);
      expect(screen.getByRole('button', { name: /onayla ve yayımla/i })).toBeDisabled();
      expect(onSubmitDecision).not.toHaveBeenCalled();
      await expect(
        apiClient.submitDecision(
          submission!.id,
          { type: 'approve', reason: 'Kırpım kontrol edildi.', privacyVerified: true },
          'admin@sawflaw.local',
        ),
      ).rejects.toThrow(expectedReason);
    },
  );

  it('supports switching submissions, media versions, and executing reject/rephoto/link/location/resolve actions', async () => {
    const user = userEvent.setup();
    render(<App apiClient={createMockAdminApiClient()} initialSession={apiSession} />);

    await screen.findByRole('heading', { name: 'SUB-2026-041' });

    // Select SUB-2026-043 (has 2 media versions)
    const queue = screen.getByRole('complementary', { name: 'İnceleme listesi' });
    await user.click(within(queue).getByText('SUB-2026-043'));
    expect(await screen.findByRole('heading', { name: 'SUB-2026-043' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /v1 \(Arşiv\)/i })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /v2 \(Aktif\)/i })).toBeInTheDocument();

    // Request re-photo
    await user.click(screen.getByRole('tab', { name: /yeniden fotoğraf/i }));
    await user.type(screen.getByLabelText(/karar gerekçesi/i), 'Daha geniş açı gerekiyor.');
    await user.click(screen.getByRole('button', { name: 'Yeniden Fotoğraf İste' }));
    expect(
      within(screen.getByRole('region', { name: /Başvuru geçmişi ve audit/i })).getByText(
        /Yeniden fotoğraf istendi \(eski medya korunur\)/i,
      ),
    ).toBeInTheDocument();

    // Select SUB-2026-044 (linked published issue) and mark resolved
    await user.click(within(queue).getByText('SUB-2026-044'));
    expect(await screen.findByRole('heading', { name: 'SUB-2026-044' })).toBeInTheDocument();
    await user.click(screen.getByRole('tab', { name: /çözüldü/i }));
    await user.type(screen.getByLabelText(/karar gerekçesi/i), 'Belediye onarımı doğrulandı.');
    await user.click(screen.getByRole('button', { name: 'Çözüldü Olarak İşaretle' }));

    expect(
      within(screen.getByRole('region', { name: /Başvuru geçmişi ve audit/i })).getByText(
        /Çözüldü olarak işaretlendi/i,
      ),
    ).toBeInTheDocument();
  });

  it('supports reject, link/unlink, and adjust location with required reason', async () => {
    const user = userEvent.setup();
    render(<App apiClient={createMockAdminApiClient()} initialSession={apiSession} />);

    await screen.findByRole('heading', { name: 'SUB-2026-041' });

    const queue = screen.getByRole('complementary', { name: 'İnceleme listesi' });
    await user.click(within(queue).getByText('SUB-2026-042'));
    await screen.findByRole('heading', { name: 'SUB-2026-042' });

    // Link to candidate ISS-108
    await user.click(screen.getByRole('tab', { name: /bağla \/ ayır/i }));
    await user.type(screen.getByLabelText(/karar gerekçesi/i), 'Aynı kavşak çukuru doğrulandı.');
    await user.click(screen.getByRole('button', { name: /seçili kayda bağla/i }));
    expect(
      within(screen.getByRole('region', { name: /Başvuru geçmişi ve audit/i })).getByText(
        /Mevcut kayda bağlandı \(ISS-108\)/i,
      ),
    ).toBeInTheDocument();

    // Unlink from ISS-108
    await user.click(screen.getByRole('tab', { name: /bağla \/ ayır/i }));
    await user.click(screen.getByRole('button', { name: 'Kayıttan Ayır' }));
    await user.type(screen.getByLabelText(/karar gerekçesi/i), 'Farklı şerit olduğu görüldü.');
    await user.click(screen.getByRole('button', { name: 'Mevcut Kayıttan Ayır' }));
    expect(
      within(screen.getByRole('region', { name: /Başvuru geçmişi ve audit/i })).getByText(
        /Kayıttan ayrıldı \(ISS-108\)/i,
      ),
    ).toBeInTheDocument();

    // Adjust location
    await user.click(screen.getByRole('tab', { name: /konum düzelt/i }));
    const latInput = screen.getByLabelText(/yeni enlem/i);
    await user.clear(latInput);
    await user.type(latInput, '41.00910');
    await user.type(screen.getByLabelText(/karar gerekçesi/i), 'Pin kavşak girişine hizalandı.');
    await user.click(screen.getByRole('button', { name: /konumu güncelle/i }));
    expect(
      within(screen.getByRole('region', { name: /Başvuru geçmişi ve audit/i })).getByText(
        /Konum düzeltildi \(41\.00910/i,
      ),
    ).toBeInTheDocument();

    // Reject SUB-2026-045
    await user.click(within(queue).getByText('SUB-2026-045'));
    await screen.findByRole('heading', { name: 'SUB-2026-045' });
    await user.click(screen.getByRole('tab', { name: /reddet/i }));
    await user.type(screen.getByLabelText(/karar gerekçesi/i), 'Görüntüde yol çukuru bulunmuyor.');
    await user.click(screen.getByRole('button', { name: /başvuruyu reddet/i }));
    expect(
      within(screen.getByRole('region', { name: /Başvuru geçmişi ve audit/i })).getByText(
        /Reddedildi/i,
      ),
    ).toBeInTheDocument();
  });
});
