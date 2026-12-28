using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace PWRuLauncher.Core
{
    /// <summary>
    /// Два окна лаунчера не меняют одну папку игры одновременно. Запирается сама запись, а не весь лаунчер: иначе второй запуск
    /// «от имени администратора», который мы же и советуем при нехватке прав, не открылся бы рядом с первым.
    /// Закрытый или убитый лаунчер замок отпускает сам.
    /// </summary>
    internal static class GameLock
    {
        public const string BusyText = "Другое окно лаунчера сейчас меняет файлы игры. Дождитесь, пока оно закончит, и повторите.";

        /// <summary>Выполнить под замком; занято — отказ с понятным текстом.</summary>
        public static void Run(string gameDir, Action action)
        {
            if (!Try(gameDir, action)) { InstallLog.Write("отказ: файлы игры меняет другое окно лаунчера"); throw new IOException(BusyText); }
        }

        internal static string Name(string path) => @"Local\PWRuLauncher." +
            Hash(Path.GetFullPath(path).TrimEnd('\\', '/').ToLowerInvariant()).Substring(0, 16);

        private static string Hash(string s)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(s))).Replace("-", "");
        }

        /// <summary>false — занято, ничего не сделано. Из-под своего же замка вызывать можно. Подмена самого лаунчера запирается так же,
        /// по пути к его exe.</summary>
        public static bool Try(string gameDir, Action action)
        {
            Mutex mutex;
            // замок есть, а открыть его нельзя: его держит окно, запущенное от администратора
            try { mutex = new Mutex(false, Name(gameDir)); }
            catch (UnauthorizedAccessException) { return false; }
            using var _ = mutex;
            bool got;
            try { got = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { got = true; }                       // тот лаунчер убили посреди записи
            if (!got) return false;
            try { action(); }
            finally { mutex.ReleaseMutex(); }
            return true;
        }
    }
}
