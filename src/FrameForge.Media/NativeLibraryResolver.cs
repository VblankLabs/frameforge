using System.Reflection;
using System.Runtime.InteropServices;

namespace FrameForge.Media;

/// <summary>
/// Resolves native binaries (libmpv, ffmpeg, ffprobe) consistently across win-x64, osx-arm64, linux-x64,
/// prioritizing bundled native/&lt;rid&gt;/ folders with automatic fallback to system PATH.
/// </summary>
public static class NativeLibraryResolver
{
    private static int _initialized;

    public static string CurrentRid
    {
        get
        {
            var arch = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.Arm64 => "arm64",
                _ => "x64"
            };
            if (OperatingSystem.IsWindows()) return $"win-{arch}";
            if (OperatingSystem.IsMacOS()) return $"osx-{arch}";
            return $"linux-{arch}";
        }
    }

    public static void Initialize()
    {
        if (Interlocked.Exchange(ref _initialized, 1) == 1) return;
        NativeLibrary.SetDllImportResolver(typeof(NativeLibraryResolver).Assembly, ResolveLibrary);
    }

    public static string ResolveExecutable(string baseName)
    {
        var fileName = OperatingSystem.IsWindows() ? $"{baseName}.exe" : baseName;
        foreach (var dir in CandidateDirectories())
        {
            var candidate = Path.Combine(dir, fileName);
            if (File.Exists(candidate)) return candidate;
        }

        // Fallback: search PATH
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir.Trim(), fileName);
            if (File.Exists(candidate)) return candidate;
        }

        return fileName;
    }

    public static bool IsLibMpvAvailable()
    {
        Initialize();
        foreach (var candidate in MpvCandidateNames())
        {
            foreach (var dir in CandidateDirectories())
            {
                var full = Path.Combine(dir, candidate);
                if (File.Exists(full)) return true;
            }
            if (NativeLibrary.TryLoad(candidate, out var handle))
            {
                NativeLibrary.Free(handle);
                return true;
            }
        }
        return false;
    }

    private static nint ResolveLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!string.Equals(libraryName, "mpv", StringComparison.OrdinalIgnoreCase))
            return nint.Zero;

        foreach (var name in MpvCandidateNames())
        {
            foreach (var dir in CandidateDirectories())
            {
                var fullPath = Path.Combine(dir, name);
                if (File.Exists(fullPath) && NativeLibrary.TryLoad(fullPath, out var h))
                    return h;
            }

            if (NativeLibrary.TryLoad(name, assembly, searchPath, out var sysHandle))
                return sysHandle;
        }

        return nint.Zero;
    }

    private static IEnumerable<string> MpvCandidateNames()
    {
        if (OperatingSystem.IsWindows())
            return ["libmpv-2.dll", "mpv-2.dll", "mpv-1.dll"];
        if (OperatingSystem.IsMacOS())
            return ["libmpv.2.dylib", "libmpv.dylib"];
        return ["libmpv.so.2", "libmpv.so"];
    }

    private static IEnumerable<string> CandidateDirectories()
    {
        var baseDir = AppContext.BaseDirectory;
        yield return Path.Combine(baseDir, "native", CurrentRid);
        yield return Path.Combine(baseDir, "runtimes", CurrentRid, "native");
        yield return baseDir;

        // Also walk up during development (bin/Debug/net9.0 -> repo root/native/<rid>)
        var cursor = new DirectoryInfo(baseDir);
        for (var i = 0; i < 6 && cursor is not null; i++)
        {
            var devNative = Path.Combine(cursor.FullName, "native", CurrentRid);
            if (Directory.Exists(devNative))
                yield return devNative;
            cursor = cursor.Parent;
        }
    }
}
