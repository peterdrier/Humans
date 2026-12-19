# Everything the running app needs except the app itself, shared by both final stages below.
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime-base
WORKDIR /app

# Install native dependencies for SkiaSharp + curl for healthcheck
# (libheif native binaries are provided by the LibHeif.Native NuGet package)
# postgresql-client-18 provides the pg_dump the pre-migration snapshot shells out to
# (nobodies-collective/Humans#845). The client major must be >= the *server* major:
# pg_dump refuses outright to dump a server newer than itself, and production runs
# Postgres 18. It reads older servers fine, so this one client covers the postgres:16
# in docker-compose.yml too — pin it to production's major, never to compose's.
# Noble's own archive stops at 16, so the client comes from PGDG.
# Swap to nl.archive.ubuntu.com — geographically closer and avoids archive.ubuntu.com flakiness
RUN sed -i 's|archive\.ubuntu\.com|nl.archive.ubuntu.com|g; s|security\.ubuntu\.com|nl.archive.ubuntu.com|g' /etc/apt/sources.list.d/ubuntu.sources \
    && apt-get update && apt-get install -y --no-install-recommends \
        libfontconfig1 \
        curl \
        tini \
        ca-certificates \
        gnupg \
    && curl -fsSL https://www.postgresql.org/media/keys/ACCC4CF8.asc \
        | gpg --dearmor -o /usr/share/keyrings/pgdg.gpg \
    && echo "deb [signed-by=/usr/share/keyrings/pgdg.gpg] https://apt.postgresql.org/pub/repos/apt noble-pgdg main" \
        > /etc/apt/sources.list.d/pgdg.list \
    && apt-get update && apt-get install -y --no-install-recommends \
        postgresql-client-18 \
    && apt-get purge -y --auto-remove gnupg \
    && rm -rf /var/lib/apt/lists/*

# Create non-root user and give it ownership of the app directory.
# db-snapshots is created here so a named volume mounted over it inherits appuser
# ownership — a bind mount would land as root and the non-root app could not write.
RUN groupadd -r appuser && useradd -r -g appuser -s /sbin/nologin appuser \
    && mkdir -p /app/db-snapshots \
    && chown appuser:appuser /app /app/db-snapshots

# Expose ports
EXPOSE 8080
EXPOSE 9090

# Health check using the liveness endpoint (aspnet:10.0 is Debian-based, curl available via apt)
HEALTHCHECK --interval=30s --timeout=5s --start-period=15s --retries=3 \
    CMD curl -f http://localhost:8080/health/live || exit 1

# Entrypoint wrapper (handles preview environment DB selection). Outside /app and root-owned,
# so neither the app user nor the published app layers can replace it.
COPY --chmod=0755 docker-entrypoint.sh /usr/local/bin/docker-entrypoint.sh

# tini as PID 1: the kernel ignores a default-action SIGABRT sent to PID 1, so a dotnet crash (a startup failure
# rethrown from Program.cs included) ends in a glibc general protection fault, exit 139, instead of abort, exit 134.
ENTRYPOINT ["/usr/bin/tini", "--", "/usr/local/bin/docker-entrypoint.sh"]

# Build stage
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy the whole source tree, then restore. This trades the restore layer's cache
# granularity (any source edit now re-runs restore) for a Dockerfile that never
# needs a per-project COPY line — the project count is heading from 9 to ~40 as
# G5 (nobodies-collective/Humans#866) peels sections into their own projects.
COPY .editorconfig Directory.Build.props Directory.Packages.props CultureInsensitiveTypes.cs ./
COPY src/ src/
# Embedded by Humans.Development for /Development/ScreenRules.
COPY docs/design/screen-rules.md docs/design/

# Restore packages
RUN dotnet restore src/Humans.Web/Humans.Web.csproj

# A Coolify source build passes SOURCE_COMMIT as a build arg
ARG SOURCE_COMMIT=""
RUN dotnet publish src/Humans.Web/Humans.Web.csproj -c Release -o /app/publish \
        -p:TreatWarningsAsErrors=false \
        -p:SourceRevisionId="${SOURCE_COMMIT}"

# CI image (.github/actions/build-image): the app is already built, tested and published
# on the runner, partitioned into dependency and app contexts so ghcr.io and Coolify
# reuse the larger third-party/native layer across commits:
#   docker buildx build --target prebuilt \
#     --build-context publish-deps=<deps dir> --build-context publish-app=<app dir> .
# BuildKit builds only the stages a target needs, so the sdk stage never runs here.
FROM runtime-base AS prebuilt
# Pre-owned by appuser: a separate chown -R would duplicate each layer.
COPY --from=publish-deps --chown=appuser:appuser / .
COPY --from=publish-app --chown=appuser:appuser / .
USER appuser

# Default stage, kept last: plain `docker build .` and `docker compose up --build`
# compile from source.
FROM runtime-base AS runtime
COPY --from=build --chown=appuser:appuser /app/publish .
USER appuser
