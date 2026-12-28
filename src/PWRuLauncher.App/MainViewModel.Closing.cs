using System;
using System.Diagnostics;
using PWRuLauncher.Core;

namespace PWRuLauncher
{
    /// <summary>Окно не закрывается, пока пишутся файлы: оборванную запись лаунчер починит, но игра до этого останется без части перевода.
    /// Если запись встала насовсем (умер диск, файл держит зависшая программа), через несколько минут окно отпускает второе нажатие.</summary>
    public sealed partial class MainViewModel
    {
        private const string WritingText = "Дождитесь конца записи. Если закрыть лаунчер сейчас, перевод в игре останется наполовину.";
        private const string WritingStuckText = "Запись стоит уже {0} мин. Чтобы всё равно закрыть лаунчер, нажмите ещё раз. " +
                                                "Не запускайте игру, пока снова не откроете лаунчер и не повторите.";
        private const string UpdatingText = "Дождитесь конца обновления, лаунчер перезапустится сам.";
        private const string UpdatingStuckText = "Обновление стоит уже {0} мин. Чтобы всё равно закрыть лаунчер, нажмите ещё раз. " +
                                                 "Если он потом не откроется, скачайте его заново.";

        /// <summary>Сколько полоса должна простоять, чтобы окно разрешило закрыть себя. Больше самого долгого честного ожидания:
        /// новую версию лаунчера ждём две минуты.</summary>
        internal TimeSpan StuckAfter = TimeSpan.FromMinutes(3);
        private readonly Stopwatch _still = new Stopwatch();
        private string _stuckText = "";
        private bool _warned;

        private string? _busyText;
        /// <summary>Почему окно сейчас нельзя закрыть; null — можно. Эту же причину Windows показывает при выключении.</summary>
        public string? BusyText { get => _busyText; private set { if (Set(ref _busyText, value)) Raise(nameof(NoteClosable)); } }
        /// <summary>✕ у строки: ошибку можно скрыть, а предупреждение посреди записи — нет.</summary>
        public bool NoteClosable => BusyText == null;

        /// <summary>Окно закрывают. false — нельзя, причина уже в окне. byWindows — выключают компьютер: это не ответ на предупреждение.</summary>
        public bool MayClose(bool byWindows = false)
        {
            if (BusyText == null) return true;
            bool stuck = _still.Elapsed >= StuckAfter;
            if (stuck && _warned && !byWindows)
            {
                InstallLog.Write($"запись стоит {_still.Elapsed.TotalMinutes:0} мин, окно закрыто по второму нажатию: {ProgressStatus}");
                return true;
            }
            AboutOpen = false;                                                    // панель закрывает строку собой
            _warned = stuck && !byWindows;
            Note = _warned ? string.Format(_stuckText, Math.Max(1, (int)_still.Elapsed.TotalMinutes)) : BusyText;
            return false;
        }

        private void WriteBegins(string busy, string stuck)
        {
            _stuckText = stuck; _warned = false;
            _still.Restart();
            Note = "";
            BusyText = busy;
        }

        /// <summary>Полоса сдвинулась: запись жива, предупреждение больше не верно.</summary>
        private void NotStuck()
        {
            _still.Restart();
            if (_warned && BusyText != null) Note = BusyText;
            _warned = false;
        }

        private void WriteDone() { BusyText = null; Note = ""; _warned = false; }
    }
}
