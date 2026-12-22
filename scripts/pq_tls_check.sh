#!/usr/bin/env sh
# Which hosts the apps talk to negotiate the hybrid post-quantum key exchange X25519MLKEM768 (issue #75)?
# Offers only that group over TLS 1.3, so the handshake succeeds only if the server speaks it.
# Needs OpenSSL 3.5 or later (set OPENSSL=/path/to/openssl). Exits 1 if a required host falls back.
#
#   scripts/pq_tls_check.sh                 # the default hosts below
#   scripts/pq_tls_check.sh host[:port] ... # any others, all required
set -u
OPENSSL="${OPENSSL:-openssl}"
GROUP=X25519MLKEM768

if ! "$OPENSSL" list -kem-algorithms 2>/dev/null | grep -q ML-KEM-768; then
  echo "need OpenSSL 3.5+ with ML-KEM (found: $("$OPENSSL" version 2>&1))" >&2
  exit 2
fi

# host  required(1) or known gap(0, reported but not failing; see issue #75)
if [ "$#" -gt 0 ]; then
  HOSTS=$(for h in "$@"; do echo "$h 1"; done)
else
  HOSTS="klarbefund.mabu.red 1
ma3u.github.io 1
ehds.mabu.red 0
auth.ehds.mabu.red 0"
fi

failed=0
printf '%-28s %-16s %s\n' HOST GROUP RESULT
echo "$HOSTS" | while read -r host required; do
  case "$host" in *:*) addr=$host; name=${host%%:*} ;; *) addr=$host:443; name=$host ;; esac
  out=$(echo | "$OPENSSL" s_client -connect "$addr" -servername "$name" -tls1_3 -groups "$GROUP" -brief 2>&1)
  if echo "$out" | grep -q "$GROUP"; then
    printf '%-28s %-16s %s\n' "$host" "$GROUP" "quantum-safe"
  elif [ "$required" = 1 ]; then
    printf '%-28s %-16s %s\n' "$host" "-" "FALLS BACK (required)"
    echo fail >> "${TMPDIR:-/tmp}/pq_tls_check.$$"
  else
    printf '%-28s %-16s %s\n' "$host" "-" "falls back (known gap, #75)"
  fi
done
if [ -f "${TMPDIR:-/tmp}/pq_tls_check.$$" ]; then
  rm -f "${TMPDIR:-/tmp}/pq_tls_check.$$"
  failed=1
fi
exit $failed
