# SawFlaw Yönetici Paneli (`src/admin/`)

React + TypeScript + Vite ile geliştirilen yönetici inceleme paneli (M01-W04-G09-P01 arayüz bölümü).

## Geliştirme

```bash
cd src/admin
npm install
npm run dev
```

Varsayılan Vite proxy hedefi `http://localhost:5000` adresidir (`VITE_API_PROXY_TARGET` ile değiştirilebilir).

- **Gerçek API:** `POST /api/auth/login` (ve yönetici yetki doğrulaması)
- **Mock İstemci:** İnceleme listesi, başvuru detayı, tespit kutuları, adaylar, geçmiş/audit ve yönetici karar işlemleri henüz backend uçları (G08/G09 API) hazır olmadığı için tipli `AdminApiClient` arkasında mock olarak çalışır ve arayüzde açıkça işaretlenir.

## Doğrulama

```bash
npm run typecheck
npm run lint
npm test
npm run build
```
