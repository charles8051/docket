#!/usr/bin/env bash
# Usage: fetch-release.sh <owner/repo> <ref> <dest>
#
# Downloads the release build of docket for this machine, verifies it, and prints the path of the binary. Prints
# nothing, and exits 0, when there is none to use: <ref> is not a release tag or a commit a release tag points at, the
# release has no build for this platform, the download fails, or the build cannot be verified. The caller then builds
# the pinned source, which is safe whatever happened to the release. A build that fails verification is never run.
#
# <ref> is what a workflow pinned: a tag such as v0.6.0 or v0.6.0-rc.1, or a 40-character commit SHA. Verifying needs
# gh, and a token in GH_TOKEN that can read attestations (`attestations: read` for a workflow token).
set -euo pipefail

repo="$1"
ref="$2"
dest="$3"
# On Windows a runner path is D:\..., which GNU tar would read as a remote host.
if command -v cygpath >/dev/null; then dest="$(cygpath -u "$dest")"; fi

note() { echo "docket: $*" >&2; }

case "$(uname -s)/$(uname -m)" in
  Linux/x86_64) rid=linux-x64 ;;
  Linux/aarch64 | Linux/arm64) rid=linux-arm64 ;;
  Darwin/x86_64) rid=osx-x64 ;;
  Darwin/arm64) rid=osx-arm64 ;;
  MINGW*/x86_64 | MSYS*/x86_64 | CYGWIN*/x86_64) rid=win-x64 ;;
  *) note "no release build for $(uname -s)/$(uname -m)"; exit 0 ;;
esac

if [[ "$ref" =~ ^v[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$ ]]; then
  tag="$ref"
  source_digest=()
elif [[ "$ref" =~ ^[0-9a-f]{40}$ ]]; then
  # The release tag whose commit is the pinned SHA. An annotated tag lists its commit on the peeled `^{}` line.
  tag="$(git ls-remote --tags "https://github.com/$repo" 'refs/tags/v*' 2>/dev/null \
    | awk -v sha="$ref" '$1 == sha { sub("refs/tags/", "", $2); sub(/\^\{\}$/, "", $2); print $2; exit }')" || tag=""
  if [[ -z "$tag" ]]; then
    note "commit $ref is not a release tag"
    exit 0
  fi
  # The attestation must name the pinned commit, not only the tag, so a tag moved after this lookup cannot pass.
  source_digest=(--source-digest "$ref")
else
  exit 0
fi

asset="docket-$rid.tar.gz"
base="https://github.com/$repo/releases/download/$tag"
mkdir -p "$dest"
if ! curl -fsSL --retry 3 -o "$dest/$asset" "$base/$asset" || ! curl -fsSL --retry 3 -o "$dest/SHA256SUMS" "$base/SHA256SUMS"; then
  note "no $asset on release $tag"
  exit 0
fi

expected="$(awk -v f="$asset" '$2 == f || $2 == "*" f { print $1 }' "$dest/SHA256SUMS")"
if command -v sha256sum >/dev/null; then
  actual="$(sha256sum "$dest/$asset" | awk '{ print $1 }')"
else
  actual="$(shasum -a 256 "$dest/$asset" | awk '{ print $1 }')"
fi
if [[ -z "$expected" || "$expected" != "$actual" ]]; then
  note "$asset does not match SHA256SUMS on release $tag"
  exit 0
fi

# The checksum only catches a damaged download: it comes from the same release. The attestation proves this build came
# from this repository's release workflow at this tag.
if ! command -v gh >/dev/null; then
  note "gh is not installed, so the release build cannot be verified"
  exit 0
fi
if ! gh attestation verify "$dest/$asset" --repo "$repo" --source-ref "refs/tags/$tag" ${source_digest[@]+"${source_digest[@]}"} \
  --signer-workflow "$repo/.github/workflows/publish.yml" >/dev/null; then
  # Stdout carries only the binary's path: the caller runs whatever it prints. The runner reads ::warning:: from stderr too.
  echo "::warning::docket: $asset on release $tag could not be verified, so it is not run. If the workflow token lacks attestations: read, grant it." >&2
  exit 0
fi

tar -xzf "$dest/$asset" -C "$dest"
if [[ "$rid" == win-* ]]; then
  echo "$dest/docket.exe"
else
  echo "$dest/docket"
fi
