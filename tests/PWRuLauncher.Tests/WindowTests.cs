using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PWRuLauncher.Core;
using Xunit;
using static PWRuLauncher.Tests.Fake;

namespace PWRuLauncher.Tests
{
    /// <summary>Что показывает окно и чего не даёт сделать посреди записи. Самого окна здесь нет, только его логика.</summary>
    public class WindowTests
    {
        private static async Task<MainViewModel> Open(GameInstall g, int bundle = 1)
        {
            // знак % в имени: удалять такой exe лаунчер не берётся, и «Удалить всё» в тестах не запускает cmd
            var vm = new MainViewModel(Path.Combine(g.Root, "нет%.exe"), BundleFile(bundle), null, false, g.Root);
            await Idle(vm);
            return vm;
        }

        private static Task Idle(MainViewModel vm) => Until(() => vm.Work.IsCompleted && !vm.IsBusy, "окно освободилось");

        /// <summary>Дождаться. На сервере сборки всё медленнее, чем дома, поэтому срок с запасом, а ошибка говорит, чего ждали.</summary>
        private static async Task Until(Func<bool> yes, string what)
        {
            for (var sw = Stopwatch.StartNew(); !yes(); await Task.Delay(5)) Assert.True(sw.ElapsedMilliseconds < 60000, "не дождались: " + what);
        }

        /// <summary>Пока тест держит файл, лаунчер ждёт его сколько нужно.</summary>
        private sealed class Patience : IDisposable
        {
            public Patience() { BusyFile.WaitMs = 120000; }
            public void Dispose() { BusyFile.WaitMs = TestData.BusyMs; }
        }

        private static FileStream Hold(GameInstall g, string pak) => new FileStream(Path.Combine(g.ModsDir, pak), FileMode.Open, FileAccess.Read, FileShare.Read);

        [Fact]
        public async Task InstallToggleRemove()
        {
            var g = Game(); var clean = Files(g);
            var vm = await Open(g);
            Assert.Equal((true, "УСТАНОВИТЬ"), (vm.IsInstall, vm.PrimaryLabel));
            await vm.PrimaryAsync();
            Assert.Equal((true, "ИГРАТЬ", "Установлено", "Установлено"), (vm.IsReady, vm.PrimaryLabel, vm.VoiceStatus, vm.TextStatus));
            vm.VoiceOn = false; await Idle(vm);
            Assert.Equal("Озвучка удалена, в игре оригинальные голоса.", vm.ComponentsHint);
            Assert.True(vm.IsReady && !vm.VoiceOn && vm.TextOn);
            vm.VoiceOn = true; await Idle(vm);
            Assert.True(vm.IsReady && vm.VoiceOn && vm.TextOn);
            vm.TextOn = false; await Idle(vm);
            Assert.Contains("Интро уйдёт вместе с озвучкой", vm.ComponentsHint);
            vm.VoiceOn = false; await Idle(vm);
            Assert.Equal("Озвучка удалена, в игре оригинальные голоса и интро.", vm.ComponentsHint);
            Assert.Equal((false, false, "ИГРАТЬ"), (vm.VoiceOn, vm.TextOn, vm.PrimaryLabel));
            Assert.Equal(clean, Files(g));
        }

        /// <summary>Прежний перевод стоит — «Обновить», тумблеры как были. Снятие в этом состоянии убирает и интро прежней версии.</summary>
        [Fact]
        public async Task NewBundle_UpdateKeepsChoice()
        {
            var g = Game(); var clean = Files(g);
            var old = await Open(g);
            old.VoiceOn = false;
            await old.PrimaryAsync();
            var vm = await Open(g, 2);
            Assert.Equal((true, false, true, "Есть новая версия"), (vm.IsUpdate, vm.VoiceOn, vm.TextOn, vm.TextStatus));
            vm.TextOn = false; await Idle(vm);
            Assert.Equal(clean, Files(g));
            Assert.Contains("интро возвращено", vm.ComponentsHint);

            await (await Open(g)).PrimaryAsync();
            vm = await Open(g, 2);
            Assert.True(vm.IsUpdate && vm.VoiceOn && vm.TextOn);
            await vm.PrimaryAsync();
            Assert.True(vm.IsReady && !vm.NoteVisible);
        }

        [Fact]
        public async Task InterruptedInstall_SaysSo_AndUpdateFixes()
        {
            var g = Game();
            await (await Open(g)).PrimaryAsync();
            File.Delete(Path.Combine(g.Win64Dir, "dwmapi.dll"));
            var vm = await Open(g);
            Assert.Equal((true, "ОБНОВИТЬ", "Не закончено"), (vm.IsUpdate, vm.PrimaryLabel, vm.TextStatus));
            Assert.Contains("не закончилась", vm.ComponentsHint);
            await vm.PrimaryAsync();
            Assert.True(vm.IsReady);
            File.Delete(Path.Combine(g.MoviesDir, Core.Installer.MoviesMarker));       // оборвалось на интро
            vm = await Open(g);
            Assert.True(vm.IsUpdate);
            await vm.PrimaryAsync();
            Assert.True(vm.IsReady);
        }

        /// <summary>Установка, снятие тумблером и «Удалить всё» одинаково занимают окно.</summary>
        [Fact]
        public async Task WhileWriting_WindowStays_NothingElseWorks()
        {
            using var patience = new Patience();
            GameInstall g = Game(), other = Game(); var clean = Files(g); var otherWas = Files(other);
            await (await Open(g)).PrimaryAsync();
            foreach (var what in new[] { "обновить", "тумблер", "удалить" })
            {
                var vm = await Open(g, 2);
                if (!vm.VoiceOn) { vm.VoiceOn = true; await Idle(vm); }           // прошлый круг снял озвучку
                Assert.True(vm.MayClose() && vm.PathEnabled && !vm.NoteVisible);
                Task run = Task.CompletedTask;
                using (Hold(g, Core.Installer.VoicePak))
                {
                    if (what == "обновить") run = vm.PrimaryAsync();
                    else if (what == "тумблер") vm.VoiceOn = false;
                    else { await vm.UninstallAsync(); run = vm.UninstallAsync(); }
                    Assert.True(vm.IsInstalling && !vm.PathEnabled && !vm.BrowseEnabled && !vm.TogglesEnabled && !vm.PrimaryEnabled);
                    Assert.False(vm.UninstallEnabled || vm.UpdateActionEnabled);
                    await Until(() => vm.ProgressStatus.StartsWith("Жду"), "файл занят, окно ждёт");
                    vm.AboutOpen = true;
                    Assert.False(vm.MayClose());
                    Assert.True(vm.NoteVisible && !vm.NoteClosable && !vm.ComponentsVisible && !vm.AboutOpen);
                    Assert.StartsWith("Дождитесь конца записи", vm.Note);
                    vm.GamePath = other.Root;                                     // выбор папки мог открыться раньше
                    Assert.Equal(g.Root, vm.GamePath);
                    bool text = vm.TextOn; vm.TextOn = !text;                     // второй тумблер
                    Assert.Equal(text, vm.TextOn);
                }
                await run; await Idle(vm);
                if (what == "удалить")
                {
                    Assert.True(vm.AboutOpen && vm.IsInstall && vm.UninstallEnabled && vm.MayClose());
                    Assert.StartsWith("Перевод удалён", vm.UninstallStatus);
                    Assert.Equal(clean, Files(g));
                    break;
                }
                Assert.True(vm.MayClose() && vm.PathEnabled && !vm.NoteVisible && vm.IsReady);
            }
            Assert.Equal(otherWas, Files(other));
        }

        /// <summary>Запись встала насовсем: первое нажатие предупреждает, второе закрывает. Выключение Windows — не нажатие.</summary>
        [Fact]
        public async Task StuckForMinutes_SecondPressCloses()
        {
            using var patience = new Patience();
            var g = Game();
            await (await Open(g)).PrimaryAsync();
            var vm = await Open(g, 2);
            Assert.InRange(vm.StuckAfter.TotalMilliseconds, SelfUpdate.StartMs + 30000, 5 * 60000);
            Task run;
            using (Hold(g, Core.Installer.VoicePak))
            {
                run = vm.PrimaryAsync();
                await Until(() => vm.ProgressStatus.StartsWith("Жду"), "файл занят, окно ждёт");
                Assert.False(vm.MayClose()); Assert.False(vm.MayClose());         // стоит недавно: сколько ни жми
                Assert.StartsWith("Дождитесь конца записи", vm.Note);
                vm.StuckAfter = TimeSpan.Zero;
                Assert.False(vm.MayClose(byWindows: true));
                Assert.False(vm.MayClose());
                Assert.Contains("нажмите ещё раз", vm.Note);
                Assert.False(vm.MayClose(byWindows: true));                       // и согласие оно сбрасывает
                Assert.False(vm.MayClose());
                Assert.True(vm.MayClose());
                vm.StuckAfter = TimeSpan.FromMinutes(3);
            }
            await run;
            Assert.True(vm.MayClose() && !vm.NoteVisible && vm.BusyText == null && vm.IsReady);
        }

        /// <summary>После Late вести от полосы приходят с опозданием, всё остальное сразу.</summary>
        private sealed class LateBar : SynchronizationContext
        {
            public volatile bool Late;
            public override void Post(SendOrPostCallback d, object? state)
            {
                if (Late && d.Target is Progress<InstallProgress>) Task.Delay(1000).ContinueWith(_ => d(state));
                else d(state);
            }
        }

        /// <summary>«Готово» обогнало полосу: предупреждение о зависшей записи всё равно снято (так падала сборка Zero на GitHub 28.12.2026).</summary>
        [Fact]
        public async Task DoneBeforeTheBar_WarningIsGone()
        {
            using var patience = new Patience();
            var g = Game();
            await (await Open(g)).PrimaryAsync();
            var vm = await Open(g, 2);
            var bar = new LateBar();
            Task run;
            using (Hold(g, Core.Installer.VoicePak))
            {
                var own = SynchronizationContext.Current;
                SynchronizationContext.SetSynchronizationContext(bar);
                try { run = vm.PrimaryAsync(); } finally { SynchronizationContext.SetSynchronizationContext(own); }
                await Until(() => vm.ProgressStatus.StartsWith("Жду"), "файл занят, окно ждёт");
                vm.StuckAfter = TimeSpan.Zero;
                Assert.False(vm.MayClose());
                Assert.Contains("нажмите ещё раз", vm.Note);
                vm.StuckAfter = TimeSpan.FromMinutes(3);
                bar.Late = true;
            }
            await Until(() => vm.ProgressStatus == "Готово" || vm.BusyText == null, "запись закончилась");
            Assert.DoesNotContain("ещё раз", vm.Note);
            await run;
        }

        /// <summary>Порядок: ключ --game, запомненная папка, автопоиск. Запоминается только выбор человека.</summary>
        [Fact]
        public async Task GameFolder_RememberedOnlyWhenChosenByHand()
        {
            var file = Path.Combine(AppData.Root, GameMemory.FileName);
            GameInstall auto = Game(), hand = Game(), key = Game();
            var bundle = BundleFile();
            async Task<MainViewModel> Start(string? game = null) { var vm = new MainViewModel("нет.exe", bundle, null, false, game); await Idle(vm); return vm; }
            string Log() => File.ReadAllText(InstallLog.Path);
            File.Delete(file);
            GameMemory.AutoDetect = _ => auto;
            try
            {
                Assert.Equal(auto.Root, (await Start()).GamePath);
                Assert.Equal(key.Root, (await Start(key.Root)).GamePath);
                Assert.Contains("папка игры (автопоиск): " + auto.Root, Log());
                Assert.Contains("папка игры (ключ --game): " + key.Root, Log());
                Assert.False(File.Exists(file));                                  // сам нашёл — не запомнил

                var vm = await Start();
                vm.GamePath = Path.Combine(Path.GetDirectoryName(hand.Root)!, "нет такой");
                Assert.True(vm.IsError && !File.Exists(file));
                vm.SetPathFromPicker(hand.PaksDir);                               // любая папка внутри игры
                Assert.True(vm.IsInstall);
                Assert.Equal(hand.Root, File.ReadAllText(file));

                vm = await Start();
                Assert.Equal(hand.Root, vm.GamePath);
                Assert.Contains("папка игры (запомненная): " + hand.Root, Log());
                Assert.Equal(key.Root, (await Start(key.Root)).GamePath);
                Assert.Equal(hand.Root, File.ReadAllText(file));

                File.Move(hand.ShippingExe, hand.ShippingExe + ".нет");           // игру унесли: ищем сами, но помним
                Assert.Equal(auto.Root, (await Start()).GamePath);
                File.Move(hand.ShippingExe + ".нет", hand.ShippingExe);
                Assert.Equal(hand.Root, (await Start()).GamePath);
                File.WriteAllText(file, "\0?*мусор");
                Assert.Equal(auto.Root, (await Start()).GamePath);
            }
            finally { GameMemory.AutoDetect = _ => null; File.Delete(file); }
        }

        /// <summary>Диск спит: окно уже открыто и говорит, чем занято. Папка, указанная за это время, главнее найденной.</summary>
        [Fact]
        public async Task SlowSearch_WindowIsAlive()
        {
            GameInstall auto = Game(), hand = Game();
            var awake = new ManualResetEventSlim();
            int searching = 0;
            GameMemory.AutoDetect = _ => { Interlocked.Increment(ref searching); awake.Wait(); return auto; };
            var was = MainViewModel.SearchWaitMs; MainViewModel.SearchWaitMs = 50;
            try
            {
                var vm = new MainViewModel("нет.exe", BundleFile(), null, false);
                var other = new MainViewModel("нет.exe", BundleFile(), null, false);
                await Until(() => Volatile.Read(ref searching) == 2, "оба окна ищут");       // дальше запомненную папку уже не читают
                Assert.True(vm.IsSearching && vm.IsBusy && vm.MayClose() && vm.PathEnabled && vm.BrowseEnabled);
                vm.GamePath = "недописанный путь";                                // поиску не мешает
                Assert.False(vm.PrimaryEnabled || vm.TogglesEnabled || vm.UpdateActionEnabled || vm.UninstallEnabled || vm.ComponentsVisible);
                other.GamePath = hand.Root;
                Assert.True(other.IsInstall);
                awake.Set();
                await Idle(vm);
                Assert.Equal((true, auto.Root), (vm.IsInstall, vm.GamePath));
                await other.Work;
                Assert.Equal(hand.Root, other.GamePath);
            }
            finally
            {
                awake.Set(); MainViewModel.SearchWaitMs = was;
                GameMemory.AutoDetect = _ => null; File.Delete(Path.Combine(AppData.Root, GameMemory.FileName));
            }
        }

        [Fact]
        public async Task Play_StartsGame_ErrorIsVisible()
        {
            var g = Game();
            var vm = await Open(g);
            await vm.PrimaryAsync();
            var was = GameLauncher.Run; string? started = null;
            try
            {
                GameLauncher.Run = what => started = what.FileName;
                await vm.PrimaryAsync();
                Assert.Equal(g.ShippingExe, started);
                Assert.False(vm.NoteVisible);
                GameLauncher.Run = _ => throw new IOException("нет файла");
                await vm.PrimaryAsync();
                Assert.Contains("Не удалось запустить игру: нет файла", vm.Note);
            }
            finally { GameLauncher.Run = was; }
        }

        /// <summary>Не вышло — причина видна и при свёрнутых компонентах, выбор игрока не сбивается, окно закрывается.</summary>
        [Fact]
        public async Task Error_IsVisible_ChoiceStays()
        {
            var g = Game();
            var vm = await Open(g);
            vm.VoiceOn = false;
            Core.Installer.DefaultDiskFree = _ => 1L << 20;
            try { await vm.PrimaryAsync(); } finally { Core.Installer.DefaultDiskFree = Disks.Free; }
            Assert.StartsWith("Мало места на диске", vm.Note);
            Assert.True(vm.IsInstall && vm.NoteVisible && vm.NoteClosable && !vm.VoiceOn && vm.TextOn && vm.MayClose());
            vm.DismissNote();
            Assert.True(vm.ComponentsVisible);
            await vm.PrimaryAsync();
            Assert.True(vm.IsReady && !vm.VoiceOn);
            using (Hold(g, Core.Installer.SubsPak)) { vm.TextOn = false; await Idle(vm); }
            Assert.Contains("занят", vm.Note);
            Assert.True(vm.TextOn && vm.IsReady && vm.MayClose());                 // не сняли — тумблер вернулся
        }

        [Fact]
        public async Task CancelAndStall_LauncherWorksAgain()
        {
            using var d = new UpdateTests.Desk(Noise(4, 3000000));
            d.Web.StopAt = 1000000; d.Web.Hang = true;
            var vm = new MainViewModel(d.Exe, BundleFile(), d.Web.Url + "latest.json", false, Game().Root);
            await Idle(vm);
            await vm.CheckUpdatesAsync(silent: false);
            Assert.True(vm.UpdateDot && vm.AboutOpen && !vm.CancelVisible);

            var run = vm.UpdateActionAsync();
            // не по полосе: на медленной машине всё присланное читается одним махом, и полоса не успевает сдвинуться
            await Until(() => UpdateTests.Staged.Length > 0, "загрузка пошла");
            Assert.True(vm.CancelVisible && vm.IsInstalling && !vm.AboutOpen);
            Assert.True(vm.MayClose());                                           // закачку бросить можно
            vm.CancelDownload();
            Assert.Same(run, await Task.WhenAny(run, Task.Delay(30000)));
            Assert.Equal("Загрузка отменена.", vm.UpdateStatus);
            Assert.True(vm.IsInstall && vm.UpdateActionEnabled && vm.AboutOpen && !vm.CancelVisible);

            vm.StallMs = 700;
            await vm.UpdateActionAsync();
            Assert.Contains("загрузка прервалась", vm.UpdateStatus);
            Assert.True(vm.IsInstall && vm.UpdateActionEnabled && vm.MayClose());
            Assert.Empty(UpdateTests.Staged);
            Assert.Equal("прежний", File.ReadAllText(d.Exe));
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateWindowEx(int ex, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr p);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool ShutdownBlockReasonQuery(IntPtr h, StringBuilder? text, ref int size);

        [Fact]
        public void Shutdown_WindowsKnowsTheReason()
        {
            var h = CreateWindowEx(0, "STATIC", "тест", 0, 0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);   // невидимое
            try
            {
                string? Reason() { int n = 256; var s = new StringBuilder(n); return ShutdownBlockReasonQuery(h, s, ref n) ? s.ToString() : null; }
                Assert.Null(Reason());
                ShutdownBlock.Set(h, "Идёт запись");
                Assert.Equal("Идёт запись", Reason());
                ShutdownBlock.Set(h, null);
                Assert.Null(Reason());
            }
            finally { DestroyWindow(h); }
        }
    }
}
