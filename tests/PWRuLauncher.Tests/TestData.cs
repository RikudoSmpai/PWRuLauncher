using System;
using System.IO;
using System.Runtime.CompilerServices;
using PWRuLauncher.Core;
using Xunit;

// папка данных и подмены вроде «сколько места на диске» — одни на всю программу, поэтому тесты идут по очереди
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace PWRuLauncher.Tests
{
    /// <summary>До первого теста папка данных лаунчера уходит в вывод сборки: настоящую тесты не трогают.</summary>
    internal static class TestData
    {
        [ModuleInitializer]
        internal static void Init()
        {
            AppData.Root = Path.Combine(TestDir.New(), "appdata");
            Directory.CreateDirectory(AppData.Root);
            BusyFile.WaitMs = BusyMs;                                             // тесты с занятым файлом не ждут настоящие 12 секунд
            SafeFile.Durable = false;
            GameMemory.AutoDetect = _ => null;                                     // ни дисков, ни реестра
            GameLauncher.Run = what => throw new InvalidOperationException("тест запускает " + what.FileName);
            Installer.GameRunning = () => false;                                  // настоящая игра может быть запущена, тестам всё равно
        }
        internal const int BusyMs = 600;
    }

    internal static class TestDir
    {
        private static int _n;
        /// <summary>Папка внутри вывода сборки (bin/…/work): не %TEMP% и не в git.</summary>
        public static string New()
        {
            var d = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "work",
                                 $"{DateTime.Now:HHmmss}-{System.Diagnostics.Process.GetCurrentProcess().Id}-{System.Threading.Interlocked.Increment(ref _n)}");
            Directory.CreateDirectory(d);
            return d;
        }
    }

    public class AppDataTests
    {
        [Fact]
        public void Tests_DoNotUseRealDataFolder()
        {
            var real = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PWRuLauncher");
            InstallLog.Write("проверка журнала");
            Assert.True(File.Exists(Path.Combine(AppData.Root, "install.log")));
            foreach (var p in new[] { InstallLog.Path, SelfUpdate.StagingDir, SelfRemove.DataDir })
            {
                Assert.StartsWith(AppData.Root, p);
                Assert.False(p.StartsWith(real, StringComparison.OrdinalIgnoreCase));
            }
        }

        [Fact]
        public void SafeFile_ReplacesWhole_FailureKeepsOldFile()
        {
            SafeFile.Durable = true;
            try { ReplacesWhole(); } finally { SafeFile.Durable = false; }
        }

        private static void ReplacesWhole()
        {
            var dir = Path.Combine(TestDir.New(), "новая папка");
            var p = Path.Combine(dir, "a.bin");
            SafeFile.Write(p, new byte[] { 1, 2, 3 });
            SafeFile.Write(p, new byte[] { 4 });
            Assert.Equal(new byte[] { 4 }, File.ReadAllBytes(p));
            using (new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.Read))       // файл держит другая программа
                Assert.ThrowsAny<IOException>(() => SafeFile.Write(p, new byte[] { 5 }));
            Assert.Equal(new byte[] { 4 }, File.ReadAllBytes(p));
            Assert.Equal(new[] { p }, Directory.GetFiles(dir));                             // временных файлов не осталось
        }
    }
}

namespace System.Runtime.CompilerServices
{
    /// <summary>В .NET Framework этого атрибута нет, компилятору хватает своего.</summary>
    [AttributeUsage(AttributeTargets.Method)]
    internal sealed class ModuleInitializerAttribute : Attribute { }
}
