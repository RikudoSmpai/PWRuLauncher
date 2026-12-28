using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace PWRuLauncher
{
    /// <summary>
    /// Нативные библиотеки (Skia, HarfBuzz, ANGLE) вшиты в exe ресурсами native.*.dll.
    /// Перед стартом Avalonia они распаковываются в %LOCALAPPDATA%\PWRuLauncher\native\&lt;хэш&gt;\
    /// (один раз на версию) и подгружаются явно — SkiaSharp дальше находит их по имени модуля.
    /// </summary>
    internal static class NativeLoader
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetDllDirectory(string path);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibrary(string path);

        /// <summary>Папка этой версии; null — библиотеки ещё не распакованы (прогон без окна).</summary>
        public static string? Folder { get; private set; }

        public static void Ensure()
        {
            var asm = typeof(NativeLoader).Assembly;
            string[] names;
            try { names = asm.GetManifestResourceNames(); } catch { return; }

            var root = Path.Combine(PWRuLauncher.Core.AppData.Root, "native");
            var dir = Path.Combine(root, Stamp(asm));
            Directory.CreateDirectory(dir);
            Folder = dir;

            foreach (var res in names)
            {
                if (!res.StartsWith("native.", StringComparison.Ordinal) || !res.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
                var file = Path.Combine(dir, res.Substring("native.".Length));
                try
                {
                    using var s = asm.GetManifestResourceStream(res);
                    if (s == null) continue;
                    if (!Same(file, s))
                    {
                        var tmp = file + ".part";
                        s.Position = 0;
                        using (var f = File.Create(tmp)) { s.CopyTo(f); f.Flush(true); }
                        try { if (File.Exists(file)) File.Delete(file); } catch { }
                        File.Move(tmp, file);
                    }
                }
                catch { /* уже распакована и занята другим экземпляром — пусть загрузится как есть */ }
            }

            SetDllDirectory(dir);
            foreach (var f in Directory.GetFiles(dir, "*.dll")) LoadLibrary(f);
        }

        /// <summary>На диске ровно та библиотека, что вшита. Одного размера мало: после отключения питания файл бывает нужной длины,
        /// но с нулями внутри, и лаунчер не открывался бы больше никогда — папка у этой версии та же, даже если скачать его заново.</summary>
        private static bool Same(string file, Stream ours)
        {
            if (!File.Exists(file)) return false;
            using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20);
            if (f.Length != ours.Length) return false;
            byte[] a = new byte[1 << 20], b = new byte[1 << 20];
            for (int n; (n = Fill(f, a)) > 0;)
            {
                if (Fill(ours, b) != n) return false;
                for (int i = 0; i < n; i++) if (a[i] != b[i]) return false;
            }
            return true;
        }

        private static int Fill(Stream s, byte[] buffer)
        {
            int all = 0;
            for (int n; all < buffer.Length && (n = s.Read(buffer, all, buffer.Length - all)) > 0;) all += n;
            return all;
        }

        /// <summary>Папка на версию сборки: у нового exe свой набор. Папки прежних версий убирает NativeCleanup.</summary>
        private static string Stamp(Assembly asm)
        {
            try
            {
                using var md5 = MD5.Create();
                var loc = asm.Location;
                var bytes = md5.ComputeHash(System.Text.Encoding.UTF8.GetBytes(asm.FullName + "|" + (File.Exists(loc) ? new FileInfo(loc).Length.ToString() : "")));
                return BitConverter.ToString(bytes, 0, 6).Replace("-", "").ToLowerInvariant();
            }
            catch { return "default"; }
        }
    }
}
