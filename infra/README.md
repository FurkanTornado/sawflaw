# SawFlaw Compose

MVP, Linux sunucuda (`compose.server.yml`) çalışır; Mac (`compose.mac.yml`) yedek ve geliştirme ortamıdır. İkisi aynı uygulama ve veri düzenini kullanır.

## Mac'te başlatma

Docker Desktop ve Compose v2/v5 ile Python 3 gerekir. Eğitim ağırlığını depo dışında güvenli bir konuma yerleştirin. Ağırlık imaja kopyalanmaz.

Depo kökünde aşağıdaki komutta model yolunu kendi dosyanızla değiştirin.

```sh
python3 infra/scripts/init-env.py --model /absolute/path/to/model.pt
```

Bu komut rastgele sırlar içeren, yalnız sahibinin okuyabildiği `.env` dosyasını oluşturur. Var olan dosyanın üzerine yazmaz. `.env.example` yalnız değişken listesidir. `.env` dosyasını paylaşmayın veya Git'e eklemeyin. Portları ve bağlama adreslerini gerekirse `.env` içinde düzenleyin. Veritabanı parolasını bağlantı dizgesinde özel anlamı olmayan rastgele bir değer olarak tutun. İç URL'lerdeki portlar ilgili servis portlarıyla eşleşmelidir.

```sh
sawflaw_mac() {
  docker compose --env-file .env -f infra/compose.yml -f infra/compose.mac.yml "$@"
}
sawflaw_mac up --build -d --wait
sawflaw_mac ps -a
sawflaw_mac logs -f api worker inference
sawflaw_mac stop
```

`migrate` veritabanı hazır olunca bir kez çalışır ve başarıyla çıkar. API ve worker başarılı migration'ı bekler. Worker tek örnek olarak başlatılır. API sağlık adresi `/healthz`, panel adresi `http://127.0.0.1:<PANEL_PUBLIC_PORT>` olur. API portu `API_PUBLIC_PORT` ile seçilir. Panel, `/api/` isteklerini iç API'ye yönlendirir. Veritabanı ve inference için host portu yayımlanmaz. `stop` volume'ları korur. `down` da varsayılan olarak volume'ları korur. Kalıcı veriyi silen `down -v` komutunu kullanmayın.

## iPhone bağlantısı

Mac ve iPhone aynı Wi-Fi ağında olmalıdır. Mac'in ağ adresini Sistem Ayarları → Ağ bölümünden bulun. `MAC_API_BIND=0.0.0.0` ve `API_PUBLIC_PORT` ile API, `http://<Mac-ağ-adresi>:<API_PUBLIC_PORT>` üzerinden erişilebilir. macOS güvenlik duvarının Docker'a izin verdiğini ve ağda cihaz yalıtımı olmadığını kontrol edin. Alternatif olarak iPhone kişisel erişim noktasına Mac'i bağlayın ve Mac'in o ağdaki adresini kullanın.

Mobil uygulamanın `SAWFLAW_API_BASE_URL` derleme ayarına bu adresi verin. iOS yerel ağ ve HTTP izinlerinin uygulama yapılandırmasına uygun olması gerekir. Fiziksel iPhone kabul testi bu fazda yapılmaz.

## Yedekleme

Yedekler kişisel medya, hesaplar ve şifreleme anahtarları içerir. Depo dışında, erişimi sınırlı ve tercihen şifreli bir konum seçin. `PROJECT` değerini `.env` içindeki `COMPOSE_PROJECT_NAME` ile eşleştirin.

```sh
PROJECT=sawflaw
python3 infra/scripts/backup-restore.py --env-file .env --project "$PROJECT" backup /secure/backup/sawflaw-001
```

Betik API ve worker'ı kısa süre durdurur, PostgreSQL dump'ını, özel medya ve Data Protection anahtarlarını birlikte alır, ardından daha önce çalışan servisleri yeniden başlatır. Hedef klasör önceden bulunmamalıdır. Yedeği dışarıya açmayın.

## Geri yükleme ve taşıma

Hedefte aynı kaynak ağacını, Docker'ı, güvenli `.env` ayarlarını ve ayrı salt okunur model dosyasını hazırlayın. Yeni bir proje adı seçin. Aynı host üzerinde prova yapıyorsanız `.env` değerlerini ezmeyen, yalnız boşta olan `API_PUBLIC_PORT` ve `PANEL_PUBLIC_PORT` değerlerini içeren ayrı bir env dosyası hazırlayın. Bu dosyayı bütün Compose komutlarına ikinci `--env-file` olarak verin; yedekleme betiği yine kaynak `.env` dosyasını kullanır. Hedefte yalnız veritabanı çalışabilir. Önce gerekli imajları oluşturun.

```sh
TARGET=sawflaw-restore
TARGET_ENV=/secure/sawflaw-restore-ports.env # only API_PUBLIC_PORT and PANEL_PUBLIC_PORT
docker compose --env-file .env --env-file "$TARGET_ENV" -p "$TARGET" -f infra/compose.yml -f infra/compose.server.yml build
```

Buildx, `compose.yml` içindeki servis build argümanlarını (backend için `MEDIA_PATH` ve `KEYS_PATH` dahil) `.env` üzerinden alır. İmajları hem Mac hem yaygın Linux sunucu mimarisi için yerelde derlemek için önce [yukarıdaki gibi](#macte-başlatma) `.env` dosyasını oluşturun; yoksa komut eksik değişken hatasıyla durur. Sonra depo kökünde çalıştırın:

```sh
build_arch() {
  platform="$1"
  arch="$2"
  prefix="sawflaw-build-$arch"
  docker buildx bake --allow=fs.read=. --builder desktop-linux \
    --file infra/compose.yml \
    --set '*.context=.' \
    --set "*.platform=$platform" \
    --load \
    --set "api.tags=$prefix-api:latest" \
    --set "archive.tags=$prefix-archive:latest" \
    --set "db.tags=$prefix-db:latest" \
    --set "inference.tags=$prefix-inference:latest" \
    --set "migrate.tags=$prefix-migrate:latest" \
    --set "panel.tags=$prefix-panel:latest" \
    --set "worker.tags=$prefix-worker:latest"
}
build_arch linux/arm64 arm64
build_arch linux/amd64 amd64
```

Bu komut Compose tanımındaki tüm imaj hedeflerini ayrı mimari etiketleriyle yerel Docker deposuna yükler; imajları yayınlamaz veya servis başlatmaz.

```sh
python3 infra/scripts/backup-restore.py --env-file .env --project "$TARGET" --target server restore /secure/backup/sawflaw-001
docker compose --env-file .env --env-file "$TARGET_ENV" -p "$TARGET" -f infra/compose.yml -f infra/compose.server.yml up -d --wait
```

Geri yükleme dolu veritabanı veya volume saptarsa durur. Yalnız hedefteki verinin silinmesini açıkça istiyorsanız, diğer servisleri durdurduktan sonra `restore ... --replace` kullanın. Bu işlem mevcut veriyi siler. Başarısız bir geri yüklemeyi kısmen dolu kabul edin ve yeniden denemeden önce hedefi inceleyin. Yedekle birlikte model dosyasını ve sürüm ayarını güvenli yoldan taşıyın. Giriş, özel fotoğraf, kamu haritası ve sağlık kontrollerini hedefte doğrulayın.

Sunucu ek dosyası varsayılan olarak API ve paneli loopback adresine bağlar. Üretim için HTTPS'yi dış ters vekilde sağlayın ve gerekli erişimi orada yapılandırın. Mevcut kurulumda bunu Tailscale özel ağı sağlar (`tailscale serve`). İmajları hedef mimaride yerel olarak derleyin. İmaj yayını gerekmez.

## Doğrulama

`verify-compose.py` yalnız geçici ve benzersiz `sfg11` projeleri içindir. Proje tarafından üretilmiş sentetik bir PNG kullanır, test hesapları ve veriler oluşturur, servisleri yeniden başlatır. Durum dosyası test parolasını içerir ve depo dışında oluşturulur.

```sh
python3 infra/scripts/verify-compose.py --disposable --env-file .env --project sfg11example --url http://127.0.0.1:5055 --state /tmp/sfg11-state.json --image /absolute/path/to/synthetic.png
```

Test, eşzamanlı 15 yüklemeyi ve tamamlanmalarını denetler. İş tablosundaki `Processing` sayısı örneklenir. Bu ölçüm inference iç süreçlerinin sürekli izlemesi değildir. Geri yükleme sonrası aynı durum dosyasıyla `--verify-only` ve hedef URL kullanılarak giriş, fotoğraf ve harita kontrol edilir.

## Harita döşemeleri

Mobil varsayılanı OpenStreetMap HTTPS döşemeleridir. Görünür atıf ve lisans bağlantısı korunmalıdır. Uygulama kimliği, önbellek başlıkları ve toplu indirme yasağı için [OSMF döşeme politikası](https://operations.osmfoundation.org/policies/tiles/) geçerlidir. [Lisans ve atıf](https://www.openstreetmap.org/copyright) bilgileri ayrıca geçerlidir. Hizmet garantisi yoktur. Mobilde sağlayıcı ve atıf `SAWFLAW_TILE_URL_TEMPLATE` ve `SAWFLAW_TILE_ATTRIBUTION` ile değiştirilebilir. Bu faz fiziksel cihazın ağ başlıklarını doğrulamaz.

## Mimari

API ve worker .NET, inference Python, panel statik React ve Nginx, veritabanı PostgreSQL/PostGIS kullanır. Özel ağda yalnız API ve panelin yayımlanan portları vardır. Üç ayrı volume veritabanı, medya ve anahtarları tutar. İmajlar kök olmayan kullanıcıyla çalışır. Worker ve model servisi tek analiz slotu kullanır. Modelin gerçek başarısı yalnız doğrulanan sentetik veri için geçerlidir. Görsel eşleşme HTTP ucu mevcut inference servisinde bulunmadığından worker'ın mevcut mesafe sıralaması geri dönüşü kullanılır.
