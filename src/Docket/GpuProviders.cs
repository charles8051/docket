using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;

namespace Docket;

/// <summary>
/// Shell: registers GPU execution providers that Windows ML has installed on this machine with ONNX Runtime, so the
/// GPU-preferring policy can choose them. A provider installed by any app that uses Windows ML is found by its package
/// family, through Win32, and loaded from its folder. Anything that fails leaves the CPU. Installing one goes through
/// the docket-winml helper, because a dotnet tool cannot target the Windows-only framework Windows ML needs.
/// </summary>
internal static partial class GpuProviders
{
    /// <summary>A provider Windows ML installs as a framework package, and the library ONNX Runtime loads from it.</summary>
    private sealed record Known(string Name, string PackageFamily, string Library);

    private static readonly Known[] Catalog =
    [
        new("NvTensorRtRtx", "Microsoft.WinML.NVIDIA.TRT-RTX.EP.Framework.2_8wekyb3d8bbwe", "onnxruntime_providers_nv_tensorrt_rtx.dll"),
    ];

    private static readonly Lazy<IReadOnlyList<string>> registered = new(RegisterAll);

    /// <summary>The Windows ML helper that ships beside docket, or null when this build has none.</summary>
    private static string? Helper =>
        Path.Combine(AppContext.BaseDirectory, "winml", "docket-winml.exe") is var path && File.Exists(path) ? path : null;

    /// <summary>
    /// Asks Windows ML, through the helper, to install every GPU provider it certifies for this machine. Windows
    /// downloads and installs a missing one machine-wide. Call before <see cref="Registered"/>.
    /// </summary>
    /// <returns>Null on success, or why it failed.</returns>
    public static async Task<string?> InstallAsync(Action<string> log, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
            return "GPU providers are installed through Windows ML, which only Windows has";
        if (Helper is not { } helper)
            return "this build of docket does not carry the Windows ML helper";

        var start = new System.Diagnostics.ProcessStartInfo(helper, "install")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using var process = System.Diagnostics.Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync(ct);
        while (await process.StandardOutput.ReadLineAsync(ct) is { } line)
            log(line.Replace("\t", " ", StringComparison.Ordinal));
        await process.WaitForExitAsync(ct);
        var stderr = (await errors).Trim();
        return process.ExitCode == 0 ? null : $"the Windows ML helper exited {process.ExitCode}{(stderr.Length > 0 ? ": " + stderr : "")}";
    }

    /// <summary>The providers registered with ONNX Runtime in this process. Registers them on first use.</summary>
    public static IReadOnlyList<string> Registered => registered.Value;

    private static IReadOnlyList<string> RegisterAll()
    {
        if (!OperatingSystem.IsWindows())
            return [];
        var names = new List<string>();
        foreach (var known in Catalog)
        {
            try
            {
                if (PackagePath(known.PackageFamily) is not { } root)
                    continue;
                var library = Directory.EnumerateFiles(root, known.Library, SearchOption.AllDirectories).FirstOrDefault();
                if (library is null)
                    continue;
                LoadDependencies(library);
                OrtEnv.Instance().RegisterExecutionProviderLibrary(known.Name, library);
                names.Add(known.Name);
            }
            catch (Exception ex) when (ex is OnnxRuntimeException or DllNotFoundException or BadImageFormatException or IOException or UnauthorizedAccessException or EntryPointNotFoundException)
            {
                // A provider that does not load is skipped; the run continues on what remains.
            }
        }

        return names;
    }

    /// <summary>
    /// Windows does not search a library's own folder for the libraries it needs, so each sibling is loaded first by
    /// full path. One that needs another sibling not yet loaded succeeds on a later pass.
    /// </summary>
    private static void LoadDependencies(string library)
    {
        var pending = Directory.EnumerateFiles(Path.GetDirectoryName(library)!, "*.dll")
            .Where(f => !string.Equals(f, library, StringComparison.OrdinalIgnoreCase))
            .ToList();
        while (pending.Count > 0)
        {
            var loaded = pending.Where(f => NativeLibrary.TryLoad(f, out _)).ToList();
            if (loaded.Count == 0)
                return;
            pending.RemoveAll(loaded.Contains);
        }
    }

    /// <summary>The install folder of the newest package in a family, or null when none is installed.</summary>
    private static string? PackagePath(string family)
    {
        uint count = 0, length = 0;
        var result = GetPackagesByPackageFamily(family, ref count, null, ref length, null);
        if (result != InsufficientBuffer || count == 0)
            return null;
        var names = new IntPtr[count];
        var buffer = new char[length];
        if (GetPackagesByPackageFamily(family, ref count, names, ref length, buffer) != 0)
            return null;

        var fullNames = new string(buffer, 0, (int)length).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        // A full name is Name_Version_Architecture_ResourceId_PublisherId; the version compares numerically.
        foreach (var fullName in fullNames.OrderByDescending(n => Version.TryParse(n.Split('_') is [_, var v, ..] ? v : "", out var version) ? version : new Version()))
        {
            uint pathLength = 0;
            if (GetPackagePathByFullName(fullName, ref pathLength, null) != InsufficientBuffer)
                continue;
            var path = new char[pathLength];
            if (GetPackagePathByFullName(fullName, ref pathLength, path) == 0)
                return new string(path, 0, (int)pathLength).TrimEnd('\0');
        }

        return null;
    }

    private const int InsufficientBuffer = 122;

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetPackagesByPackageFamily(string packageFamilyName, ref uint count, [Out] IntPtr[]? packageFullNames, ref uint bufferLength, [Out] char[]? buffer);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetPackagePathByFullName(string packageFullName, ref uint pathLength, [Out] char[]? path);
}
