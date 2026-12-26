# SawFlaw Mobile

Flutter app source for Android and iOS. Existing Rev3 routes now connect registration, sign-in, photo upload, the user's submissions, and the public report map to the API endpoints currently available in `SawFlaw.Api`.

## Runtime configuration

Pass the API address at build or run time:

```sh
flutter run --dart-define=SAWFLAW_API_BASE_URL=http://127.0.0.1:5055
```

The API base URL has no default. Public map tiles use OpenStreetMap by default, with visible attribution. Set a different compatible provider and its attribution with:

```sh
flutter run \
  --dart-define=SAWFLAW_API_BASE_URL=https://api.example.test \
  --dart-define=SAWFLAW_TILE_URL_TEMPLATE=https://tiles.example.test/{z}/{x}/{y}.png \
  --dart-define=SAWFLAW_TILE_ATTRIBUTION='© Example tile provider' \
  --dart-define=SAWFLAW_TILE_ATTRIBUTION_URL=https://tiles.example.test/copyright
```

Login tokens are stored with `flutter_secure_storage`. A gallery photo requires a manually selected map pin because the current GPS reading does not establish where an older photo was taken. Camera photos can use GPS or a manual pin.

Candidate selection, the notification inbox, nearby-record lookup, re-photo requests, and contribution totals remain mock flows because the matching API endpoints are not available. Address search accepts coordinates; there is no geocoding provider. The registration screen's display-name field is not saved by the current registration endpoint.

Uploads send `locationSource`: `gps` for a device reading, `pin` for a manually selected point.

Run validation from this directory with `flutter analyze` and `flutter test`. See the [project README](../../README.md) for overall status and remaining work.

## Test hesapları

Giriş ekranı, derlemeye `SAWFLAW_TEST_USER_EMAIL`, `SAWFLAW_TEST_ADMIN_EMAIL` ve `SAWFLAW_TEST_PASSWORD` verilirse iki hesabı seçenek olarak gösterir. Değerler Git'e eklenmeyen yerel dosyadan okunur:

```sh
flutter run --dart-define-from-file=../../.env.test-accounts --dart-define=SAWFLAW_API_BASE_URL=http://127.0.0.1:5055
```

Parola uygulamanın içine gömülür. Böyle bir derlemeyi başkasına verme veya yayımlama.
