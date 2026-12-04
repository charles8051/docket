#!/usr/bin/env bash
# Offline tests for fetch-release.sh. curl, gh and uname are stubs, and PATH holds only the tools the script needs, so
# no network is used and no installed gh can interfere. Stdout of fetch-release.sh is what the action runs, so each case
# checks it exactly.
set -euo pipefail

script="$(cd "$(dirname "$0")" && pwd)/fetch-release.sh"
work="$(mktemp -d)"
bash_bin="$(command -v bash)"
trap 'rm -rf "$work"' EXIT

# A release build for linux-x64 and its SHA256SUMS, served by the curl stub.
mkdir -p "$work/release" "$work/payload"
printf '#!/bin/sh\necho docket\n' > "$work/payload/docket"
chmod +x "$work/payload/docket"
tar -czf "$work/release/docket-linux-x64.tar.gz" -C "$work/payload" docket
(cd "$work/release" && sha256sum docket-linux-x64.tar.gz > SHA256SUMS)

# Tools fetch-release.sh uses, linked into a directory of their own.
mkdir -p "$work/tools"
for tool in awk sha256sum mkdir tar gzip cat; do
  ln -s "$(command -v "$tool")" "$work/tools/$tool"
done
cat > "$work/tools/uname" <<SH
#!$bash_bin
case "\$1" in -s) echo Linux ;; -m) echo x86_64 ;; esac
SH
cat > "$work/tools/curl" <<SH
#!$bash_bin
out=""; url=""
while [[ \$# -gt 0 ]]; do
  case "\$1" in -o) out="\$2"; shift 2 ;; -*) shift ;; *) url="\$1"; shift ;; esac
done
src="$work/release/\${url##*/}"
[[ -f "\$src" ]] || exit 22
cat "\$src" > "\$out"
SH
chmod +x "$work/tools/uname" "$work/tools/curl"

# One gh per case, each in its own directory added after the tools.
make_gh() {
  mkdir -p "$work/gh-$1"
  printf '#!%s\n%s\n' "$bash_bin" "$2" > "$work/gh-$1/gh"
  chmod +x "$work/gh-$1/gh"
}
make_gh unsupported 'echo "unknown command \"$1\" for \"gh\"" >&2; exit 1'
make_gh rejects 'echo "simulated attestation verification failure" >&2; exit 1'
make_gh verifies 'exit 0'
mkdir -p "$work/gh-missing"

failures=0
run_case() { # <name> <gh dir> <expected stdout, with DEST for the destination>
  local name="$1" dest="$work/dest-$1" out status=0
  out="$(PATH="$work/tools:$work/gh-$2" "$bash_bin" "$script" owner/docket v1.2.3 "$dest" 2>"$work/stderr-$1")" || status=$?
  local expected="${3//DEST/$dest}"
  if [[ "$status" -ne 0 || "$out" != "$expected" ]]; then
    echo "FAIL $name: exit $status, stdout <$out>, expected <$expected>"
    sed 's/^/  stderr: /' "$work/stderr-$1"
    failures=$((failures + 1))
  elif [[ -n "$expected" && ! -x "$out" ]]; then
    echo "FAIL $name: $out is not an executable"
    failures=$((failures + 1))
  else
    echo "ok   $name"
  fi
}

run_case gh-unsupported unsupported ""
run_case gh-rejects rejects ""
run_case gh-missing missing ""
run_case gh-verifies verifies "DEST/docket"

if ! grep -q '::warning::' "$work/stderr-gh-unsupported"; then
  echo "FAIL gh-unsupported: no ::warning:: on stderr"
  failures=$((failures + 1))
fi

[[ "$failures" -eq 0 ]] || { echo "$failures failed"; exit 1; }
