using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using PWRuLauncher.Core;
using Xunit;

namespace PWRuLauncher.Tests
{
    public class SelfRemoveTests
    {
        /// <summary>«Удалить всё» убирает лаунчер и все его данные, кроме журнала. Пробелы, кириллица и &amp; в пути — тоже.</summary>
        [Fact]
        public void EverythingButTheLog()
        {
            var dir = TestDir.New();
            string home = Path.Combine(dir, "Лаунчер & игры (тест)"), data = Path.Combine(dir, "Данные лаунчера"), exe = Path.Combine(home, "PWRuLauncher.exe");
            void Put(string p) { Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, "x"); }
            foreach (var f in SelfRemove.Files(exe)) Put(f);
            foreach (var f in SelfRemove.DataFiles.Concat(new[] { @"native\0123456789ab\libSkiaSharp.dll", @"update\PWRuLauncher-1.1.0.exe.part", "install.log", "install.prev.log" }))
                Put(Path.Combine(data, f));
            Put(Path.Combine(home, "чужой файл.txt"));
            Assert.Null(SelfRemove.Command(Path.Combine(dir, "100%", "PWRuLauncher.exe"), data));
            var shell = new ProcessStartInfo(Environment.GetEnvironmentVariable("ComSpec")!, "/d /c " + SelfRemove.Command(exe, data))
            { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = dir };
            using (var p = Process.Start(shell)!) Assert.True(p.WaitForExit(60000));
            Assert.Equal(new[] { "чужой файл.txt" }, Directory.GetFileSystemEntries(home).Select(Path.GetFileName));
            Assert.Equal(new[] { "install.log", "install.prev.log" }, Directory.GetFileSystemEntries(data).Select(Path.GetFileName).OrderBy(x => x));
        }
    }
}
