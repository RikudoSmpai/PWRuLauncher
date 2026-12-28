using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PWRuLauncher.Core
{
    public enum Component { Voice, Text }

    public readonly struct InstallProgress
    {
        public InstallProgress(string status, double fraction) { Status = status; Fraction = fraction; }
        public string Status { get; }
        public double Fraction { get; }
    }

    public sealed class InstallState
    {
        /// <summary>Файлы компонента есть в игре (нашей или прошлой версии).</summary>
        public bool VoicePresent { get; set; }
        public bool TextPresent { get; set; }
        public bool IntroPresent { get; set; }
        /// <summary>Стоит ровно та версия, что в бандле этого exe.</summary>
        public bool VoiceInstalled { get; set; }
        public bool TextInstalled { get; set; }
        /// <summary>Интро VGS — базовый слой: стоит, пока включён хоть один компонент.</summary>
        public bool IntroInstalled { get; set; }
        /// <summary>Есть, но от другой версии бандла — после обновления лаунчера надо переставить.</summary>
        public bool VoiceOutdated => VoicePresent && !VoiceInstalled;
        public bool TextOutdated => TextPresent && !TextInstalled;
        public bool IntroOutdated => IntroPresent && !IntroInstalled;
        public bool Any => VoiceInstalled || TextInstalled;
        /// <summary>Запись оборвалась на полпути: от нашего текста в игре только часть.</summary>
        public bool TextTorn { get; set; }
        /// <summary>Текст в игре наш. Один только dwmapi.dll может быть и от чужого мода.</summary>
        public bool TextOurs { get; set; }
        /// <summary>Компоненты стоят, а до интро прошлая установка не дошла.</summary>
        public bool IntroMissing => (VoicePresent || TextOurs) && !IntroPresent;
        public bool Interrupted => TextTorn || IntroMissing;
        public bool AnyOutdated => VoiceOutdated || TextOutdated || IntroMissing;
    }

    /// <summary>
    /// Раскладка модов по папке игры: паки в ~mods, UE4SS в Binaries\Win64, интро в Content\Movies
    /// с бэкапом оригинала. Маркеры совместимы с прежними установками локализации.
    ///
    /// Всё новое сначала целиком распаковывается рядом (Win64\PWRU_new) и сбрасывается на диск, игра этого не видит. Потом короткая
    /// подмена, одни переименования: прежнее уходит в Win64\PWRU_old, новое встаёт на место. Не вышло — переименования
    /// отматываются, прежний перевод остаётся. Отключили питание — dwmapi.dll, который включает весь слой UE4SS, снимается первым и
    /// ставится последним, поэтому игра видит слой либо целым, либо никаким; маркер пишется в самом конце.
    /// </summary>
    public sealed class Installer
    {
        public const string VoicePak = "PW_RU_Voice.pak";
        public const string SubsPak = "PW_RU_Subs.pak";
        public const string OldComboPak = "VGS_PW_Russian_Voice.pak";
        public const string BundleMarker = "PWRU_bundle.info";
        public const string MoviesMarker = "PWRU_movies.info";
        public const string MovieBackupSuffix = ".pwru-orig";
        /// <summary>Сюда распаковывается новое и сюда уходит прежнее на время подмены. Обе — в Binaries\Win64.</summary>
        public const string NewDirName = "PWRU_new", OldDirName = "PWRU_old";
        /// <summary>Загрузчик UE4SS: нет его — игра не видит ни UE4SS, ни модов.</summary>
        private const string Loader = "dwmapi.dll";
        private static readonly string[] Ue4ssWin64Files = { Loader, "UE4SS.dll", "UE4SS-settings.ini" };
        /// <summary>Лог прошлого запуска игры: не удаляем, а переименовываем — иначе каждое обновление стирает
        /// улики упавшего запуска (bugs/2026-09-21-fatal-error-pri-obnovlenii-modov).</summary>
        public const string Ue4ssLog = "UE4SS.log";
        public const string Ue4ssPrevLog = "UE4SS.prev.log";
        public const string GameProcessName = "ProjectWingman-Win64-Shipping";
        private const string ModsFolder = "Mods";
        private static readonly string[] Ue4ssLogicModsFiles = { "ModOK.pak" };

        private readonly Payload? _payload;
        private readonly GameInstall _game;

        public Installer(Payload payload, GameInstall game) { _payload = payload; _game = game; }
        private Installer(GameInstall game) { _game = game; }

        /// <summary>Только для «Удалить всё»: снятие не читает бандл, поэтому работает и без него
        /// (лаунчер без бандла внутри, битый бандл). Inspect/Install у такого объекта вызывать нельзя.</summary>
        public static Installer ForRemoval(GameInstall game) => new Installer(game);

        private Payload Bundle => _payload ?? throw new InvalidOperationException("нет бандла");

        // для тестов: сколько места, запущена ли игра, и вызов перед каждым изменением на диске
        internal Func<string, long> DiskFree { get; set; } = path => DefaultDiskFree(path);
        internal static Func<string, long> DefaultDiskFree { get; set; } = Disks.Free;
        internal static Func<bool> GameRunning { get; set; } = IsGameRunning;
        internal Action<string>? Step { get; set; }

        private string VoicePath => Path.Combine(_game.ModsDir, VoicePak);
        private string SubsPath => Path.Combine(_game.ModsDir, SubsPak);
        private string LoaderPath => Path.Combine(_game.Win64Dir, Loader);
        private string ModsPath => Path.Combine(_game.Win64Dir, ModsFolder);
        private string BundleMarkerPath => Path.Combine(ModsPath, BundleMarker);
        private string MoviesMarkerPath => Path.Combine(_game.MoviesDir, MoviesMarker);
        private string NewDir => Path.Combine(_game.Win64Dir, NewDirName);
        private string OldDir => Path.Combine(_game.Win64Dir, OldDirName);

        // ------------------------------------------------------------------ состояние
        public InstallState Inspect()
        {
            var m = Bundle.Manifest;
            bool subs = File.Exists(SubsPath), marker = File.Exists(BundleMarkerPath), loader = File.Exists(LoaderPath);
            return new InstallState
            {
                VoicePresent = File.Exists(VoicePath),
                TextPresent = subs || marker || loader,
                IntroPresent = File.Exists(MoviesMarkerPath),
                VoiceInstalled = SizeMatches(VoicePath, m.VoiceSize),
                TextInstalled = SizeMatches(SubsPath, m.SubsSize) && ReadFirstLong(BundleMarkerPath) == m.BundleStamp && loader,
                TextOurs = subs || marker,
                TextTorn = (subs || marker) && !(subs && marker && loader),
                IntroInstalled = ReadFirstLong(MoviesMarkerPath) == m.BundleStamp,
            };
        }

        /// <summary>В игре есть наш текст, хотя бы кусок.</summary>
        private bool OurText => File.Exists(SubsPath) || File.Exists(BundleMarkerPath);

        private static bool SizeMatches(string path, long size)
        {
            try { return File.Exists(path) && new FileInfo(path).Length == size; } catch { return false; }
        }

        private static long? ReadFirstLong(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                using var r = new StreamReader(path);
                var line = r.ReadLine();
                return line != null && long.TryParse(line.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : (long?)null;
            }
            catch { return null; }
        }

        // ------------------------------------------------------------------ кнопки окна
        /// <summary>Поставить выбранное. Интро VGS — базовый слой: ставится вместе с любым компонентом. Ни одного компонента — доставить
        /// только интро, если его не хватает.</summary>
        public Task InstallAsync(bool voice, bool text, IProgress<InstallProgress> progress, CancellationToken ct) =>
            WriteAsync(() => Install(voice, text, progress, ct));

        /// <summary>Снять выбранное. Интро уходит, когда не остаётся ни одного компонента.</summary>
        public Task RemoveAsync(bool voice, bool text, IProgress<InstallProgress> progress) =>
            WriteAsync(() => Remove(voice, text, all: false, progress));

        /// <summary>«Удалить всё» (Маргулан и игрок в Steam, 17.11): оба компонента, интро, лог UE4SS и пустые
        /// папки модов, которые создала установка. Только наши файлы и папка UE4SS Mods — игра как из Steam.
        /// В конце проверка: если что-то осталось (файл занят), ошибка наружу, лаунчер себя не удаляет.</summary>
        public Task RemoveAllAsync(IProgress<InstallProgress>? progress = null) =>
            WriteAsync(() => Remove(true, true, all: true, progress ?? new SyncProgress<InstallProgress>(_ => { })));

        /// <summary>При запуске лаунчера: убрать обрывки оборванной записи и вернуть оригинал интро, если запись оборвалась на нём.
        /// Игра запущена или пишет другое окно — не мешаем, уберём в другой раз.</summary>
        public void CleanupAtStart()
        {
            try { if (!GameRunning()) GameLock.Try(_game.Root, CleanLeftovers); }
            catch (Exception ex) { InstallLog.Write("обрывки прошлой записи не убраны: " + ex.Message); }
        }

        private Task WriteAsync(Action write) => Task.Run(() =>
        {
            EnsureGameClosed();
            try { GameLock.Run(_game.Root, write); }
            catch (UnauthorizedAccessException ex)
            {
                InstallLog.Write("нет доступа: " + ex.Message);
                throw new IOException("Нет доступа к файлам игры. Закройте игру и повторите. Не поможет — запустите лаунчер от имени администратора. (" + ex.Message + ")", ex);
            }
            catch (Exception ex) { InstallLog.Write("ошибка: " + ex.Message); throw; }
        });

        // ------------------------------------------------------------------ установка
        private sealed class Piece
        {
            public ZipArchiveEntry Entry = null!;
            /// <summary>Куда распакован внутри PWRU_new.</summary>
            public string Staged = "";
            /// <summary>Место в игре; null — файл едет вместе со всей папкой Mods.</summary>
            public string? Dest;
            public string Status = "";
        }

        private void Install(bool voice, bool text, IProgress<InstallProgress> progress, CancellationToken ct)
        {
            var m = Bundle.Manifest;
            CleanLeftovers();
            var st = Inspect();
            bool intro = !st.IntroInstalled && (voice || text || st.VoicePresent || OurText);
            InstallLog.Write($"установка (бандл {m.BundleStamp}):" + (voice ? " озвучка" : "") + (text ? " текст" : "") + (intro ? " интро" : ""));

            var pieces = new List<Piece>();
            if (text) pieces.Add(Whole(Payload.SubsEntry, "В бандле нет субтитров", SubsPath, "Распаковываю субтитры…"));
            if (text) pieces.AddRange(Layer());
            if (intro) pieces.AddRange(Movies());
            if (voice) pieces.Add(Whole(Payload.VoiceEntry, "В бандле нет озвучки", VoicePath, "Распаковываю озвучку…"));
            long total = pieces.Sum(p => p.Entry.Length);
            EnsureRoom(total);
            try
            {
                long done = 0;
                foreach (var p in pieces)
                {
                    Step?.Invoke("распаковка " + Path.GetFileName(p.Staged));
                    Extract(p, total, done, progress, ct);
                    done += p.Entry.Length;
                }
                if (text)
                {
                    Directory.CreateDirectory(Path.Combine(NewDir, "bin", ModsFolder));
                    SafeFile.Write(Path.Combine(NewDir, BundleMarker), Encoding.ASCII.GetBytes(m.BundleStamp.ToString(CultureInfo.InvariantCulture)));
                }
                if (intro)
                    SafeFile.Write(Path.Combine(NewDir, MoviesMarker), Encoding.UTF8.GetBytes(m.BundleStamp.ToString(CultureInfo.InvariantCulture) + "\n" +
                        string.Concat(pieces.Where(IsMovie).Select(p => Path.GetFileName(p.Dest) + "\n"))));
                foreach (var p in pieces)
                    if (!SizeMatches(p.Staged, p.Entry.Length))
                        throw new IOException($"{Path.GetFileName(p.Staged)} пропал сразу после распаковки. Похоже, его убрал антивирус: добавьте папку игры в исключения и повторите.");

                progress.Report(new InstallProgress("Ставлю на место…", 1));
                EnsureGameClosed();                                               // пока распаковывали, её могли запустить
                PutInPlace(voice, text, intro, pieces, progress);
                InstallLog.Write("установка: готово");
            }
            finally { TryDeleteTree(NewDir); }
            TryDeleteTree(OldDir);
            progress.Report(new InstallProgress("Готово", 1));
        }

        private static bool IsMovie(Piece p) => p.Entry.FullName.StartsWith(Payload.MoviesPrefix, StringComparison.Ordinal);

        private Piece Whole(string entry, string missing, string dest, string status) => new Piece
        {
            Entry = Bundle.Archive.GetEntry(entry) ?? throw new InvalidDataException(missing),
            Staged = Path.Combine(NewDir, Path.GetFileName(dest)), Dest = dest, Status = status,
        };

        /// <summary>Слой UE4SS из бандла: Win64/… и LogicMods/… (Movies — отдельный слой).</summary>
        private IEnumerable<Piece> Layer()
        {
            foreach (var e in Bundle.Archive.Entries)
            {
                if (!e.FullName.StartsWith(Payload.Ue4ssPrefix, StringComparison.Ordinal) || e.FullName.EndsWith("/")) continue;
                var parts = e.FullName.Substring(Payload.Ue4ssPrefix.Length).Split('/');
                if (parts.Length < 2 || Array.IndexOf(parts, "..") >= 0) continue;
                bool win64 = parts[0] == "Win64";
                if (!win64 && parts[0] != "LogicMods") continue;
                bool mod = win64 && parts.Length > 2 && string.Equals(parts[1], ModsFolder, StringComparison.OrdinalIgnoreCase);
                yield return new Piece
                {
                    Entry = e,
                    Staged = Combine(Path.Combine(NewDir, win64 ? "bin" : "logic"), parts, 1),
                    Dest = mod ? null : Combine(win64 ? _game.Win64Dir : _game.LogicModsDir, parts, 1),
                    Status = "Распаковываю интерфейс…",
                };
            }
        }

        private IEnumerable<Piece> Movies()
        {
            foreach (var e in Bundle.Archive.Entries)
            {
                if (!e.FullName.StartsWith(Payload.MoviesPrefix, StringComparison.Ordinal)) continue;
                var name = e.FullName.Substring(Payload.MoviesPrefix.Length);
                if (!IsPlainName(name)) continue;                                 // только плоско
                yield return new Piece { Entry = e, Staged = Path.Combine(NewDir, "movies", name), Dest = Path.Combine(_game.MoviesDir, name), Status = "Копирую интро…" };
            }
        }

        private static bool IsPlainName(string name) => name.Length > 0 && !name.Contains("..") && name.IndexOfAny(new[] { '/', '\\', ':' }) < 0;

        /// <summary>Запас сверх размера файлов: место на диске округляется, и что-то пишет сама Windows.</summary>
        internal const long Reserve = 32L << 20;

        /// <summary>До первого изменения. Прежние файлы лежат, пока пишутся новые, поэтому место нужно на весь новый набор.</summary>
        private void EnsureRoom(long bytes)
        {
            long free = DiskFree(_game.Root), need = bytes + Reserve;
            if (free < 0 || free >= need) return;
            throw new IOException(NoRoomText(need, free));
        }

        private string NoRoomText(long need, long free)
        {
            long mb = 1L << 20, lack = (need - free + mb - 1) / mb;
            var st = Inspect();
            return $"Мало места на диске {Path.GetPathRoot(_game.Root)?.TrimEnd('\\')} нужно {(need + mb - 1) / mb} МБ, свободно {free / mb} МБ, не хватает {lack} МБ." +
                   (st.VoicePresent || OurText ? " Установленный перевод остался на месте." : " В игре ничего не изменено.");
        }

        private void Extract(Piece p, long total, long doneBefore, IProgress<InstallProgress> progress, CancellationToken ct)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(p.Staged)!);
            var buffer = new byte[1 << 20];
            long copied = 0;
            var sw = Stopwatch.StartNew();
            try
            {
                using var src = p.Entry.Open();
                using var dst = new FileStream(p.Staged, FileMode.Create, FileAccess.Write, FileShare.None, buffer.Length);
                int n;
                while ((n = src.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    dst.Write(buffer, 0, n);
                    copied += n;
                    if (sw.ElapsedMilliseconds > 40)
                    {
                        progress.Report(new InstallProgress(p.Status, total > 0 ? (double)(doneBefore + copied) / total : 0));
                        sw.Restart();
                    }
                }
                SafeFile.Flush(dst);
            }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) == 112 || (ex.HResult & 0xFFFF) == 39)      // место кончилось по дороге
            {
                throw new IOException(NoRoomText(total - doneBefore - copied + Reserve, Math.Max(0, DiskFree(_game.Root))), ex);
            }
            InstallLog.Write($"распакован {Path.GetFileName(p.Staged)} ({p.Entry.Length} б)");
            progress.Report(new InstallProgress(p.Status, total > 0 ? (double)(doneBefore + p.Entry.Length) / total : 0));
        }

        /// <summary>Подмена: только переименования на одном диске.</summary>
        private void PutInPlace(bool voice, bool text, bool intro, List<Piece> pieces, IProgress<InstallProgress> progress)
        {
            var single = pieces.Where(p => p.Dest != null && p.Dest != VoicePath && !IsMovie(p)).ToList();
            var busy = new List<string>();
            if (text) { busy.AddRange(TextFiles()); busy.AddRange(single.Select(p => p.Dest!)); }
            if (voice) busy.Add(VoicePath);
            if (intro) busy.AddRange(MovieNames().Select(n => Path.Combine(_game.MoviesDir, n)).Concat(pieces.Where(IsMovie).Select(p => p.Dest!)));
            WaitUntilFree(busy, progress);

            var swap = new Swap(this);
            try
            {
                if (text)
                {
                    RotateLog();
                    swap.Take(LoaderPath);                                        // первым: дальше игра слоя не видит
                    foreach (var f in TextFiles()) swap.Take(f);
                    foreach (var p in single.Where(p => p.Dest != LoaderPath)) { swap.Take(p.Dest!); swap.Move(p.Staged, p.Dest!); }
                    swap.Take(ModsPath);
                    swap.Move(Path.Combine(NewDir, "bin", ModsFolder), ModsPath);
                }
                if (intro) PutIntro(swap, pieces.Where(IsMovie).ToList());
                foreach (var p in single.Where(p => p.Dest == LoaderPath)) swap.Move(p.Staged, p.Dest!);
                if (voice) swap.Replace(Path.Combine(NewDir, VoicePak), VoicePath);
                if (text) swap.Move(Path.Combine(NewDir, BundleMarker), BundleMarkerPath);
            }
            catch (Exception ex) { swap.Undo(ex); throw; }
            if (voice || text) TryDelete(Path.Combine(_game.ModsDir, OldComboPak));
        }

        /// <summary>Наши файлы текста, кроме папки Mods.</summary>
        private IEnumerable<string> TextFiles() =>
            Ue4ssWin64Files.Select(f => Path.Combine(_game.Win64Dir, f)).Concat(new[] { SubsPath })
                           .Concat(Ue4ssLogicModsFiles.Select(f => Path.Combine(_game.LogicModsDir, f)));

        // ------------------------------------------------------------------ снятие
        private void Remove(bool voice, bool text, bool all, IProgress<InstallProgress> progress)
        {
            InstallLog.Write(all ? "удалить всё: начало" : "снятие:" + (voice ? " озвучка" : "") + (text ? " текст" : ""));
            CleanLeftovers();
            var files = new List<string>();
            if (text) files.AddRange(TextFiles());
            if (voice) files.Add(VoicePath);
            if (all) files.Add(Path.Combine(_game.ModsDir, OldComboPak));
            bool intro = all || ((voice || !File.Exists(VoicePath)) && (text || !OurText));
            WaitUntilFree(intro ? files.Concat(MovieNames().Select(n => Path.Combine(_game.MoviesDir, n))) : files, progress);

            var swap = new Swap(this);
            try
            {
                if (text) RotateLog();
                foreach (var f in files) swap.Take(f);                            // первым в списке — загрузчик UE4SS
                if (text) swap.Take(ModsPath);
                if (all) foreach (var log in new[] { Ue4ssLog, Ue4ssPrevLog }) swap.Take(Path.Combine(_game.Win64Dir, log));   // обычное снятие оставляет
                if (intro) RestoreMovies(swap);                                                                                // их для разбора падений
            }
            catch (Exception ex) { swap.Undo(ex); throw; }
            TryDeleteTree(OldDir);
            if (!all) { InstallLog.Write("снятие: готово"); return; }

            RemoveDirIfEmpty(_game.ModsDir);
            RemoveDirIfEmpty(_game.LogicModsDir);
            var left = files.Concat(new[] { MoviesMarkerPath }).Where(File.Exists).Concat(new[] { ModsPath, OldDir, NewDir }.Where(Directory.Exists))
                            .Select(Path.GetFileName).ToList();
            if (left.Count > 0)
            {
                InstallLog.Write("удалить всё: осталось " + string.Join(", ", left));
                throw new IOException("Не удалось удалить: " + string.Join(", ", left) + ". Закройте игру и повторите.");
            }
            InstallLog.Write("удалить всё: готово");
        }

        private static void RemoveDirIfEmpty(string dir)
        {
            try { if (Directory.Exists(dir) && Directory.GetFileSystemEntries(dir).Length == 0) Directory.Delete(dir); }
            catch { /* не пустая или занята — оставляем */ }
        }

        /// <summary>UE4SS.log не удаляется, а становится UE4SS.prev.log: это лог последнего запуска игры,
        /// и именно он нужен, когда игра упала во время или сразу после обновления.</summary>
        private void RotateLog()
        {
            var log = Path.Combine(_game.Win64Dir, Ue4ssLog);
            if (!File.Exists(log)) return;
            try { SafeFile.Move(log, Path.Combine(_game.Win64Dir, Ue4ssPrevLog)); InstallLog.Write($"{Ue4ssLog} -> {Ue4ssPrevLog}"); }
            catch (Exception ex) { InstallLog.Write($"{Ue4ssLog}: не переименован ({ex.Message})"); }
        }

        /// <summary>Игра запущена — ничего не трогаем. До 24.09 лаунчер узнавал об этом только по залоченному
        /// файлу, уже снеся часть слоя модов: запущенная игра видела неполный набор и падала с Fatal Error.</summary>
        public static bool IsGameRunning()
        {
            try { return Process.GetProcessesByName(GameProcessName).Length > 0; } catch { return false; }
        }

        private static void EnsureGameClosed()
        {
            if (!GameRunning()) return;
            InstallLog.Write("отказ: игра запущена");
            throw new IOException("Игра запущена — закройте её и повторите.");
        }

        // ------------------------------------------------------------------ интро
        /// <summary>Ролики, которых касалась установка: из маркера и по сохранённым оригиналам. Второе нужно, если запись оборвалась
        /// раньше маркера: оригинал уже в .pwru-orig, а записи о подмене ещё нет.</summary>
        private List<string> MovieNames()
        {
            var names = new List<string>();
            try { if (File.Exists(MoviesMarkerPath)) names.AddRange(File.ReadAllLines(MoviesMarkerPath).Skip(1).Select(x => x.Trim())); } catch { }
            names.AddRange(SavedOriginals());
            return names.Where(IsPlainName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        private IEnumerable<string> SavedOriginals() => !Directory.Exists(_game.MoviesDir) ? Enumerable.Empty<string>() :
            Directory.GetFiles(_game.MoviesDir, "*" + MovieBackupSuffix).Select(f => Path.GetFileName(f)).Select(n => n.Substring(0, n.Length - MovieBackupSuffix.Length));

        /// <summary>Маркер прочь, оригиналы роликов на место. Маркер первым: оборвись здесь запись, сохранённый оригинал без маркера
        /// вернёт следующий запуск, а маркер без оригинала велел бы удалить уже возвращённый родной ролик.</summary>
        private void RestoreMovies(Swap swap)
        {
            var names = MovieNames();
            swap.Take(MoviesMarkerPath);
            foreach (var name in names)
            {
                var ours = Path.Combine(_game.MoviesDir, name);
                var orig = ours + MovieBackupSuffix;
                if (File.Exists(orig)) { swap.Take(ours); swap.Move(orig, ours); InstallLog.Write("интро: оригинал возвращён, " + name); }
                // оригинала нет: его вернули руками или через Steam, и на месте лежит уже родной файл. Удаляем, только если он точно наш
                else if (IsBundled(ours)) swap.Take(ours);
                else InstallLog.Write("интро: на месте не наш файл, не трогаю, " + name);
            }
        }

        /// <summary>Файл байт в байт как ролик из бандла.</summary>
        private bool IsBundled(string movie)
        {
            var e = _payload?.Archive.GetEntry(Payload.MoviesPrefix + Path.GetFileName(movie));
            if (e == null || !SizeMatches(movie, e.Length)) return false;
            using var ours = new MemoryStream();
            using (var s = e.Open()) s.CopyTo(ours);
            return File.ReadAllBytes(movie).SequenceEqual(ours.ToArray());
        }

        /// <summary>Оригинал уходит в .pwru-orig, наш ролик на его место, маркер последним.</summary>
        private void PutIntro(Swap swap, List<Piece> movies)
        {
            RestoreMovies(swap);                          // чистая переустановка: оригиналы на место, потом наши
            foreach (var p in movies)
            {
                if (File.Exists(p.Dest)) swap.Move(p.Dest!, p.Dest + MovieBackupSuffix);
                swap.Move(p.Staged, p.Dest!);
            }
            swap.Move(Path.Combine(NewDir, MoviesMarker), MoviesMarkerPath);
        }

        // ------------------------------------------------------------------ подмена и уборка
        /// <summary>Переименования подмены по порядку, чтобы при сбое отмотать их назад.</summary>
        private sealed class Swap
        {
            private readonly Installer _i;
            private readonly List<KeyValuePair<string, string>> _done = new List<KeyValuePair<string, string>>();
            public Swap(Installer i) { _i = i; }

            /// <summary>Прежний файл или папка — в PWRU_old. Нет такого — нечего и убирать.</summary>
            public void Take(string path)
            {
                if (!File.Exists(path) && !Directory.Exists(path)) return;
                Directory.CreateDirectory(_i.OldDir);
                Move(path, Path.Combine(_i.OldDir, _done.Count.ToString("00", CultureInfo.InvariantCulture)));
                InstallLog.Write("снят " + Path.GetFileName(path));
            }

            public void Move(string from, string to)
            {
                Rename(from, to);
                _done.Add(new KeyValuePair<string, string>(from, to));
            }

            /// <summary>Поверх прежнего одним переименованием: файла не бывает без места ни на миг. Назад не отматывается.</summary>
            public void Replace(string from, string to)
            {
                var was = new FileInfo(to);
                if (was.Exists && was.IsReadOnly) was.IsReadOnly = false;
                Rename(from, to);
            }

            private void Rename(string from, string to)
            {
                _i.Step?.Invoke("подмена " + Path.GetFileName(to));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                Patiently(from, () => SafeFile.Move(from, to));
            }

            /// <summary>Всё назад, с конца. Не вышло на каком-то шаге — дальше не идём: загрузчик UE4SS возвращается последним,
            /// и без него игра запустится, а с половиной слоя упадёт.</summary>
            public void Undo(Exception why)
            {
                InstallLog.Write("подмена не вышла, возвращаю прежнее: " + why.Message);
                try
                {
                    for (int i = _done.Count - 1; i >= 0; i--) Patiently(_done[i].Value, () => SafeFile.Move(_done[i].Value, _done[i].Key));
                    TryDeleteTree(_i.OldDir);
                    InstallLog.Write("прежнее возвращено");
                }
                catch (Exception ex) { InstallLog.Write("прежнее вернулось не всё: " + ex.Message); }
            }
        }

        /// <summary>Файл или папку ненадолго занимает антивирус или Проводник: несколько попыток.</summary>
        private static void Patiently(string path, Action action)
        {
            for (var sw = Stopwatch.StartNew(); ; Thread.Sleep(100))
            {
                try { action(); return; }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    if (sw.ElapsedMilliseconds < Math.Min(3000, BusyFile.WaitMs) && (File.Exists(path) || Directory.Exists(path))) continue;
                    if (ex is UnauthorizedAccessException && !Directory.Exists(path)) throw;
                    throw new IOException($"{Path.GetFileName(path)} занят другой программой. Закройте игру и открытые папки игры и повторите. ({ex.Message})", ex);
                }
            }
        }

        /// <summary>До подмены: все файлы, которые она тронет, свободны. Занятый ждём и говорим об этом в окне.</summary>
        private static void WaitUntilFree(IEnumerable<string> files, IProgress<InstallProgress> progress)
        {
            foreach (var f in files.Distinct(StringComparer.OrdinalIgnoreCase))
                if (File.Exists(f)) BusyFile.Wait(f, progress);
        }

        /// <summary>Убрать обрывки прошлой записи, наши и лаунчера 1.0.8 (.part). Если она оборвалась на интро, вернуть оригинал.</summary>
        private void CleanLeftovers()
        {
            foreach (var d in new[] { NewDir, OldDir }) if (Directory.Exists(d)) { InstallLog.Write("убираю обрывки прошлой записи: " + Path.GetFileName(d)); Patiently(d, () => DeleteTree(d)); }
            foreach (var f in new[] { VoicePath, SubsPath }.Concat(Ue4ssWin64Files.Select(f => Path.Combine(_game.Win64Dir, f)))
                                                           .Concat(MovieNames().Select(n => Path.Combine(_game.MoviesDir, n)))) TryDelete(f + ".part");
            if (File.Exists(MoviesMarkerPath) || !SavedOriginals().Any()) return;
            InstallLog.Write("интро: прошлая запись оборвалась, возвращаю оригинал");
            var swap = new Swap(this);
            try { RestoreMovies(swap); }
            catch (Exception ex) { swap.Undo(ex); throw; }
            TryDeleteTree(OldDir);
        }

        private static string Combine(string root, string[] parts, int from)
        {
            var p = root;
            for (int i = from; i < parts.Length; i++) p = Path.Combine(p, parts[i]);
            return p;
        }

        private static void TryDelete(string path)
        {
            try
            {
                var f = new FileInfo(path);
                if (!f.Exists) return;
                if (f.IsReadOnly) f.IsReadOnly = false;
                f.Delete();
            }
            catch (Exception ex) { InstallLog.Write($"{Path.GetFileName(path)} не удалён: {ex.Message}"); }
        }

        private static void TryDeleteTree(string dir)
        {
            for (int i = 0; ; i++)
            {
                try { DeleteTree(dir); return; }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    if (i < 10) { Thread.Sleep(100); continue; }
                    InstallLog.Write($"{Path.GetFileName(dir)} не удалена, уберу в другой раз: {ex.Message}");
                    return;
                }
            }
        }

        private static void DeleteTree(string dir)
        {
            var d = new DirectoryInfo(dir);
            if (!d.Exists) return;
            Writable(d);
            d.Delete(true);
        }

        /// <summary>«Только чтение» мешает удалению. По ссылкам на другие папки не ходим.</summary>
        private static void Writable(DirectoryInfo d)
        {
            foreach (var f in d.GetFiles()) if (f.IsReadOnly) f.IsReadOnly = false;
            foreach (var sub in d.GetDirectories()) if ((sub.Attributes & FileAttributes.ReparsePoint) == 0) Writable(sub);
        }
    }

    /// <summary>Лог установки: что снесли, что распаковали, во сколько. %LOCALAPPDATA%\PWRuLauncher\install.log,
    /// дописывается, при 2 МБ уходит в install.prev.log. Молчит при любой ошибке — лог не должен ломать установку.</summary>
    public static class InstallLog
    {
        public static string Path =>
            System.IO.Path.Combine(AppData.Root, "install.log");

        private static readonly object Gate = new object();

        public static void Write(string line)
        {
            try
            {
                lock (Gate)
                {
                    var p = Path;
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p)!);
                    if (File.Exists(p) && new FileInfo(p).Length > 2 * 1024 * 1024)
                    {
                        var prev = System.IO.Path.ChangeExtension(p, ".prev.log");
                        try { if (File.Exists(prev)) File.Delete(prev); File.Move(p, prev); } catch { }
                    }
                    File.AppendAllText(p, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}\n");
                }
            }
            catch { /* лог не должен ломать установку */ }
        }
    }

    public static class GameLauncher
    {
        public static void Launch(GameInstall game)
        {
            // другое окно лаунчера меняет файлы: игра увидела бы половину
            if (!GameLock.Try(game.Root, () => Start(game))) throw new IOException(GameLock.BusyText);
        }

        /// <summary>Тесты ничего не запускают.</summary>
        internal static Action<ProcessStartInfo> Run { get; set; } = what => Process.Start(what);

        private static void Start(GameInstall game)
        {
            if (game.IsSteamCopy)
            {
                Run(new ProcessStartInfo("steam://rungameid/" + GameInstall.SteamAppId) { UseShellExecute = true });
                return;
            }
            Run(new ProcessStartInfo(game.ShippingExe)
            {
                WorkingDirectory = Path.GetDirectoryName(game.ShippingExe),
                UseShellExecute = true,
            });
        }
    }
}
