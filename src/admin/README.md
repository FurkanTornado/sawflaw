# SawFlaw Yönetici Paneli (`src/admin/`)

React + TypeScript + Vite ile geliştirilen yönetici inceleme paneli (`M01-W04-G09-P01`).

## Yapılandırma ve Geliştirme

API adresi koda yazılmaz; ortam değişkeninden okunur (`.env.example`):

- `VITE_API_BASE_URL`: İsteğe bağlı doğrudan API taban adresi. Boş bırakıldığında göreceli `/api/...` yolları kullanılır (ters vekil veya Vite proxy ile aynı origin).
- `VITE_API_PROXY_TARGET`: Geliştirmede Vite sunucusunun `/api` isteklerini yönlendireceği backend adresi.

```bash
cd src/admin
npm install
VITE_API_PROXY_TARGET=http://127.0.0.1:<api-port> npm run dev
```

- **Canlı API:** Giriş (`POST /api/auth/login`), inceleme listesi (`GET /api/admin/review`), detay (`GET /api/admin/submissions/{id}`), yetkili ham/kırpım medyası (`GET /api/submissions/{id}/media/{v}[/crop]`), onay (`POST /api/admin/submissions/{id}/approve`), kararlar (`PATCH /api/admin/submissions/{id}/decision`) ve çözüm (`PATCH /api/admin/road-issues/{id}`). Gerçek oturum hata durumunda sahte veriye düşmez.
- **Önizleme (Mock) Modu:** Yalnız testlerde veya giriş ekranındaki açıkça etiketli önizleme düğmesiyle kullanılır.

## Doğrulama

```bash
npm run typecheck
npm run lint
npm test
npm run build
```
