using System;
using System.IO;

namespace PWRuLauncher.Core
{
    /// <summary>Папка данных лаунчера: журнал, библиотеки окна, закачка новой версии, запомненная папка игры.
    /// Одно место на всю программу: тесты и пробы (--data-dir) уводят её к себе и настоящую не трогают.</summary>
    public static class AppData
    {
        public static string Root { get; set; } =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PWRuLauncher");
    }
}
