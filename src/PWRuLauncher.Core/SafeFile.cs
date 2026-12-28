using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace PWRuLauncher.Core
{
    /// <summary>
    /// Запись, которая переживает отключение питания. Под своим именем файл появляется только целым, и метод возвращается, когда
    /// и байты, и само переименование уже на диске.
    /// </summary>
    internal static class SafeFile
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool MoveFileEx(string from, string to, int flags);
        private const int ReplaceExisting = 1, CopyAllowed = 2, WriteThrough = 8;

        /// <summary>Файл ушёл на диск. Отключение питания тестом не изобразить, поэтому тесты смотрят, что и когда сброшено.</summary>
        internal static event Action<string>? Flushed;
        /// <summary>Настоящий сброс на диск. В тестах сотни установок подряд, там он выключен, кроме своего теста.</summary>
        internal static bool Durable { get; set; } = true;
        private static int Through => Durable ? WriteThrough : 0;

        public static void Write(string path, byte[] data) => Write(path, f => f.Write(data, 0, data.Length));

        private static void Write(string path, Action<FileStream> fill)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write))
            {
                fill(f);
                Flush(f);
            }
            if (MoveFileEx(tmp, path, ReplaceExisting | Through)) return;
            var why = new Win32Exception(Marshal.GetLastWin32Error());
            try { File.Delete(tmp); } catch { /* перепишется в следующий раз */ }
            throw new IOException($"{Path.GetFileName(path)}: {why.Message}", why);
        }

        /// <summary>Записанное — на диск, а не в память Windows.</summary>
        public static void Flush(FileStream f)
        {
            f.Flush(Durable);
            Flushed?.Invoke(f.Name);
        }

        /// <summary>То же для уже закрытого файла.</summary>
        public static void Flush(string path)
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read);
            Flush(f);
        }

        /// <summary>Переименовать или перенести на другой диск. Возвращается, когда новое имя уже на диске.</summary>
        public static void Move(string from, string to)
        {
            if (MoveFileEx(from, to, ReplaceExisting | CopyAllowed | Through)) return;
            var why = new Win32Exception(Marshal.GetLastWin32Error());
            if (why.NativeErrorCode == 5) throw new UnauthorizedAccessException($"{Path.GetFileName(from)}: {why.Message}", why);
            throw new IOException($"{Path.GetFileName(from)}: {why.Message}", why);
        }
    }
}
