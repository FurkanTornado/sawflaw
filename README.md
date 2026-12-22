# SawFlaw

SawFlaw is an early-stage project for reporting road-surface hazards.

## Current status

This repository is under active development and does not represent a complete or release-ready product.

- **Backend:** ASP.NET Core API and worker source, PostgreSQL persistence and migrations, account authentication, report and submission endpoints, image validation, and private media storage.
- **Mobile:** Flutter screens, shared UI components, and navigation for the Rev3 design. Screens currently use synthetic in-memory data; the app is not connected to the real API or device camera and location flows.
- **Inference:** A FastAPI service scaffold with a health endpoint. `/internal/analyze` returns HTTP 503 until an inference model is configured. No model weights or real datasets are included.
- **Checks:** Flutter navigation tests, .NET domain-rule executable checks, and backend integration scripts. Integration scripts need a configured local API, PostgreSQL, and mock inference service; these checks do not cover full product acceptance.

Real API integration in the mobile app, production inference, physical-device acceptance, deployment, and release remain incomplete.

## Build and test

Requires the .NET 10 SDK and Flutter.

```bash
dotnet build SawFlaw.slnx
dotnet run --project tests/backend/unit/SawFlaw.Domain.UnitTests.csproj
```

```bash
cd src/mobile
flutter pub get
flutter analyze
flutter test
```

Backend integration scripts need extra local services; see [tests/README.md](tests/README.md).
