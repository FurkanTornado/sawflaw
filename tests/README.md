# Checks and tests

This repository contains several focused checks, but not a complete product-acceptance suite.

- The .NET domain-rule checks are an executable harness. Run them from the project root with `dotnet run --project tests/backend/unit/SawFlaw.Domain.UnitTests.csproj`.
- The mobile widget and navigation tests live in `src/mobile/test/`; run them from `src/mobile` with `flutter test` after Flutter dependencies are available. They exercise UI backed by synthetic mock data.
- Backend integration scripts live in `tests/backend/integration/`. They require a configured local API, PostgreSQL, and, for G04, a mock inference service. They are not run by the domain-rule harness.

These checks do not establish physical-device acceptance, production model behavior, deployment readiness, or full end-to-end product acceptance.
