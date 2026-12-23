ARG SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:10.0
ARG RUNTIME_IMAGE=mcr.microsoft.com/dotnet/aspnet:10.0
FROM ${SDK_IMAGE} AS build
WORKDIR /source
COPY global.json ./
COPY src/backend/ src/backend/
RUN dotnet publish src/backend/SawFlaw.Api/SawFlaw.Api.csproj -c Release -o /out/api --no-self-contained \
 && dotnet publish src/backend/SawFlaw.Worker/SawFlaw.Worker.csproj -c Release -o /out/worker --no-self-contained

FROM ${RUNTIME_IMAGE} AS runtime
ARG MEDIA_PATH
ARG KEYS_PATH
USER root
RUN test -n "$MEDIA_PATH" && test -n "$KEYS_PATH" \
 && mkdir -p "$MEDIA_PATH" "$KEYS_PATH" \
 && chown 1654:1654 "$MEDIA_PATH" "$KEYS_PATH"
WORKDIR /app
USER 1654:1654

FROM runtime AS api
COPY --from=build --chown=1654:1654 /out/api/ ./
ENTRYPOINT ["dotnet", "SawFlaw.Api.dll"]

FROM runtime AS worker
COPY --from=build --chown=1654:1654 /out/worker/ ./
ENTRYPOINT ["dotnet", "SawFlaw.Worker.dll"]
