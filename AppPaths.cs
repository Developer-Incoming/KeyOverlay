using System;
using System.IO;

namespace KeyOverlay
{
    public static class AppPaths
    {
        public static string ResolveExistingOrDefault(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return path;

            if (Path.IsPathRooted(path))
                return path;

            string cwdPath = Path.GetFullPath(path);
            if (File.Exists(cwdPath))
                return cwdPath;

            string basePath = Path.Combine(AppContext.BaseDirectory, path);
            if (File.Exists(basePath))
                return basePath;

            if (File.Exists(Path.GetFullPath("config.ini")) || Directory.Exists(Path.GetFullPath("Resources")))
                return cwdPath;

            return basePath;
        }
    }
}
