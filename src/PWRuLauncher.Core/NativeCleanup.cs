using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace PWRuLauncher.Core
{
    /// <summary>Каждая версия лаунчера распаковывает библиотеки окна в свою папку, около 17 МБ. Здесь убираются папки прежних версий.</summary>
    public static class NativeCleanup
    {
        private static readonly string[] Names = { "libSkiaSharp.dll", "libHarfBuzzSharp.dll", "av_libglesv2.dll" };

        /// <summary>Библиотеки окна прежних версий: native\&lt;12 знаков&gt; старше своей папки current, и в них только наши файлы.
        /// Папка, из которой библиотеку держит другой процесс, остаётся целой.</summary>
        public static void Clean(string current)
        {
            try
            {
                var born = Directory.GetCreationTimeUtc(current);
                foreach (var dir in Directory.GetDirectories(Path.GetDirectoryName(current)!))
                {
                    if (!Regex.IsMatch(Path.GetFileName(dir), "^[0-9a-f]{12}$") || Directory.GetCreationTimeUtc(dir) >= born) continue;
                    var files = Directory.GetFileSystemEntries(dir);
                    if (!files.All(f => Names.Any(n => Path.GetFileName(f) == n || Path.GetFileName(f) == n + ".part"))) continue;
                    var held = new List<FileStream>();
                    try
                    {
                        // сначала занять все: загруженная библиотека не откроется, и тогда не удаляем ни одной
                        foreach (var f in files) held.Add(new FileStream(f, FileMode.Open, FileAccess.ReadWrite, FileShare.Delete));
                        foreach (var f in files) File.Delete(f);
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { continue; }
                    finally { foreach (var h in held) h.Dispose(); }
                    Directory.Delete(dir);
                    InstallLog.Write("убраны библиотеки прежней версии: " + Path.GetFileName(dir));
                }
            }
            catch (Exception ex) { InstallLog.Write("библиотеки прежних версий: " + ex.Message); }
        }
    }
}
