using System;
using System.ComponentModel;
using Component = PWRuLauncher.Core.Component;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using PWRuLauncher.Core;

namespace PWRuLauncher
{
    public enum Phase { Searching, Install, Installing, Ready, Update, Error }

    /// <summary>Состояние окна: Установить → Распаковка → Играть, Обновить, и Ошибка (игра не найдена).</summary>
    public sealed partial class MainViewModel : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        private readonly Payload? _payload;
        private GameInstall? _game;
        private Installer? _installer;
        private bool _suppressToggles;

        private readonly string _exePath;
        private readonly string? _releasesUrl;
        private ReleaseInfo? _latest;

        /// <summary>Окно просит закрыться (после подмены exe на новую версию).</summary>
        public event Action? RequestClose;

        public MainViewModel(string exePath, string? payloadOverride, string? releasesUrl = null, bool autoCheckUpdates = true, string? gameOverride = null,
                             bool keepDisk = false)
        {
            _exePath = exePath;
            _releasesUrl = releasesUrl;
            var exeDir = Path.GetDirectoryName(exePath);
            try { _payload = Payload.TryOpen(exePath, payloadOverride); }
            catch (Exception ex) { _payload = null; ErrorDetail = "Бандл повреждён: " + ex.Message; }

            Version = _payload != null ? "v" + _payload.Manifest.Version : "dev";
            UpdateStatus = "Версия " + Updates.CurrentVersion + ". Обновления не проверялись.";
            if (autoCheckUpdates) _ = CheckUpdatesAsync(silent: true);
            Work = FindGameAsync(gameOverride, exeDir, keepDisk);
        }

        /// <summary>Начатое окном само: поиск игры, действие тумблера. Тесты ждут конца.</summary>
        internal Task Work { get; private set; }

        /// <summary>Поиск игры ходит по всем дискам, а спящий диск раскручивается секундами. Поэтому он в фоне: обычно успевает
        /// раньше, чем появится окно, а не успел — окно открыто и говорит «Ищу игру…». Путь, указанный за это время руками, главнее.</summary>
        private async Task FindGameAsync(string? key, string? exeDir, bool keepDisk)
        {
            var find = Task.Run(() =>
            {
                try
                {
                    var g = GameMemory.Find(key, exeDir);
                    if (g == null || _payload == null) return g;
                    var inst = new Installer(_payload, g);
                    if (!keepDisk) inst.CleanupAtStart();
                    inst.Inspect();                                               // диск проснулся здесь, а не в потоке окна
                    return g;
                }
                catch (Exception ex) { InstallLog.Write("поиск игры: " + ex.Message); return null; }
            });
            if (!find.Wait(SearchWaitMs))
            {
                ProgressStatus = "Ищу игру…"; ProgressSource = "Диски этого компьютера"; ProgressFraction = 0;
                Phase = Phase.Searching;
            }
            var game = await find;
            if (_pathTouched || _demo) return;
            _game = game;
            _gamePath = game?.Root ?? ""; Raise(nameof(GamePath));                // мимо OnPathEdited: запоминаем только выбор человека
            PathValid = game != null;
            if (game != null) PathHint = GameHint(game);
            else
            {
                PathOpen = true;                 // автопоиск не сработал: путь открыт сразу (шов из хэндоффа)
                PathHint = "Автопоиск не нашёл игру. Укажите папку игры.";
            }
            Refresh();
        }

        /// <summary>Сколько ждать поиск до появления окна.</summary>
        internal static int SearchWaitMs = 400;
        private bool _pathTouched;

        // ------------------------------------------------------------------ свойства окна
        public string Version { get; }

        private Phase _phase;
        public Phase Phase { get => _phase; private set { if (Set(ref _phase, value)) RaisePhaseFlags(); } }
        public bool IsInstall => Phase == Phase.Install;
        public bool IsInstalling => Phase == Phase.Installing;
        /// <summary>Полоса вместо кнопки.</summary>
        public bool IsBusy => IsInstalling || IsSearching;
        public bool IsSearching => Phase == Phase.Searching;
        public bool IsReady => Phase == Phase.Ready;
        public bool IsUpdate => Phase == Phase.Update;
        public bool IsError => Phase == Phase.Error;
        /// <summary>Ничего не выбрано и ничего не стоит — игра запускается в оригинале, кнопка остаётся «Играть».</summary>
        public bool NothingSelected => !VoiceOn && !TextOn;
        public bool PlayMode => IsReady || (IsInstall && NothingSelected);
        public bool PrimaryEnabled => IsInstall || IsReady || IsUpdate;
        public string PrimaryLabel => PlayMode ? "ИГРАТЬ" : IsUpdate ? "ОБНОВИТЬ" : "УСТАНОВИТЬ";
        public bool ShowPlayIcon => PlayMode && !IsError && !IsBusy;
        public bool ShowInstallIcon => (IsInstall && !NothingSelected) || IsUpdate;

        // «О программе» и обновления с GitHub
        private bool _aboutOpen;
        public bool AboutOpen
        {
            get => _aboutOpen;
            set
            {
                // панель закрыли, не подтвердив «Удалить всё» — подтверждение сбрасывается
                if (Set(ref _aboutOpen, value) && !value && _uninstallStage == 1) { SetUninstallStage(0); UninstallStatus = ""; }
            }
        }
        public string AppVersionText => "Версия " + Updates.CurrentVersion;
        public string RepoUrl => Updates.RepoUrl;
        public string ReleasesUrl => Updates.ReleasesPageUrl;
        private string _updateStatus = "";
        public string UpdateStatus { get => _updateStatus; private set => Set(ref _updateStatus, value); }
        private string _updateActionLabel = "Проверить обновления";
        public string UpdateActionLabel { get => _updateActionLabel; private set => Set(ref _updateActionLabel, value); }
        private bool _updateBusy;
        public bool UpdateActionEnabled => !_updateBusy && !IsBusy;
        /// <summary>Тихая точка на кнопке «i»: нашли новую версию при старте, в основном окне ни строки.</summary>
        private bool _updateDot;
        public bool UpdateDot { get => _updateDot; private set => Set(ref _updateDot, value); }
        // «Удалить всё» в «О программе» (Маргулан и игрок в Steam, 17.11): перевод из игры, логи и сам лаунчер.
        // Первый клик — объяснение и «Да, удалить всё», второй — удаление.
        private int _uninstallStage;          // 0 — кнопка, 1 — ждёт подтверждения, 2 — удаляет
        private bool _demo, _torn;            // показ: ничего не трогаем; состояние «оборвана»
        private string _uninstallStatus = "";
        public string UninstallStatus { get => _uninstallStatus; private set => Set(ref _uninstallStatus, value); }
        public string UninstallLabel => _uninstallStage == 1 ? "Да, удалить всё" : _uninstallStage == 2 ? "Удаляю…" : "Удалить всё";
        public bool UninstallEnabled => _uninstallStage != 2 && !IsBusy;
        private string _progressSource = "Копирование с диска";
        public string ProgressSource { get => _progressSource; private set => Set(ref _progressSource, value); }

        private string _errorLabel = "ИГРА НЕ НАЙДЕНА";
        public string ErrorLabel { get => _errorLabel; private set => Set(ref _errorLabel, value); }
        private string _errorDetail = "";
        public string ErrorDetail { get => _errorDetail; private set => Set(ref _errorDetail, value); }

        private string _progressStatus = "";
        public string ProgressStatus { get => _progressStatus; private set => Set(ref _progressStatus, value); }
        private double _progressFraction;
        public double ProgressFraction
        {
            get => _progressFraction;
            private set { if (Set(ref _progressFraction, value)) { Raise(nameof(ProgressWidth)); Raise(nameof(ProgressPercent)); } }
        }
        public double ProgressWidth => Math.Round(368 * Math.Max(0, Math.Min(1, ProgressFraction)));
        public string ProgressPercent => ((int)Math.Round(100 * Math.Max(0, Math.Min(1, ProgressFraction)))).ToString();

        // компоненты
        private bool _voiceOn = true, _textOn = true;
        public bool VoiceOn { get => _voiceOn; set { if (Locked(nameof(VoiceOn))) return; if (Set(ref _voiceOn, value)) Work = OnToggleAsync(Component.Voice, value); } }
        public bool TextOn { get => _textOn; set { if (Locked(nameof(TextOn))) return; if (Set(ref _textOn, value)) Work = OnToggleAsync(Component.Text, value); } }
        /// <summary>Идёт запись: тумблер остаётся как был.</summary>
        private bool Locked(string toggle) { if (!TogglesEnabled && !_suppressToggles) { Raise(toggle); return true; } return false; }
        public bool TogglesEnabled => IsInstall || IsReady || IsUpdate;

        private string _voiceStatus = "", _textStatus = "";
        public string VoiceStatus { get => _voiceStatus; private set => Set(ref _voiceStatus, value); }
        public string TextStatus { get => _textStatus; private set => Set(ref _textStatus, value); }
        public bool StatusesVisible => !IsInstall;

        private string _componentsSummary = "Выбрать компоненты";
        public string ComponentsSummary { get => _componentsSummary; private set => Set(ref _componentsSummary, value); }
        private string _componentsHint = "";
        public string ComponentsHint { get => _componentsHint; private set => Set(ref _componentsHint, value); }

        private string _note = "";
        /// <summary>Заметная строка под кнопкой: что не вышло и что делать. Пока она видна, компоненты свёрнуты — места на всё нет.</summary>
        public string Note { get => _note; private set { if (Set(ref _note, value)) { Raise(nameof(NoteVisible)); Raise(nameof(ComponentsVisible)); } } }
        public bool NoteVisible => Note.Length > 0 && !IsError;
        public bool ComponentsVisible => !IsError && !IsSearching && !NoteVisible;
        public void DismissNote() => Note = "";

        private bool _componentsOpen;
        public bool ComponentsOpen { get => _componentsOpen; set => Set(ref _componentsOpen, value); }

        // путь
        private bool _pathOpen;
        public bool PathOpen { get => _pathOpen; set => Set(ref _pathOpen, value); }
        private string _gamePath = "";
        public string GamePath
        {
            get => _gamePath;
            set
            {
                if (!PathEnabled) { Raise(nameof(GamePath)); return; }            // идёт запись в прежнюю папку
                if (Set(ref _gamePath, value)) OnPathEdited(value);
            }
        }
        public bool PathEnabled => !IsInstalling;
        private bool _pathValid;
        public bool PathValid { get => _pathValid; private set { if (Set(ref _pathValid, value)) Raise(nameof(PathInvalid)); } }
        public bool PathInvalid => !PathValid;
        private string _pathHint = "";
        public string PathHint { get => _pathHint; private set => Set(ref _pathHint, value); }
        public bool BrowseEnabled => !IsInstalling;

        // ------------------------------------------------------------------ логика
        /// <summary>Пересчитать фазу из фактов на диске.</summary>
        private void Refresh(bool keepToggles = false)
        {
            if (_payload == null)
            {
                _installer = null;
                ErrorLabel = "БАНДЛ НЕ НАЙДЕН";
                if (string.IsNullOrEmpty(ErrorDetail)) ErrorDetail = "Рядом с лаунчером нет payload.zip, и в exe ничего не вшито.";
                Phase = Phase.Error;
                return;
            }
            if (_game == null)
            {
                _installer = null;
                ErrorLabel = "ИГРА НЕ НАЙДЕНА";
                ErrorDetail = "";
                Phase = Phase.Error;
                return;
            }
            _installer = new Installer(_payload, _game);
            var st = _installer.Inspect();
            _suppressToggles = true;
            if (st.AnyOutdated)
            {
                // после обновления лаунчера в игре стоит прошлая версия модов — переставить включённые
                _voiceOn = st.VoicePresent; _textOn = st.TextPresent;
                Raise(nameof(VoiceOn)); Raise(nameof(TextOn));
                Phase = Phase.Update;
            }
            else if (st.Any)
            {
                _voiceOn = st.VoiceInstalled; _textOn = st.TextInstalled;
                Raise(nameof(VoiceOn)); Raise(nameof(TextOn));
                Phase = Phase.Ready;
            }
            else
            {
                // после снятия компонентов руками тумблеры не взводим обратно — иначе кажется, что ничего не произошло
                if (!keepToggles) { _voiceOn = true; _textOn = true; }
                Raise(nameof(VoiceOn)); Raise(nameof(TextOn));
                Phase = Phase.Install;
            }
            _suppressToggles = false;
            RaiseSelectionFlags();
            UpdateComponentTexts();
            Note = "";
        }

        private void UpdateComponentTexts()
        {
            switch (Phase)
            {
                case Phase.Install:
                    ComponentsSummary = "Выбрать компоненты";
                    VoiceStatus = ""; TextStatus = "";
                    ComponentsHint = VoiceOn && TextOn ? "Оба включены — установить всё."
                                   : VoiceOn ? "Только озвучка: субтитры и интерфейс останутся английскими."
                                   : TextOn ? "Только текст и интерфейс, без озвучки."
                                   : "Ничего не выбрано — игра запустится в оригинале.";
                    break;
                case Phase.Installing:
                {
                    var now = _installer?.Inspect();
                    ComponentsSummary = "Выбранные компоненты";
                    VoiceStatus = _voiceWork ?? (now?.VoicePresent ?? false ? "Установлено" : "Не установлено");
                    TextStatus = _textWork ?? (now?.TextOurs ?? false ? "Установлено" : "Не установлено");
                    ComponentsHint = _workHint;
                    break;
                }
                case Phase.Ready:
                    ComponentsSummary = "Установленные компоненты";
                    VoiceStatus = VoiceOn ? "Установлено" : "Не установлено";
                    TextStatus = TextOn ? "Установлено" : "Не установлено";
                    ComponentsHint = "Выключить — вернуть оригинал.";
                    break;
                case Phase.Update:
                {
                    var st = _installer?.Inspect();
                    ComponentsSummary = "Установленные компоненты";
                    VoiceStatus = !VoiceOn ? "Не установлено" : (st?.VoiceOutdated ?? false) ? "Есть новая версия" : "Установлено";
                    TextStatus = !TextOn ? "Не установлено" : (st?.TextTorn ?? false) ? "Не закончено" : (st?.TextOutdated ?? false) ? "Есть новая версия" : "Установлено";
                    ComponentsHint = _torn || (st?.Interrupted ?? false)
                        ? "Прошлая установка не закончилась. «Обновить» поставит всё заново."
                        : "Вышла новая версия локализации — обновить установленное.";
                    break;
                }
                default:
                    ComponentsSummary = "Выбрать компоненты";
                    ComponentsHint = "";
                    break;
            }
            Raise(nameof(PrimaryEnabled));
        }

        public async Task PrimaryAsync()
        {
            if (PlayMode)
            {
                try { GameLauncher.Launch(_game!); }
                catch (Exception ex) { Note = "Не удалось запустить игру: " + ex.Message; }
                return;
            }
            if (_installer == null || !(IsInstall || IsUpdate)) return;
            bool voice = VoiceOn, text = TextOn;
            if (IsUpdate)
            {
                var st = _installer.Inspect();
                voice &= st.VoiceOutdated; text &= st.TextOutdated;
            }
            await InstallAsync(voice, text);
        }

        private Task<bool> InstallAsync(bool voice, bool text)
        {
            SetWork(voice ? "Копируется" : null, text ? "Копируется" : null, "Копирование с диска. Дождитесь завершения.");
            return WriteAsync("Копирование с диска", "Подготовка…", p => _installer!.InstallAsync(voice, text, p, CancellationToken.None));
        }

        /// <summary>Установка или снятие; ошибка — заметной строкой под кнопкой. false — не вышло.</summary>
        private async Task<bool> WriteAsync(string source, string status, Func<IProgress<InstallProgress>, Task> write)
        {
            var error = await WriteToGameAsync(source, status, write);
            Refresh(keepToggles: true);
            Note = error;
            return error.Length == 0;
        }

        /// <summary>Любая запись в игру: полоса вместо кнопки, окно не закрывается и папку не меняет. Возвращает ошибку или "".</summary>
        private async Task<string> WriteToGameAsync(string source, string status, Func<IProgress<InstallProgress>, Task> write)
        {
            WriteBegins(WritingText, WritingStuckText);
            ProgressSource = source; ProgressStatus = status; ProgressFraction = 0;
            Phase = Phase.Installing;
            UpdateComponentTexts();
            string error = "";
            try
            {
                await write(new Progress<InstallProgress>(Moved));
                Moved(new InstallProgress("Готово", 1));                          // вести от полосы могут опоздать, а предупреждение уже не верно
                await Task.Delay(350);
            }
            catch (Exception ex) { error = ex.Message; }
            WriteDone();
            return error;
        }

        /// <summary>Запись или закачка продвинулась.</summary>
        private void Moved(InstallProgress x)
        {
            NotStuck();
            ProgressStatus = x.Status;
            if (!double.IsNaN(x.Fraction)) ProgressFraction = x.Fraction;
        }

        // что сейчас происходит с компонентами: null — его не трогаем
        private string? _voiceWork, _textWork;
        private string _workHint = "";
        private void SetWork(string? voice, string? text, string hint) { _voiceWork = voice; _textWork = text; _workHint = hint; }

        /// <summary>Тумблер после установки = действие: выключил — вернул оригинал, включил — поставил с диска.</summary>
        private async Task OnToggleAsync(Component c, bool on)
        {
            RaiseSelectionFlags();
            if (_suppressToggles) return;
            Note = "";
            if (IsInstall) { UpdateComponentTexts(); return; }
            if (_installer == null) return;
            bool voice = c == Component.Voice;
            if (on) { await InstallAsync(voice, !voice); return; }

            SetWork(voice ? "Удаляется" : null, voice ? null : "Удаляется", "Возвращаю оригинальные файлы. Дождитесь завершения.");
            var inst = _installer;
            if (!await WriteAsync("Возврат к оригиналу", voice ? "Убираю озвучку…" : "Убираю субтитры…", p => inst.RemoveAsync(voice, !voice, p))) return;
            // интро стоит, пока включён хоть один компонент; «интро возвращено» — только когда его правда сняли
            bool introLeft = inst.Inspect().IntroPresent;
            ComponentsHint = voice
                ? (introLeft ? "Озвучка удалена, в игре оригинальные голоса." : "Озвучка удалена, в игре оригинальные голоса и интро.")
                : (introLeft ? "Субтитры и интерфейс удалены. Интро уйдёт вместе с озвучкой." : "Субтитры и интерфейс удалены, интро возвращено.");
        }

        private void OnPathEdited(string value)
        {
            var g = GameInstall.FromAnyPath(value);
            PathValid = g != null;
            if (g == null)
            {
                PathHint = string.IsNullOrWhiteSpace(value) ? "Укажите папку игры." : "В этой папке нет Project Wingman.";
                if (_game != null) { _game = null; Refresh(); }
                return;
            }
            PathHint = GameHint(g);
            _pathTouched = true;
            if (!_demo) GameMemory.Save(g);
            if (_game == null || !string.Equals(_game.Root, g.Root, StringComparison.OrdinalIgnoreCase))
            {
                _game = g;
                Refresh();
            }
        }

        private static string GameHint(GameInstall g) => g.IsSteamCopy ? "Steam-копия: игра запустится через Steam." : "Папка игры найдена.";

        public void SetPathFromPicker(string folder) => GamePath = folder;

        /// <summary>Режим показа: --demo … (список в docs/DEVELOPMENT.md). Диск не трогается.</summary>
        public void ApplyDemo(string demo)
        {
            // «…-path»: то же состояние с раскрытым путём к игре — тело окна ниже всего (так «О программе» и сломался, 22.11)
            bool pathOpen = demo.EndsWith("-path", StringComparison.Ordinal);
            if (pathOpen) demo = demo.Substring(0, demo.Length - "-path".Length);
            _suppressToggles = true;
            _installer = null;
            _demo = true;           // показ: «Удалить всё» ничего не трогает
            WriteDone(); SetDownload(null);
            switch (demo)
            {
                case "installing":
                    Phase = Phase.Installing; _voiceOn = true; _textOn = true;
                    ProgressStatus = "Распаковываю озвучку…"; ProgressFraction = 0.67;
                    SetWork("Копируется", "Копируется", "Копирование с диска. Дождитесь завершения.");
                    ComponentsOpen = true;
                    break;
                case "closing":
                case "closing-stuck":
                    Phase = Phase.Installing; _voiceOn = true; _textOn = true; ComponentsOpen = true;
                    WriteBegins(WritingText, WritingStuckText);
                    if (demo == "closing-stuck") StuckAfter = TimeSpan.Zero;
                    ProgressStatus = "Распаковываю озвучку…"; ProgressFraction = 0.67;
                    break;
                case "searching":
                    ProgressStatus = "Ищу игру…"; ProgressSource = "Диски этого компьютера"; ProgressFraction = 0;
                    Phase = Phase.Searching;
                    break;
                case "removing":
                    Phase = Phase.Installing; _voiceOn = false; _textOn = true;
                    ProgressStatus = "Убираю озвучку…"; ProgressFraction = 0; ProgressSource = "Возврат к оригиналу";
                    SetWork("Удаляется", "Установлено", "Возвращаю оригинальные файлы. Дождитесь завершения.");
                    ComponentsOpen = true;
                    break;
                case "waiting":
                    Phase = Phase.Installing; _voiceOn = true; _textOn = true;
                    ProgressStatus = "Жду: занят " + Installer.VoicePak; ProgressFraction = 1;
                    SetWork("Копируется", "Копируется", "Копирование с диска. Дождитесь завершения.");
                    ComponentsOpen = true;
                    break;
                case "noroom":
                    Phase = Phase.Update; _voiceOn = true; _textOn = true; ComponentsOpen = true;
                    Note = "Мало места на диске D: нужно 165 МБ, свободно 40 МБ, не хватает 125 МБ. Установленный перевод остался на месте.";
                    break;
                case "noaccess":
                    Phase = Phase.Install; _voiceOn = true; _textOn = true; ComponentsOpen = true;
                    Note = "Нет доступа к файлам игры. Закройте игру и повторите. Не поможет — запустите лаунчер от имени администратора. " +
                           "(Отказано в доступе по пути \"D:\\Games\\Project Wingman\\ProjectWingman\\Binaries\\Win64\\PWRU_new\".)";
                    break;
                case "downloading":
                    Phase = Phase.Installing; _voiceOn = true; _textOn = true;
                    ProgressStatus = "Скачиваю версию 1.1.0…"; ProgressFraction = 0.38; ProgressSource = "GitHub";
                    SetDownload(new CancellationTokenSource());
                    break;
                case "ready":
                    Phase = Phase.Ready; _voiceOn = true; _textOn = true; ComponentsOpen = true;
                    break;
                case "error":
                    Phase = Phase.Error; ErrorLabel = "ИГРА НЕ НАЙДЕНА"; ErrorDetail = "";
                    GamePath = ""; PathValid = false; PathOpen = true;
                    PathHint = "Автопоиск не нашёл игру. Укажите папку игры.";
                    break;
                case "nothing":
                    Phase = Phase.Install; _voiceOn = false; _textOn = false; ComponentsOpen = true;
                    break;
                case "about":
                    Phase = Phase.Ready; _voiceOn = true; _textOn = true; AboutOpen = true;
                    UpdateStatus = "Доступна версия 1.1.0 (у вас " + Updates.CurrentVersion + ")."; UpdateActionLabel = "Скачать и установить"; UpdateDot = true;
                    break;
                case "about-latest":
                    Phase = Phase.Ready; _voiceOn = true; _textOn = true; AboutOpen = true;
                    UpdateStatus = "У вас последняя версия (" + Updates.CurrentVersion + ").";
                    break;
                case "interrupted":
                    _torn = true;
                    Phase = Phase.Update; _voiceOn = true; _textOn = true; ComponentsOpen = true;
                    break;
                case "update":
                    Phase = Phase.Update; _voiceOn = true; _textOn = true; ComponentsOpen = true;
                    break;
                case "uninstall-failed":
                    Phase = Phase.Ready; _voiceOn = true; _textOn = true; AboutOpen = true;
                    UpdateStatus = "У вас последняя версия (" + Updates.CurrentVersion + ").";
                    UninstallStatus = "Не удалось: Нет доступа к файлам игры. Закройте игру и повторите. Не поможет — запустите лаунчер от имени администратора. " +
                                      "(Отказано в доступе по пути \"D:\\Games\\Project Wingman\\ProjectWingman\\Binaries\\Win64\\PWRU_new\".)";
                    break;
                case "uninstall":
                    Phase = Phase.Ready; _voiceOn = true; _textOn = true; AboutOpen = true;
                    UpdateStatus = "У вас последняя версия (" + Updates.CurrentVersion + ").";
                    SetUninstallStage(1);
                    UninstallStatus = "Уберёт озвучку, субтитры, UE4SS и интро VGS — игра станет как из Steam. Потом удалит лаунчер, журнал установки оставит.";
                    break;
                default:
                    Phase = Phase.Install; _voiceOn = true; _textOn = true; ComponentsOpen = true;
                    break;
            }
            if (Phase != Phase.Error && string.IsNullOrEmpty(GamePath)) { GamePath = @"D:\Games\Project Wingman"; PathValid = true; }
            if (pathOpen) PathOpen = true;
            Raise(nameof(VoiceOn)); Raise(nameof(TextOn));
            RaiseSelectionFlags();
            UpdateComponentTexts();
            _suppressToggles = false;
        }

        // ------------------------------------------------------------------ INotifyPropertyChanged
        private void RaisePhaseFlags()
        {
            foreach (var n in new[] { nameof(IsInstall), nameof(IsBusy), nameof(IsSearching), nameof(IsInstalling), nameof(IsReady), nameof(IsUpdate), nameof(IsError),
                                      nameof(PrimaryEnabled), nameof(PrimaryLabel), nameof(TogglesEnabled),
                                      nameof(StatusesVisible), nameof(BrowseEnabled), nameof(PathEnabled), nameof(UpdateActionEnabled), nameof(UninstallEnabled),
                                      nameof(NothingSelected), nameof(PlayMode), nameof(ShowPlayIcon), nameof(ShowInstallIcon),
                                      nameof(NoteVisible), nameof(ComponentsVisible) })
                Raise(n);
        }

        // ------------------------------------------------------------------ обновления с GitHub
        /// <summary>Проверка последнего релиза. silent — при старте: молча, только точка на «i».</summary>
        public async Task CheckUpdatesAsync(bool silent)
        {
            if (_updateBusy) return;
            _updateBusy = true; Raise(nameof(UpdateActionEnabled));
            if (!silent) UpdateStatus = "Проверяю обновления…";
            try
            {
                var latest = await Updates.FetchLatestAsync(_releasesUrl, CancellationToken.None, CheckMs);
                _latest = latest;
                var cur = Updates.CurrentVersion;
                var v = latest.Version;
                if (v != null && v > cur && latest.Exe != null)
                {
                    UpdateStatus = $"Доступна версия {v} (у вас {cur}).";
                    UpdateActionLabel = "Скачать и установить";
                    UpdateDot = true;
                    AboutOpen = true;          // нашли новую версию — панель открывается сама (решение фаундера)
                }
                else
                {
                    UpdateStatus = $"У вас последняя версия ({cur}).";
                    UpdateActionLabel = "Проверить обновления";
                    UpdateDot = false;
                }
            }
            catch (Exception ex)
            {
                if (!silent) UpdateStatus = "Не удалось проверить обновления: " + Short(ex);
                _latest = null;
            }
            finally { _updateBusy = false; Raise(nameof(UpdateActionEnabled)); }
        }

        /// <summary>Кнопка в панели: либо проверить, либо скачать найденную версию и подменить себя.</summary>
        public async Task UpdateActionAsync()
        {
            var latest = _latest;
            if (latest?.Exe == null || latest.Version == null || latest.Version <= Updates.CurrentVersion)
            {
                await CheckUpdatesAsync(silent: false);
                return;
            }
            if (IsBusy || _updateBusy) return;
            _updateBusy = true; Raise(nameof(UpdateActionEnabled));
            var prevPhase = Phase;
            Note = "";
            AboutOpen = false;                                                    // полоса загрузки и «Отмена» — в основном окне
            Phase = Phase.Installing;
            ProgressSource = "GitHub";
            ProgressStatus = $"Скачиваю версию {latest.Version}…"; ProgressFraction = 0;
            var cancel = new CancellationTokenSource();
            try
            {
                var p = new Progress<InstallProgress>(Moved);
                SetDownload(cancel);
                string staged;
                try { staged = await Task.Run(() => Updates.DownloadVerifiedAsync(latest, _exePath, p, cancel.Token, StallMs)); }
                finally { SetDownload(null); }                                    // подмену файла уже не прервать
                WriteBegins(UpdatingText, UpdatingStuckText);
                ProgressStatus = "Перезапуск…"; ProgressFraction = 1;
                await Task.Run(() => SelfUpdate.SwapAndStart(_exePath, staged, ""));
                WriteDone();
                RequestClose?.Invoke();
                return;
            }
            catch (Exception ex)
            {
                InstallLog.Write("обновление лаунчера: " + ex.Message);
                UpdateStatus = cancel.IsCancellationRequested ? "Загрузка отменена." : "Обновление не удалось: " + Short(ex);
            }
            WriteDone();
            _updateBusy = false; Raise(nameof(UpdateActionEnabled));
            Phase = prevPhase;
            Refresh(keepToggles: true);
            AboutOpen = true;
        }

        private CancellationTokenSource? _download;
        private void SetDownload(CancellationTokenSource? c) { _download = c; Raise(nameof(CancelVisible)); }
        /// <summary>«Отмена» рядом с полосой: пока новая версия скачивается.</summary>
        public bool CancelVisible => _download != null;
        public void CancelDownload() => _download?.Cancel();
        /// <summary>Сколько ждать замолчавший сервер при загрузке и при проверке (тесты ставят меньше).</summary>
        internal int StallMs = Updates.StallMs, CheckMs = Updates.TextMs;

        /// <summary>Кнопка «Удалить всё»: первый клик — что будет удалено, второй — снять перевод, удалить лаунчер и закрыться.</summary>
        public async Task UninstallAsync()
        {
            if (_uninstallStage == 2 || IsBusy) return;
            var remover = _installer ?? (_game != null ? Installer.ForRemoval(_game) : null);
            if (_uninstallStage == 0)
            {
                SetUninstallStage(1);
                UninstallStatus = remover != null
                    ? "Уберёт озвучку, субтитры, UE4SS и интро VGS — игра станет как из Steam. Потом удалит лаунчер, журнал установки оставит."
                    : "Папка игры не указана: перевод в игре останется. Удалится только лаунчер, журнал установки останется.";
                return;
            }
            if (_demo) { SetUninstallStage(0); UninstallStatus = "Режим показа: ничего не удалено."; return; }
            SetUninstallStage(2);
            UninstallStatus = remover != null ? "Убираю перевод из игры…" : "";
            SetWork("Удаляется", "Удаляется", "Возвращаю оригинальные файлы. Дождитесь завершения.");
            string error = "";
            if (remover != null) error = await WriteToGameAsync("Возврат к оригиналу", "Убираю перевод из игры…", p => remover.RemoveAllAsync(p));
            if (error.Length > 0) UninstallStatus = "Не удалось: " + error;
            else if (!SelfRemove.Schedule(_exePath)) UninstallStatus = "Перевод удалён. Удалите файл лаунчера сами: " + _exePath;
            else
            {
                UninstallStatus = "Перевод удалён. Лаунчер закроется и удалит себя.";
                await Task.Delay(1500);
                RequestClose?.Invoke();
                return;
            }
            SetUninstallStage(0);
            Refresh(keepToggles: false);
            AboutOpen = true;                                                     // ответ — в этой панели
        }

        private void SetUninstallStage(int stage)
        {
            _uninstallStage = stage;
            Raise(nameof(UninstallLabel)); Raise(nameof(UninstallEnabled));
        }

        private static string Short(Exception ex)
        {
            var e = ex is AggregateException a && a.InnerException != null ? a.InnerException : ex;
            if (e is System.Net.Http.HttpRequestException || e is System.Net.WebException) return "нет связи с GitHub.";
            if (e is OperationCanceledException) return "истекло время ожидания.";
            if (e is UnauthorizedAccessException) return "нет прав на запись в папку лаунчера.";
            return e.Message;
        }

        private void RaiseSelectionFlags()
        {
            foreach (var n in new[] { nameof(NothingSelected), nameof(PlayMode), nameof(PrimaryEnabled), nameof(PrimaryLabel),
                                      nameof(ShowPlayIcon), nameof(ShowInstallIcon) })
                Raise(n);
        }

        private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (Equals(field, value)) return false;
            field = value;
            Raise(name!);
            return true;
        }

        private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
