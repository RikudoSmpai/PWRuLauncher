using System.IO;

namespace PWRuLauncher.Core
{
    internal static class Disks
    {
        /// <summary>Сколько свободно на диске, где лежит path; -1 — узнать не вышло (сетевая папка).</summary>
        public static long Free(string path)
        {
            try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace; } catch { return -1; }
        }
    }
}
