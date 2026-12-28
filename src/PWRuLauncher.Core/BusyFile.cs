using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace PWRuLauncher.Core
{
    /// <summary>
    /// Дождаться, пока файл игры отпустит тот, кто его ненадолго занял: проверяет антивирус, закрывается игра.
    /// Ждём несколько секунд и говорим об этом в окне; дальше — ошибка «занят».
    /// </summary>
    internal static class BusyFile
    {
        /// <summary>Сколько ждать. Тесты ставят меньше.</summary>
        internal static int WaitMs = DefaultWaitMs;
        internal const int DefaultWaitMs = 12000;

        public static void Wait(string path, IProgress<InstallProgress> progress)
        {
            var name = Path.GetFileName(path);
            bool told = false;
            for (var sw = Stopwatch.StartNew(); ; Thread.Sleep(200))
            {
                try
                {
                    // загруженную библиотеку переименовать можно, а открыть на запись нельзя: так видно, что игра ещё работает
                    bool readOnly = (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0;
                    using (new FileStream(path, FileMode.Open, readOnly ? FileAccess.Read : FileAccess.ReadWrite, FileShare.None)) { }
                    if (told) progress.Report(new InstallProgress("Ставлю на место…", double.NaN));
                    return;
                }
                catch (IOException ex) when (IsBusy(ex))
                {
                    if (sw.ElapsedMilliseconds >= WaitMs)
                    {
                        InstallLog.Write($"{name}: занят, не дождался");
                        throw new IOException($"{name} занят другой программой. Закройте игру и повторите. В игре ничего не изменено.", ex);
                    }
                    if (told) continue;
                    told = true;
                    InstallLog.Write($"{name}: занят другой программой, жду");
                    progress.Report(new InstallProgress($"Жду: занят {name}", double.NaN));
                }
            }
        }

        /// <summary>Файл открыт кем-то ещё или заперт его кусок.</summary>
        private static bool IsBusy(IOException ex) => (ex.HResult & 0xFFFF) == 32 || (ex.HResult & 0xFFFF) == 33;
    }
}
