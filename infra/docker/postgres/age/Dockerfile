# =============================================================================
# Orqentra PostgreSQL 16 + Apache AGE — Build Order Step 12, S12-G1 (D-G1 Option A, local development)
# =============================================================================
# A derivative of the EXACT postgres:16-alpine image real development runs (image fff3594b…, PostgreSQL 16.14,
# Alpine 3.23.4, musl), plus Apache AGE 1.6.0 for PostgreSQL 16 compiled from the official Apache source release.
#
# SOURCE + DISPOSABLE PROOF ONLY. infra/docker/docker-compose.yml is NOT switched to this image; the live cutover is a
# separately authorized slice (S12-G5). CREATE EXTENSION age is NOT run here — the image only makes AGE available.
#
# Build (repository root):
#   docker build -t orqentra-postgres-age:16.14-age1.6.0 infra/docker/postgres/age
#
# Pins:
#   base   postgres:16-alpine@sha256:16bc17c64a573ef34162af9298258d1aec548232985b33ed7b1eac33ba35c229 (both stages)
#   AGE    https://archive.apache.org/dist/age/PG16/1.6.0/apache-age-1.6.0-src.tar.gz
#          SHA-512 below = the value Apache publishes in apache-age-1.6.0-src.tar.gz.sha512; the tarball's detached
#          signature (.asc) verifies against the Apache AGE KEYS file (release key 4293 0603 8E35 AC05 4DBB 4B58 26B6
#          CD9D CD5B 0045) — checked when the pin was taken (S12-G1); the build re-verifies the SHA-512 every time.
# Build-stage packages come from the base image's own Alpine 3.23 repositories and never reach the final image.
# No secret, password, connection string or credential is accepted, baked or logged.
# -----------------------------------------------------------------------------

FROM postgres:16-alpine@sha256:16bc17c64a573ef34162af9298258d1aec548232985b33ed7b1eac33ba35c229 AS age-build

ARG AGE_VERSION=1.6.0
ARG AGE_SHA512=1e0a434d53d669e5d067721e1eba8c3c3c2ae072709d5f90783beeba6f5e88f592fa5d8808d621b720c22edfe8c698baa9b0adb9c7b4e3e2a83e7a753bd795c8

RUN set -eux; \
    apk add --no-cache --virtual .age-build-deps build-base flex bison perl; \
    mkdir -p /usr/src/age /out; \
    wget -q -O /usr/src/age.tar.gz "https://archive.apache.org/dist/age/PG16/${AGE_VERSION}/apache-age-${AGE_VERSION}-src.tar.gz"; \
    echo "${AGE_SHA512}  /usr/src/age.tar.gz" | sha512sum -c -; \
    tar -xzf /usr/src/age.tar.gz -C /usr/src/age --strip-components=1; \
    cd /usr/src/age; \
    make USE_PGXS=1 with_llvm=no -j2; \
    make USE_PGXS=1 with_llvm=no install DESTDIR=/out; \
    test -f /out/usr/local/lib/postgresql/age.so; \
    test -f "/out/usr/local/share/postgresql/extension/age--${AGE_VERSION}.sql"

FROM postgres:16-alpine@sha256:16bc17c64a573ef34162af9298258d1aec548232985b33ed7b1eac33ba35c229

# Only the AGE runtime artifacts: the shared library, the control file and the extension SQL scripts.
COPY --from=age-build /out/usr/local/lib/postgresql/age.so /usr/local/lib/postgresql/age.so
COPY --from=age-build /out/usr/local/share/postgresql/extension/ /usr/local/share/postgresql/extension/

# $libdir/plugins is the only directory a NON-superuser may LOAD a library from. Exposing AGE there (a symlink to the
# same file, so one inode is ever loaded) lets a least-privilege runtime role run LOAD '$libdir/plugins/age' without
# SUPERUSER and without changing shared_preload_libraries for every backend of the primary database.
RUN set -eux; \
    mkdir -p /usr/local/lib/postgresql/plugins; \
    ln -s ../age.so /usr/local/lib/postgresql/plugins/age.so

LABEL org.opencontainers.image.title="orqentra-postgres-age" \
      org.opencontainers.image.description="Orqentra PostgreSQL 16.14 (official postgres:16-alpine) + Apache AGE 1.6.0 — S12-G1 disposable proof" \
      org.orqentra.postgres.base="postgres:16-alpine@sha256:16bc17c64a573ef34162af9298258d1aec548232985b33ed7b1eac33ba35c229" \
      org.orqentra.age.version="1.6.0" \
      org.orqentra.age.source="https://archive.apache.org/dist/age/PG16/1.6.0/apache-age-1.6.0-src.tar.gz" \
      org.orqentra.age.sha512="1e0a434d53d669e5d067721e1eba8c3c3c2ae072709d5f90783beeba6f5e88f592fa5d8808d621b720c22edfe8c698baa9b0adb9c7b4e3e2a83e7a753bd795c8"
