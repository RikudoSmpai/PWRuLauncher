using System;
using System.Runtime.InteropServices;
using Avalonia;

namespace PWRuLauncher
{
    internal static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            // Прогрев задач .NET, пока окна нет. Первая задача процесса один раз настраивает трассировку и при этом разбирает сообщения
            // окна; придись это на открытое окно — оно ждало бы поток отрисовки, а тот конца настройки, и лаунчер завис бы навсегда
            System.Threading.Tasks.Task.Run(() => { }).Wait();
            // --data-dir <папка>: журнал и все данные лаунчера туда, настоящая папка не трогается
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == "--data-dir") PWRuLauncher.Core.AppData.Root = System.IO.Path.GetFullPath(args[i + 1].Trim('"', '\''));
            // --updated-from <старый exe> [--started <событие>]: мы — свежескачанная версия. Старый файл уберёт следующий запуск.
            // Лаунчер 1.0.8 передаёт только --updated-from и сразу закрывается
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == PWRuLauncher.Core.SelfUpdate.UpdatedFromArg) _updated = true;
                if (args[i] == PWRuLauncher.Core.SelfUpdate.StartedArg) _startedEvent = args[i + 1];
            }
            // показ и снимок на диск не ходят, если это не проверка самого обновления
            KeepDisk = !_updated && (Array.IndexOf(args, "--shot") >= 0 || Array.IndexOf(args, "--demo") >= 0);
            _workedBefore = PWRuLauncher.Core.SelfUpdate.WorkedBefore(Exe);
            if (Array.Exists(args, a => a.StartsWith("--selftest", StringComparison.Ordinal))) { Cleanup(); Worked(); }
            // --selftest <папка игры> [--payload <zip>]: прогон установщика без окна, отчёт в PWRuLauncher.selftest.log
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == "--selftest") return SelfTest.Run(args, args[i + 1].Trim('"', '\''));
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == "--selftest-install") return SelfTest.RunInstallOnly(args, args[i + 1].Trim('"', '\''));
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == "--selftest-selfremove") return SelfTest.RunSelfRemove(args[i + 1].Trim('"', '\''));
            // --selftest-update <url latest.json> [--swap [аргументы новому exe]]: проверка/скачивание/подмена без окна
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == "--selftest-update") return SelfTest.RunUpdate(args, i + 1);
            try
            {
                NativeLoader.Ensure();
                var app = BuildAvaloniaApp();
                // снимок рисуем без видеокарты: с ней окно за краем экрана иногда виснет или падает при закрытии
                if (Array.IndexOf(args, "--shot") >= 0) app = app.With(new Win32PlatformOptions { RenderingMode = new[] { Win32RenderingMode.Software } });
                return app.StartWithClassicDesktopLifetime(args);
            }
            catch (Exception ex)
            {
                // окно без консоли: падение на старте иначе было бы немым
                try
                {
                    var log = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(typeof(Program).Assembly.Location) ?? ".", "PWRuLauncher.log");
                    System.IO.File.AppendAllText(log, $"--- {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n{ex}\n");
                }
                catch { }
                return 1;
            }
        }

        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] private static extern bool TerminateProcess(IntPtr process, uint code);

        /// <summary>Окно закрыто, файлы дописаны — процесс завершается сразу. Обычный выход сначала останавливает .NET, а драйвер
        /// видеокарты ещё зовёт его код, и лаунчер иногда падал уже после закрытия (0xC0020001).</summary>
        internal static void Quit(int code) => TerminateProcess(GetCurrentProcess(), (uint)code);

        internal static readonly string Exe = typeof(Program).Assembly.Location;
        private static string? _startedEvent;
        private static bool _updated, _workedBefore;
        private static int _worked;
        internal static bool KeepDisk { get; private set; }

        /// <summary>Убрать оставшееся от прошлых обновлений. Прежний exe — только если этот в прошлый раз нормально отработал.</summary>
        internal static void Cleanup() { if (!KeepDisk) PWRuLauncher.Core.SelfUpdate.CleanupAtStart(Exe, _workedBefore); }

        /// <summary>Окно нарисовалось и живо (или пошёл прогон без окна). Прежний лаунчер об этом ждёт и закрывается, а его файл удалит
        /// следующий запуск.</summary>
        internal static void Worked()
        {
            if (System.Threading.Interlocked.Exchange(ref _worked, 1) != 0) return;
            PWRuLauncher.Core.SelfUpdate.ReportStarted(_startedEvent);
            if (KeepDisk) return;
            PWRuLauncher.Core.SelfUpdate.MarkWorked(Exe);
            if (NativeLoader.Folder != null) PWRuLauncher.Core.NativeCleanup.Clean(NativeLoader.Folder);
        }

        public static AppBuilder BuildAvaloniaApp()
            => AppBuilder.Configure<App>()
                .UsePlatformDetect()
                .LogToTrace();
    }
}
