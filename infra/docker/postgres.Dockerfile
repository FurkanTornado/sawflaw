ARG POSTGRES_IMAGE=postgres:16-bookworm
FROM ${POSTGRES_IMAGE}
ARG PGDATA_PATH
USER root
RUN apt-get update && apt-get install -y --no-install-recommends \
    postgresql-16-postgis-3 postgresql-16-postgis-3-scripts \
 && rm -rf /var/lib/apt/lists/* \
 && test -n "$PGDATA_PATH" && mkdir -p "$PGDATA_PATH" && chown postgres:postgres "$PGDATA_PATH"
USER postgres
