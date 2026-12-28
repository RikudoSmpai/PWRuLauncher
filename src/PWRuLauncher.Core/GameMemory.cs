using System;
using System.IO;
using System.Text;

namespace PWRuLauncher.Core
{
    /// <summary>Папка игры, которую человек указал сам: game.txt в данных лаунчера. Найденное автопоиском сюда не пишется.</summary>
    public static class GameMemory
    {
        public const string FileName = "game.txt";
        private static string FilePath => Path.Combine(AppData.Root, FileName);

        public static void Save(GameInstall game)
        {
            try
            {
                if (File.Exists(FilePath) && File.ReadAllText(FilePath) == game.Root) return;
                SafeFile.Write(FilePath, Encoding.UTF8.GetBytes(game.Root));
                InstallLog.Write("папка игры выбрана вручную, запомнена: " + game.Root);
            }
            catch (Exception ex) { InstallLog.Write("папка игры не запомнилась: " + ex.Message); }
        }

        /// <summary>null — не запоминали или игры там больше нет. Запись при этом остаётся: диск могли отключить на время.</summary>
        public static GameInstall? Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return null;
                var path = File.ReadAllText(FilePath).Trim();
                var game = GameInstall.IsGameRoot(path) ? GameInstall.FromAnyPath(path) : null;
                if (game == null) InstallLog.Write("в запомненной папке игры нет, ищу сам: " + path);
                return game;
            }
            catch (Exception ex) { InstallLog.Write("запомненная папка игры не прочиталась: " + ex.Message); return null; }
        }

        /// <summary>Папка игры при запуске: ключ --game, запомненная, автопоиск. Ключ задан — других не ищем.</summary>
        public static GameInstall? Find(string? key, string? launcherDir)
        {
            GameInstall? game;
            string from;
            if (key != null) { game = GameInstall.FromAnyPath(key); from = "ключ --game"; }
            else if ((game = Load()) != null) from = "запомненная";
            else { game = AutoDetect(launcherDir); from = "автопоиск"; }
            InstallLog.Write($"папка игры ({from}): {game?.Root ?? "не найдена"}");
            return game;
        }

        /// <summary>Тесты настоящую игру не ищут.</summary>
        internal static Func<string?, GameInstall?> AutoDetect { get; set; } = GameLocator.AutoDetect;
    }
}
