#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$SCRIPT_DIR"

echo "=== QualiTrack Integration Test Runner ==="
echo ""

CONTAINER_NAME="qualitrack_test_pg_$(date +%s)_$$"
TEST_USER="test_user_$(openssl rand -hex 8)"
TEST_PASSWORD="test_pass_$(openssl rand -hex 16)"
TEST_MARKER="test_marker_$(openssl rand -hex 16)"
CONTAINER_ID=""

cleanup() {
  local exit_code=$?
  echo ""
  echo "=== Cleanup ==="

  if [ -n "${CONTAINER_ID}" ]; then
    echo "Stopping and removing container: ${CONTAINER_ID}"
    if ! docker rm -f -v "${CONTAINER_ID}"; then
      echo "ERROR: Failed to remove container ${CONTAINER_ID}"
      exit_code=1
    else
      echo "Container removed."
    fi
  fi

  exit $exit_code
}

trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

echo "Starting isolated PostgreSQL container..."
echo "  Container: ${CONTAINER_NAME}"
echo ""

CONTAINER_ID=$(docker run -d \
  --name "${CONTAINER_NAME}" \
  -e POSTGRES_USER="${TEST_USER}" \
  -e POSTGRES_PASSWORD="${TEST_PASSWORD}" \
  -e POSTGRES_DB=postgres \
  -p "127.0.0.1::5432" \
  --pull never \
  postgres:16-alpine)

if [ -z "${CONTAINER_ID}" ]; then
  echo "ERROR: Failed to start PostgreSQL container"
  exit 1
fi

TEST_PORT=$(docker port "${CONTAINER_ID}" 5432 | cut -d: -f2)
echo "  Container ID: ${CONTAINER_ID}"
echo "  Port: ${TEST_PORT}"
echo ""

echo "Waiting for PostgreSQL to be ready..."
for i in {1..30}; do
  if docker exec "${CONTAINER_ID}" pg_isready -h 127.0.0.1 -p 5432 -U "${TEST_USER}" -d postgres >/dev/null 2>&1; then
    echo "PostgreSQL is ready."
    break
  fi
  if [ $i -eq 30 ]; then
    echo "ERROR: PostgreSQL failed to start within 30 seconds."
    exit 1
  fi
  sleep 1
done

echo ""
echo "Setting test marker in PostgreSQL..."
if ! docker exec "${CONTAINER_ID}" psql -U "${TEST_USER}" -d postgres \
  -v ON_ERROR_STOP=1 \
  -c "ALTER DATABASE postgres SET app.test_marker = '${TEST_MARKER}';" >/dev/null; then
  echo "ERROR: Failed to set test marker"
  exit 1
fi

echo "Verifying test marker..."
ACTUAL_MARKER=$(docker exec "${CONTAINER_ID}" psql -U "${TEST_USER}" -d postgres \
  -v ON_ERROR_STOP=1 -tAc "SELECT current_setting('app.test_marker', true);")

if [ "${ACTUAL_MARKER}" != "${TEST_MARKER}" ]; then
  echo "ERROR: Test marker verification failed."
  echo "  Expected: ${TEST_MARKER}"
  echo "  Got: ${ACTUAL_MARKER}"
  exit 1
fi

echo "Test marker verified: ${TEST_MARKER}"
echo ""

echo "=== Running Integration Tests ==="
echo ""
FILTER_ARGS=()
if [ -n "${TEST_FILTER:-}" ]; then
  FILTER_ARGS=(--filter "$TEST_FILTER")
fi

env -i \
  PATH="${PATH}" \
  HOME="${HOME}" \
  TEST_POSTGRES_HOST=127.0.0.1 \
  TEST_POSTGRES_PORT="${TEST_PORT}" \
  TEST_POSTGRES_USER="${TEST_USER}" \
  TEST_POSTGRES_PASSWORD="${TEST_PASSWORD}" \
  TEST_POSTGRES_MARKER="${TEST_MARKER}" \
  ASPNETCORE_ENVIRONMENT=Test \
  DOTNET_ENVIRONMENT=Test \
  dotnet test QualiTrack.Tests/QualiTrack.Tests.csproj \
    --configuration Release \
    --no-build \
    "${FILTER_ARGS[@]}" \
    --verbosity normal

TEST_EXIT=$?

echo ""
if [ $TEST_EXIT -eq 0 ]; then
  echo "=== All Tests Passed ==="
else
  echo "=== Tests Failed ==="
fi

exit $TEST_EXIT
