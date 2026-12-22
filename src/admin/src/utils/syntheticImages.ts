function encodeSvg(svg: string): string {
  return `data:image/svg+xml;charset=utf-8,${encodeURIComponent(svg)}`;
}

interface SyntheticSceneOptions {
  label: string;
  roadTone: string;
  potholes: Array<{ cx: number; cy: number; rx: number; ry: number }>;
  blurry?: boolean;
  includePrivacyHint?: boolean;
}

export function createSyntheticRoadScene(options: SyntheticSceneOptions): string {
  const { label, roadTone, potholes, blurry = false, includePrivacyHint = false } = options;
  const shapes = potholes
    .map(
      (p) =>
        `<ellipse cx="${p.cx}" cy="${p.cy}" rx="${p.rx}" ry="${p.ry}" fill="#1E293B" stroke="#0F172A" stroke-width="3" opacity="${blurry ? '0.45' : '0.92'}" />
         <ellipse cx="${p.cx + 4}" cy="${p.cy + 3}" rx="${Math.max(8, p.rx * 0.65)}" ry="${Math.max(6, p.ry * 0.6)}" fill="#334155" opacity="${blurry ? '0.35' : '0.8'}" />`,
    )
    .join('');

  const privacyHint = includePrivacyHint
    ? `<g opacity="0.85">
         <rect x="440" y="34" width="132" height="36" rx="6" fill="#E2E8F0" stroke="#94A3B8" stroke-width="2" />
         <text x="506" y="57" text-anchor="middle" font-family="Inter, sans-serif" font-size="11" font-weight="600" fill="#334155">SENTETİK ARAÇ ALANI</text>
       </g>`
    : '';

  const svg = `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 640 400" width="640" height="400">
    <rect width="640" height="400" fill="${roadTone}" />
    <path d="M 0 110 L 640 70 L 640 360 L 0 380 Z" fill="#64748B" opacity="0.22" />
    <line x1="0" y1="205" x2="640" y2="195" stroke="#CBD5E1" stroke-width="4" stroke-dasharray="28 18" opacity="0.7" />
    ${shapes}
    ${privacyHint}
    <rect x="16" y="16" width="248" height="28" rx="8" fill="#13243F" opacity="0.82" />
    <text x="28" y="34" font-family="Inter, sans-serif" font-size="12" font-weight="600" fill="#FFFFFF">${label}</text>
  </svg>`;

  return encodeSvg(svg);
}

export function createSyntheticCropPreview(label: string, hasPothole = true): string {
  const pothole = hasPothole
    ? `<ellipse cx="160" cy="120" rx="72" ry="44" fill="#1E293B" stroke="#0F172A" stroke-width="4" />
       <ellipse cx="166" cy="124" rx="48" ry="28" fill="#334155" />`
    : `<text x="160" y="124" text-anchor="middle" font-family="Inter, sans-serif" font-size="14" font-weight="600" fill="#475569">Esas tespit kırpımı yok</text>`;

  const svg = `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 320 220" width="320" height="220">
    <rect width="320" height="220" fill="#CBD5E1" />
    ${pothole}
    <rect x="12" y="12" width="196" height="24" rx="6" fill="#0D956A" opacity="0.9" />
    <text x="22" y="28" font-family="Inter, sans-serif" font-size="11" font-weight="600" fill="#FFFFFF">${label}</text>
  </svg>`;

  return encodeSvg(svg);
}
