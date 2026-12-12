using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace KeyOverlay
{
    internal static class SfmlNativeResolver
    {
        private static int _registered;

        [ModuleInitializer]
        internal static void Initialize()
        {
            if (System.Threading.Interlocked.Exchange(ref _registered, 1) != 0)
                return;

            if (!OperatingSystem.IsLinux())
                return;

            Assembly[] assemblies =
            {
                typeof(SFML.System.Clock).Assembly,
                typeof(SFML.Window.Window).Assembly,
                typeof(SFML.Graphics.RenderWindow).Assembly,
                typeof(SFML.Audio.Sound).Assembly
            };

            foreach (Assembly asm in assemblies)
            {
                try
                {
                    NativeLibrary.SetDllImportResolver(asm, ResolveLinuxNativeLibrary);
                }
                catch (InvalidOperationException)
                {
                    // Resolver already set by host; ignore.
                }
            }
        }

        private static IntPtr ResolveLinuxNativeLibrary(
            string libraryName,
            Assembly assembly,
            DllImportSearchPath? searchPath)
        {
            if (NativeLibrary.TryLoad(libraryName, assembly, searchPath, out IntPtr handle))
                return handle;

            string libBase = libraryName.StartsWith("lib", StringComparison.Ordinal)
                ? libraryName
                : "lib" + libraryName;
            string soName = libBase.EndsWith(".so", StringComparison.OrdinalIgnoreCase)
                ? libBase
                : libBase + ".so";

            foreach (string dir in GetCandidateDirectories())
            {
                string candidate = Path.Combine(dir, soName);
                if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out handle))
                    return handle;
            }

            if (NativeLibrary.TryLoad(soName + ".2.6", out handle) ||
                NativeLibrary.TryLoad(soName + ".2.5", out handle))
            {
                return handle;
            }

            return IntPtr.Zero;
        }

        private static IEnumerable<string> GetCandidateDirectories()
        {
            string baseDir = AppContext.BaseDirectory;
            yield return baseDir;
            yield return Path.Combine(baseDir, "runtimes", "debian-x64", "native");
            yield return Path.Combine(baseDir, "runtimes", "fedora-x64", "native");
            yield return Path.Combine(baseDir, "runtimes", "alpine-x64", "native");

            string nugetRoot = Environment.GetEnvironmentVariable("NUGET_PACKAGES");
            if (string.IsNullOrWhiteSpace(nugetRoot))
            {
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrEmpty(home))
                    nugetRoot = Path.Combine(home, ".nuget", "packages");
            }

            if (!string.IsNullOrEmpty(nugetRoot))
            {
                yield return Path.Combine(nugetRoot, "csfml", "2.5.0", "runtimes", "debian-x64", "native");
                yield return Path.Combine(nugetRoot, "csfml", "2.5.0", "runtimes", "fedora-x64", "native");
            }
        }
    }
}
