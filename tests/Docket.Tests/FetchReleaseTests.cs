using System.Diagnostics;
using FluentAssertions;

namespace Docket.Tests;

/// <summary>The action captures stdout as its executable path; diagnostics must not select the release branch.</summary>
public sealed class FetchReleaseTests
{
    [Theory]
    [InlineData(0, "")]
    [InlineData(1, "attestation verification failed")]
    [InlineData(1, "unknown command \"attestation\" for \"gh\"")]
    public async Task Only_a_verified_release_is_returned_on_stdout(int verificationExit, string verificationError)
    {
        var root = Path.Combine(Path.GetTempPath(), "docket fetch release " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            // All network/extraction commands are stubs. The archive is inert text, checksummed with the real tool;
            // even the success case only records extraction and never runs a downloaded executable.
            var psi = new ProcessStartInfo("bash", ["-c", Fixture])
            {
                WorkingDirectory = root,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.Environment["FETCH_SCRIPT"] = Path.Combine(AppContext.BaseDirectory, "scripts", "fetch-release.sh").Replace('\\', '/');
            psi.Environment["VERIFY_EXIT"] = verificationExit.ToString(System.Globalization.CultureInfo.InvariantCulture);
            psi.Environment["VERIFY_ERROR"] = verificationError;
            using var process = Process.Start(psi)!;
            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            var output = await outputTask;
            var error = await errorTask;

            process.ExitCode.Should().Be(0, error);
            File.ReadAllLines(Path.Combine(root, "verification-args")).Should().Equal(
                "attestation", "verify", File.ReadAllText(Path.Combine(root, "expected-archive")).TrimEnd(),
                "--repo", "example/docket", "--source-ref", "refs/tags/v0.9.0",
                "--signer-workflow", "example/docket/.github/workflows/publish.yml");
            if (verificationExit == 0)
            {
                output.Should().Be(File.ReadAllText(Path.Combine(root, "expected-bin")));
                File.Exists(Path.Combine(root, "extracted")).Should().BeTrue();
                error.Should().BeEmpty();
            }
            else
            {
                // Empty stdout is what makes action.yml install the SDK and build the pinned source.
                output.Should().BeEmpty();
                File.Exists(Path.Combine(root, "extracted")).Should().BeFalse();
                error.Should().Contain(verificationError).And.Contain("::warning::docket:").And.Contain("could not be verified");
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private const string Fixture = """
        set -euo pipefail
        export TEST_ROOT="$PWD"
        mkdir bin
        # Whitelist local utilities; neither the real curl, gh nor tar can be reached through PATH.
        for tool in bash mkdir awk sha256sum shasum; do
          path="$(command -v "$tool" || true)"
          if [[ -n "$path" ]]; then ln -s "$path" "bin/$tool"; fi
        done
        cat > bin/uname <<'SH'
        #!/usr/bin/env bash
        case "$1" in -s) echo Linux ;; -m) echo x86_64 ;; *) exit 1 ;; esac
        SH
        cat > bin/curl <<'SH'
        #!/usr/bin/env bash
        set -euo pipefail
        [[ "$1" == -fsSL && "$2" == --retry && "$3" == 3 && "$4" == -o ]]
        case "$6" in
          https://github.com/example/docket/releases/download/v0.9.0/docket-linux-x64.tar.gz)
            printf 'inert archive fixture\n' > "$5" ;;
          https://github.com/example/docket/releases/download/v0.9.0/SHA256SUMS)
            cd "$TEST_ROOT/release"
            if command -v sha256sum >/dev/null; then sha256sum docket-linux-x64.tar.gz > "$5"
            else shasum -a 256 docket-linux-x64.tar.gz > "$5"; fi ;;
          *) exit 1 ;;
        esac
        SH
        cat > bin/gh <<'SH'
        #!/usr/bin/env bash
        set -euo pipefail
        printf '%s\n' "$@" > "$TEST_ROOT/verification-args"
        if [[ "$VERIFY_EXIT" != 0 ]]; then
          printf '%s\n' "$VERIFY_ERROR" >&2
          exit "$VERIFY_EXIT"
        fi
        printf 'verification stdout must not become the binary path\n'
        SH
        cat > bin/tar <<'SH'
        #!/usr/bin/env bash
        set -euo pipefail
        [[ "$VERIFY_EXIT" == 0 && -f "$TEST_ROOT/verification-args" ]]
        [[ "$1" == -xzf && "$2" == "$TEST_ROOT/release/docket-linux-x64.tar.gz" ]]
        [[ "$3" == -C && "$4" == "$TEST_ROOT/release" ]]
        : > "$TEST_ROOT/extracted"
        SH
        chmod +x bin/uname bin/curl bin/gh bin/tar
        printf '%s\n' "$PWD/release/docket" > expected-bin
        printf '%s\n' "$PWD/release/docket-linux-x64.tar.gz" > expected-archive
        PATH="$PWD/bin" bash "$FETCH_SCRIPT" example/docket v0.9.0 "$PWD/release"
        """;
}
