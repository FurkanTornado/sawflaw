# SawFlaw

SawFlaw is an early-stage project for reporting road-surface hazards.

## Current status

As of 13 December 2026, 6 of 25 project phases are PASS (24%). G04-P01 and G04-P02 retain their independent PASS records. This public checkpoint does not represent a complete or release-ready product.

- **Backend:** ASP.NET Core API and worker source, PostgreSQL persistence and migrations, account authentication, report and submission endpoints, image validation, and private media storage.
- **Mobile:** Flutter screens, shared UI components, and navigation for the Rev3 design. Screens currently use synthetic in-memory data; the app is not connected to the real API or device camera and location flows.
- **Inference:** A FastAPI service scaffold with a health endpoint. `/internal/analyze` returns HTTP 503 until an inference model is configured. No model weights or real datasets are included.
- **Checks:** Flutter navigation tests, .NET domain-rule executable checks, and backend integration scripts. Integration scripts need a configured local API, PostgreSQL, and mock inference service; these checks do not cover full product acceptance.

Real API integration in the mobile app, production inference, physical-device acceptance, deployment, and release remain incomplete.
