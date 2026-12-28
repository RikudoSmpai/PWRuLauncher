using System;
using System.Diagnostics;
using System.IO;

namespace PWRuLauncher.Core
{
    /// <summary>
    /// «Удалить всё», последний шаг: сам лаунчер. Работающий exe и его native-библиотеки удалить нельзя,
    /// поэтому скрытый cmd ждёт выхода процесса (до ~30 с, попытка раз в секунду) и удаляет exe, его
    /// .old и .new от обновления, логи рядом с ним, а в %LOCALAPPDATA%\PWRuLauncher — native-библиотеки, скачанные
    /// обновления и записи лаунчера (папка игры, удачный запуск). Ничего больше: удаляются только эти имена.
    /// install.log (и install.prev.log) остаётся: по нему разбирают жалобу «после удаления игра не запускается» —
    /// что ставили, что сняли и чем кончилось. Раньше лог уходил вместе с лаунчером, и разбирать было нечего
    /// (жалоба 03.12.2026, решение Димы 04.12).
    /// </summary>
    public static class SelfRemove
    {
        public static string DataDir => AppData.Root;

        /// <summary>Папки внутри <see cref="DataDir"/>, которые удаляются; остальное (журнал установки) остаётся.</summary>
        public static readonly string[] DataSubdirs = { "native", "update" };

        /// <summary>Файлы внутри <see cref="DataDir"/>, которые удаляются.</summary>
        public static readonly string[] DataFiles =
            { GameMemory.FileName, GameMemory.FileName + ".tmp", SelfUpdate.WorkedFileName, SelfUpdate.WorkedFileName + ".tmp" };

        /// <summary>Файлы рядом с exe, которые удаляются вместе с ним.</summary>
        public static string[] Files(string exePath)
        {
            var dir = Path.GetDirectoryName(exePath) ?? ".";
            return new[]
            {
                exePath,
                exePath + SelfUpdate.OldSuffix,
                exePath + SelfUpdate.NewSuffix,
                Path.Combine(dir, "PWRuLauncher.log"),
                Path.Combine(dir, "PWRuLauncher.selftest.log"),
                Path.Combine(dir, "PWRuLauncher.update.log"),
            };
        }

        /// <summary>Команда для cmd /c. null — путь, который cmd прочтёт не так (знак %), тогда удаляем не мы.</summary>
        public static string? Command(string exePath, string dataDir)
        {
            var files = Files(exePath);
            foreach (var p in files)
                if (p.IndexOf('%') >= 0 || p.IndexOf('"') >= 0) return null;
            if (dataDir.IndexOf('%') >= 0 || dataDir.IndexOf('"') >= 0) return null;
            string Q(string p) => "\"" + p + "\"";
            var del = "del /f /q " + string.Join(" ", Array.ConvertAll(files, Q)) + string.Concat(Array.ConvertAll(DataFiles, f => " " + Q(Path.Combine(dataDir, f)))) + " >nul 2>&1";
            var subdirs = Array.ConvertAll(DataSubdirs, d => Path.Combine(dataDir, d));
            var rd = string.Join(" & ", Array.ConvertAll(subdirs, d => "rmdir /s /q " + Q(d) + " >nul 2>&1"));
            var done = "if not exist " + Q(exePath) + string.Concat(Array.ConvertAll(subdirs, d => " if not exist " + Q(d)));
            // в cmd /c (не в .bat) переменная цикла пишется одним %; exit — выход из cmd, как только всё удалено
            return "for /l %i in (1,1,30) do @(ping -n 2 127.0.0.1 >nul & " + del + " & " + rd + " & " + done + " exit)";
        }

        /// <summary>Запускает удаление; вызывающий сразу после этого закрывается. false — не запущено.</summary>
        public static bool Schedule(string exePath)
        {
            var cmd = Command(exePath, DataDir);
            if (cmd == null) return false;
            try
            {
                var shell = Environment.GetEnvironmentVariable("ComSpec");
                if (string.IsNullOrEmpty(shell) || !File.Exists(shell)) shell = "cmd.exe";
                var psi = new ProcessStartInfo(shell!, "/d /c " + cmd)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    WorkingDirectory = Path.GetTempPath(),   // не папка лаунчера: её cmd держал бы открытой
                };
                Process.Start(psi);
                InstallLog.Write("удалить всё: лаунчер удалит себя после выхода (" + exePath + ")");
                return true;
            }
            catch (Exception ex)
            {
                InstallLog.Write("удалить всё: не запустил удаление лаунчера: " + ex.Message);
                return false;
            }
        }
    }
}
