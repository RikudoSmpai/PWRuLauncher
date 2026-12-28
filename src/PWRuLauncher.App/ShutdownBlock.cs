using System;
using System.Runtime.InteropServices;

namespace PWRuLauncher
{
    /// <summary>Причина, которую Windows пишет на экране «Эти приложения мешают выключению». Без неё там только имя программы.</summary>
    internal static class ShutdownBlock
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool ShutdownBlockReasonCreate(IntPtr window, string reason);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool ShutdownBlockReasonDestroy(IntPtr window);

        /// <summary>reason == null — больше не мешаем. Звать из потока окна.</summary>
        public static void Set(IntPtr window, string? reason)
        {
            if (window == IntPtr.Zero) return;
            if (reason == null) ShutdownBlockReasonDestroy(window); else ShutdownBlockReasonCreate(window, reason);
        }
    }
}
