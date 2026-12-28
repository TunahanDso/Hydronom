using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;

namespace Hydronom.Autonomy.AcceptanceTests;

/// <summary>
/// Thread-safe, cross-platform resolver for the real <c>hydrust-host</c> native Rust binary
/// used by HydRust Integrated SIL acceptance tests (Windows <c>hydrust-host.exe</c>, Linux/macOS <c>hydrust-host</c>).
/// Prefers the Release binary, falls back to Debug if already built, and otherwise builds Release via <c>cargo --locked</c>.
/// Never substitutes a mock or skips HydRust execution.
/// </summary>
internal static class HydRustHostBinaryResolver
{
    private static readonly object BuildSync = new();
    private static string? _cachedPath;

    public static string ResolveOrBuild(string repoRoot)
    {
        lock (BuildSync)
        {
            if (_cachedPath is not null && File.Exists(_cachedPath))
                return _cachedPath;

            string exe = OperatingSystem.IsWindows() ? "hydrust-host.exe" : "hydrust-host";
            string releasePath = Path.Combine(repoRoot, "hydrust", "target", "release", exe);
            if (File.Exists(releasePath))
            {
                _cachedPath = releasePath;
                return releasePath;
            }

            string debugPath = Path.Combine(repoRoot, "hydrust", "target", "debug", exe);
            if (File.Exists(debugPath))
            {
                _cachedPath = debugPath;
                return debugPath;
            }

            var psi = new ProcessStartInfo
            {
                FileName = "cargo",
                WorkingDirectory = repoRoot,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("build");
            psi.ArgumentList.Add("--manifest-path");
            psi.ArgumentList.Add(Path.Combine("hydrust", "Cargo.toml"));
            psi.ArgumentList.Add("-p");
            psi.ArgumentList.Add("hydrust-host");
            psi.ArgumentList.Add("--release");
            psi.ArgumentList.Add("--locked");

            using var proc = Process.Start(psi)
                ?? throw new InvalidOperationException("Failed to invoke cargo build for hydrust-host.");
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(180_000))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                throw new TimeoutException("cargo build -p hydrust-host --release --locked timed out after 180s.");
            }

            string stderr = stderrTask.GetAwaiter().GetResult();
            _ = stdoutTask.GetAwaiter().GetResult();
            if (proc.ExitCode != 0)
                throw new InvalidOperationException($"cargo build -p hydrust-host --release --locked failed (code={proc.ExitCode}): {stderr}");

            if (!File.Exists(releasePath))
                throw new FileNotFoundException("hydrust-host binary missing after cargo build --release.", releasePath);

            _cachedPath = releasePath;
            return releasePath;
        }
    }

    public static string ComputeFileSha256Hex(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        byte[] hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
