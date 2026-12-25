#!/bin/sh
# Creates the ingestion user of MinIO, with access only to its bucket (docs/operations/secret-rotation.md). Runs in the
# minio-init container of platform/docker-compose.yml on every start; every step is idempotent, and running it again
# with a new MINIO_INGESTION_SECRET_KEY rotates the user's secret.
set -eu

: "${MINIO_ROOT_USER:?}" "${MINIO_ROOT_PASSWORD:?}" "${MINIO_INGESTION_ACCESS_KEY:?}" "${MINIO_INGESTION_SECRET_KEY:?}"
bucket=sentinel-ingestion-service
export HOME=/tmp

attempt=0
until mc alias set local http://minio:9000 "$MINIO_ROOT_USER" "$MINIO_ROOT_PASSWORD" >/dev/null 2>&1; do
  attempt=$((attempt + 1))
  [ "$attempt" -lt 30 ] || { echo "minio-init: MinIO did not answer" >&2; exit 1; }
  sleep 2
done

mc mb --ignore-existing "local/$bucket" >/dev/null
mc admin policy create local ingestion-bucket /init/ingestion-policy.json >/dev/null
mc admin user add local "$MINIO_INGESTION_ACCESS_KEY" "$MINIO_INGESTION_SECRET_KEY" >/dev/null
# Attaching a policy the user already has is an error; the image has no grep, so match with the shell.
case "$(mc admin user info local "$MINIO_INGESTION_ACCESS_KEY")" in
  *ingestion-bucket*) ;;
  *) mc admin policy attach local ingestion-bucket --user "$MINIO_INGESTION_ACCESS_KEY" >/dev/null ;;
esac
echo "minio-init: $MINIO_INGESTION_ACCESS_KEY can use the $bucket bucket."
