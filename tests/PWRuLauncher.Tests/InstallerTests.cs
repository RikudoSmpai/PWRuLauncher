using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using PWRuLauncher.Core;
using Xunit;
using static PWRuLauncher.Tests.Fake;

namespace PWRuLauncher.Tests
{
    public class InstallerTests
    {
        private static string Movie(GameInstall g) => Path.Combine(g.MoviesDir, Intro);
        private static string Voice(GameInstall g) => Path.Combine(g.ModsDir, Core.Installer.VoicePak);
        private static string Win64(GameInstall g, string name) => Path.Combine(g.Win64Dir, name);

        /// <summary>Игра, в которую поставлено выбранное из бандла n.</summary>
        private static SortedDictionary<string, string> Expected(int n, bool voice, bool text)
        {
            var g = Game();
            using var b = Bundle(n);
            Installer(b, g).Install(voice, text);
            return Files(g);
        }

        [Theory]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(true, true)]
        public void InstallAndRemove_GameIsAsBefore(bool voice, bool text)
        {
            var g = Game(); var clean = Files(g);
            using var b = Bundle();
            var i = Installer(b, g);
            i.Install(voice, text);
            var st = i.Inspect();
            Assert.Equal((voice, text, true, false, false), (st.VoiceInstalled, st.TextInstalled, st.IntroInstalled, st.AnyOutdated, st.Interrupted));
            Assert.Equal(voice, File.Exists(Voice(g)));
            Assert.Equal(text, File.Exists(Win64(g, "dwmapi.dll")) && File.Exists(Win64(g, @"Mods\PWTextRU\scripts\main1.lua")));
            Assert.Equal("7001\n" + Intro + "\n", File.ReadAllText(Path.Combine(g.MoviesDir, Core.Installer.MoviesMarker)));   // этот вид читает 1.0.8
            if (text) Assert.Equal("7001", File.ReadAllText(Win64(g, @"Mods\PWRU_bundle.info")));
            Assert.Equal(Sha(Noise(17, 351)), Files(g)[@"ProjectWingman\Content\Movies\" + Intro]);
            Assert.Empty(Scraps(g));
            i.Remove(voice, text);
            Assert.Equal(clean, Files(g));
        }

        [Fact]
        public void ComponentsOneByOne_IntroLeavesWithTheLast()
        {
            var g = Game(); var clean = Files(g);
            using var b = Bundle();
            var i = Installer(b, g);
            i.Install(false, true); i.Install(true, false);
            Assert.Equal(Expected(1, true, true), Files(g));
            i.Remove(true, false);
            Assert.Equal(Expected(1, false, true), Files(g));
            Assert.True(i.Inspect().IntroInstalled);
            i.Remove(false, true);
            Assert.Equal(clean, Files(g));
        }

        [Theory]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(true, true)]
        public void UpdateFromPreviousBundle(bool voice, bool text)
        {
            var g = Game(); var clean = Files(g);
            using Payload b1 = Bundle(1), b2 = Bundle(2);
            Installer(b1, g).Install(voice, text);
            File.WriteAllText(Win64(g, "UE4SS.log"), "лог игры");
            var i = Installer(b2, g);
            var st = i.Inspect();
            Assert.Equal((voice, text, false), (st.VoiceOutdated, st.TextOutdated, st.Interrupted));
            i.Install(voice, text);
            if (text) Assert.Equal("лог игры", File.ReadAllText(Win64(g, "UE4SS.prev.log")));
            File.Delete(Win64(g, "UE4SS.log")); File.Delete(Win64(g, "UE4SS.prev.log"));
            Assert.Equal(Expected(2, voice, text), Files(g));                     // от прежнего слоя ничего не осталось
            i.RemoveAll();
            Assert.Equal(clean, Files(g));
        }

        /// <summary>Прежнее состояние → что делаем. Все пути записи.</summary>
        public static IEnumerable<object[]> Writes() => new[] { "ставим всё", "ставим озвучку", "ставим текст", "обновляем", "снимаем всё", "снимаем текст", "удалить всё" }.Select(x => new object[] { x });

        private static (GameInstall game, SortedDictionary<string, string> clean, Action<Installer> act) Scene(string what)
        {
            var g = Game(); var clean = Files(g);
            using var b1 = Bundle(1);
            if (what == "обновляем" || what.StartsWith("снимаем") || what == "удалить всё") Installer(b1, g).Install(true, true);
            return (g, clean, what switch
            {
                "ставим всё" or "обновляем" => i => i.Install(true, true),
                "ставим озвучку" => i => i.Install(true, false),
                "ставим текст" => i => i.Install(false, true),
                "снимаем всё" => i => i.Remove(true, true),
                "снимаем текст" => i => i.Remove(false, true),
                _ => i => i.RemoveAll(),
            });
        }

        private static int Steps(string what, Payload b)
        {
            var s = Scene(what);
            int n = 0;
            var i = Installer(b, s.game); i.Step = _ => n++;
            s.act(i);
            Assert.InRange(n, 3, 100);
            return n;
        }

        /// <summary>Ошибка на любом шаге: игра байт в байт как до нажатия.</summary>
        [Theory, MemberData(nameof(Writes))]
        public void FailureAtAnyStep_NothingChanged(string what)
        {
            using var b = Bundle(2);
            int all = Steps(what, b);
            for (int bad = 1; bad <= all; bad++)
            {
                var s = Scene(what); var before = Files(s.game);
                int n = 0; string at = "";
                var i = Installer(b, s.game); i.Step = x => { if (++n == bad) { at = x; throw new IOException("сбой"); } };
                Assert.Contains("сбой", Assert.ThrowsAny<IOException>(() => s.act(i)).Message);
                // озвучка подменяется одним переименованием и назад не отматывается: она уже целая и новая
                if ((what == "обновляем" || what == "ставим всё") && at.EndsWith(Core.Installer.BundleMarker))
                    before[Files(s.game).Keys.Single(k => k.EndsWith(Core.Installer.VoicePak))] = Sha(Noise(20, 40002));
                Assert.Equal(before, Files(s.game));
                Assert.Empty(Scraps(s.game));
            }
        }

        /// <summary>Питание отключили на любом шаге: слой UE4SS целый или его нет, следующий запуск убирает мусор, оригинал интро
        /// возвращается, а повторная установка доводит дело до конца.</summary>
        [Theory, MemberData(nameof(Writes))]
        public void PowerCutAtAnyStep_NextLaunchCopes(string what)
        {
            using Payload b1 = Bundle(1), b2 = Bundle(2);
            var s = Scene(what); var before = Files(s.game);
            var cuts = new List<(string at, GameInstall game)>();
            var run = Installer(b2, s.game); run.Step = x => cuts.Add((x, Copy(s.game)));
            s.act(run);
            var after = Files(s.game);
            cuts.Add(("конец", Copy(s.game)));
            var full = Expected(2, true, true);
            string[] Layer(SortedDictionary<string, string> files) => files.Where(f => f.Key.Contains(@"\Win64\") && !f.Key.EndsWith("Shipping.exe") && !f.Key.Contains("PWRU_"))
                                                                           .Select(f => f.Key + f.Value).ToArray();
            string[] old = Layer(Expected(1, false, true)), fresh = Layer(full);
            foreach (var (at, g) in cuts)
            {
                // игра в этот миг, ещё без лаунчера: UE4SS грузится только целым набором
                if (File.Exists(Win64(g, "dwmapi.dll"))) { var l = Layer(Files(g)); Assert.True(l.SequenceEqual(old) || l.SequenceEqual(fresh), at); }
                var i = Installer(b2, g);
                i.CleanupAtStart();
                Assert.Empty(Scraps(g));
                Assert.True(File.Exists(Movie(g)), at);
                var st = i.Inspect(); var now = Files(g);
                bool same = now.SequenceEqual(before) || now.SequenceEqual(after);
                bool nothing = !st.VoicePresent && !st.TextPresent;
                bool voiceOnly = st.VoicePresent && !st.TextPresent && st.IntroInstalled && what.StartsWith("снимаем");
                Assert.True(same || nothing || st.AnyOutdated || voiceOnly, at + ": не видно, что запись оборвалась");
                var again = Copy(g);
                Installer(b2, again).Install(true, true);
                Assert.Equal(full, Files(again));
                Core.Installer.ForRemoval(g).RemoveAll();                         // и без бандла
                Assert.Equal(s.clean, Files(g));
            }
        }

        /// <summary>То же без уборки при запуске: снятие само возвращает оригинал интро.</summary>
        [Fact]
        public void IntroCutBeforeMarker_RemovalReturnsOriginal()
        {
            using var b = Bundle();
            foreach (var ours in new[] { false, true })
                foreach (var act in new Action<Installer>[] { i => i.RemoveAll(), i => i.Remove(true, true) })
                {
                    var g = Game(); var clean = Files(g);
                    Installer(b, g).Install(true, false);
                    File.Delete(Path.Combine(g.MoviesDir, Core.Installer.MoviesMarker));          // 1.0.8 пишет маркер последним
                    if (!ours) File.Move(Movie(g), Movie(g) + ".part");
                    Assert.True(Installer(b, g).Inspect().Interrupted);
                    act(Installer(b, g));
                    Assert.Equal(clean, Files(g));
                }
        }

        /// <summary>Игрок сам вернул .pwru-orig на место, как советует README, а маркер остался: родной ролик удалять нельзя.</summary>
        [Fact]
        public void OriginalReturnedByHand_IsNotDeleted()
        {
            using Payload b1 = Bundle(1), b2 = Bundle(2);
            foreach (var act in new Action<GameInstall>[]
                     {
                         g => Installer(b1, g).RemoveAll(), g => Installer(b2, g).RemoveAll(), g => Core.Installer.ForRemoval(g).RemoveAll(),
                         g => { Installer(b2, g).Install(true, true); Installer(b2, g).Remove(true, true); },
                     })
            {
                var g = Game(); var clean = Files(g);
                Installer(b1, g).Install(true, true);
                File.Delete(Movie(g)); File.Move(Movie(g) + ".pwru-orig", Movie(g));
                act(g);
                Assert.Equal(clean, Files(g));
            }
        }

        /// <summary>Ролика в игре не было: снятие убирает наш и ничего не оставляет.</summary>
        [Fact]
        public void NoOriginalAtAll_OursIsRemoved()
        {
            var g = Game();
            File.Delete(Movie(g));
            var clean = Files(g);
            using var b = Bundle();
            Installer(b, g).Install(true, true);
            Installer(b, g).RemoveAll();
            Assert.Equal(clean, Files(g));
        }

        /// <summary>1.0.8 сначала сносила прежний слой, потом распаковывала новый: обрыв оставлял половину модов.</summary>
        [Fact]
        public void HalfLayerFrom108_IsUpdateAndGetsFixed()
        {
            var g = Game();
            using var b = Bundle();
            var i = Installer(b, g);
            i.Install(true, true);
            File.Delete(Win64(g, @"Mods\PWRU_bundle.info")); File.Delete(Win64(g, @"Mods\PWTextRU\scripts\main1.lua"));
            File.WriteAllText(Win64(g, "UE4SS.dll.part"), "обрывок"); File.WriteAllText(Voice(g) + ".part", "обрывок");
            var st = i.Inspect();
            Assert.True(st.TextOutdated && st.Interrupted && st.VoiceInstalled);
            i.CleanupAtStart();
            Assert.Empty(Scraps(g));
            i.Install(false, true);
            Assert.Equal(Expected(1, true, true), Files(g));
        }

        [Fact]
        public void NoRoom_RefusedBeforeAnyChange()
        {
            var g = Game();
            using Payload b1 = Bundle(1), b2 = Bundle(2);
            var disk = Path.GetPathRoot(g.Root).TrimEnd('\\');
            foreach (var installed in new[] { false, true })
            {
                if (installed) Installer(b1, g).Install(true, true);
                var before = Files(g);
                var i = Installer(b2, g); i.DiskFree = _ => 10L << 20;
                i.Step = _ => Assert.Fail("место проверяется до первого изменения");
                var ex = Assert.Throws<IOException>(() => i.Install(true, true));
                Assert.Contains($"на диске {disk} нужно 33 МБ, свободно 10 МБ, не хватает 23 МБ", ex.Message);
                Assert.Contains(installed ? "остался на месте" : "ничего не изменено", ex.Message);
                Assert.Equal(before, Files(g));
                i.DiskFree = _ => -1; i.Step = null;                              // сетевая папка: узнать нельзя, не мешаем
                i.Install(false, true);
                i.RemoveAll();
            }
        }

        [Fact]
        public async Task BusyFile_WaitsShortly_ThenRefusesAndTouchesNothing()
        {
            Assert.InRange(BusyFile.DefaultWaitMs, 10000, 15000);
            var g = Game();
            using Payload b1 = Bundle(1), b2 = Bundle(2);
            Installer(b1, g).Install(true, true);
            var before = Files(g);
            foreach (var name in new[] { Voice(g), Win64(g, "UE4SS.dll"), Movie(g) })
            {
                var i = Installer(b2, g);
                using (new FileStream(name, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    Assert.Contains(Path.GetFileName(name) + " занят", Assert.Throws<IOException>(() => i.Install(true, true)).Message);
                    Assert.Contains("занят", Assert.Throws<IOException>(() => i.RemoveAll()).Message);
                }
                Assert.Equal(before, Files(g));
            }
            // отпустили — установка дождалась и закончила
            BusyFile.WaitMs = 60000;
            try
            {
                var held = new FileStream(Voice(g), FileMode.Open, FileAccess.Read, FileShare.Read);
                var said = new List<string>();
                var p = new SyncProgress<InstallProgress>(x => { said.Add(x.Status); if (x.Status.StartsWith("Жду")) held.Dispose(); });
                await Installer(b2, g).InstallAsync(true, true, p, CancellationToken.None);
                Assert.Contains("Жду: занят " + Core.Installer.VoicePak, said);
                Assert.Equal(Expected(2, true, true), Files(g));
            }
            finally { BusyFile.WaitMs = TestData.BusyMs; }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr LoadLibrary(string path);
        [DllImport("kernel32.dll")] private static extern bool FreeLibrary(IntPtr h);

        /// <summary>Загруженную библиотеку Windows даёт переименовать. Игра под чужим именем процесса всё равно работает — отказ.</summary>
        [Fact]
        public void LoadedDll_IsBusy()
        {
            var g = Game();
            using var b = Bundle();
            var i = Installer(b, g);
            i.Install(false, true);
            File.Copy(Path.Combine(Environment.SystemDirectory, "version.dll"), Win64(g, "UE4SS.dll"), true);
            var before = Files(g);
            var lib = LoadLibrary(Win64(g, "UE4SS.dll"));
            Assert.NotEqual(IntPtr.Zero, lib);
            try { Assert.Contains("занят", Assert.Throws<IOException>(() => i.Remove(true, true)).Message); }
            finally { FreeLibrary(lib); }
            Assert.Equal(before, Files(g));
        }

        /// <summary>Папку Mods держит открытой другая программа: файлы свободны, а переименовать папку нельзя.</summary>
        [Fact]
        public void ModsFolderHeld_EverythingComesBack()
        {
            var g = Game();
            using Payload b1 = Bundle(1), b2 = Bundle(2);
            Installer(b1, g).Install(true, true);
            var before = Files(g);
            using (new FileStream(Win64(g, @"Mods\mods.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.Contains("Mods", Assert.Throws<IOException>(() => Installer(b2, g).Install(true, true)).Message);
            Assert.Equal(before, Files(g));
            Assert.Empty(Scraps(g));
        }

        [Fact]
        public void GameRunning_NothingTouched()
        {
            var g = Game(); var clean = Files(g);
            using var b = Bundle();
            var i = Installer(b, g);
            var was = Core.Installer.GameRunning;
            try
            {
                Core.Installer.GameRunning = () => true;
                foreach (var act in new Action[] { () => i.Install(true, true), () => i.Remove(true, true), () => i.RemoveAll() })
                    Assert.Contains("Игра запущена", Assert.Throws<IOException>(act).Message);
                // запустили, пока шла распаковка
                int asked = 0;
                Core.Installer.GameRunning = () => ++asked > 1;
                Assert.Contains("Игра запущена", Assert.Throws<IOException>(() => i.Install(true, true)).Message);
            }
            finally { Core.Installer.GameRunning = was; }
            Assert.Equal(clean, Files(g));
        }

        /// <summary>Первое окно посреди записи, второе жмёт свои кнопки: понятный отказ, и уборка второго окна первому не мешает.</summary>
        [Fact]
        public void TwoLaunchers_SecondIsRefused()
        {
            var g = Game();
            using Payload b1 = Bundle(1), b2 = Bundle(2);
            Installer(b1, g).Install(true, true);
            var one = Installer(b2, g);
            int asked = 0;
            one.Step = _ =>
            {
                if (++asked % 5 != 1) return;
                var before = Files(g);
                var two = Installer(b1, g);
                foreach (var act in new Action[] { () => two.Install(true, true), () => two.Remove(true, false), () => two.RemoveAll() })
                {
                    // отдельный поток: свой замок внутри своего же потока открыт
                    Exception? refused = null;
                    var press = new Thread(() => refused = Record.Exception(act));
                    press.Start(); press.Join();
                    Assert.Equal(GameLock.BusyText, refused?.Message);
                }
                string? play = null;
                var t = new Thread(() => { two.CleanupAtStart(); try { GameLauncher.Launch(g); } catch (Exception ex) { play = ex.Message; } });
                t.Start(); t.Join();
                Assert.Equal(GameLock.BusyText, play);                            // «Играть» посреди чужой записи тоже нельзя
                Assert.Equal(before, Files(g));
            };
            one.Install(true, true);
            Assert.True(asked > 5);
            Assert.Equal(Expected(2, true, true), Files(g));
            Installer(b1, g).Install(true, true);                                 // первое закончило — путь свободен
        }

        /// <summary>Пишет окно от администратора: обычному окну его замок даже открыть нельзя.</summary>
        [Fact]
        public void LockOfAdminWindow_SameClearText()
        {
            var g = Game(); var clean = Files(g);
            using var b = Bundle();
            var rights = new System.Security.AccessControl.MutexSecurity();
            rights.SetSecurityDescriptorSddlForm("D:P(A;;GA;;;SY)");              // только система
            using var admin = new Mutex(false, GameLock.Name(g.Root), out _, rights);
            Assert.Throws<UnauthorizedAccessException>(() => new Mutex(false, GameLock.Name(g.Root)));
            foreach (var act in new Action[] { () => Installer(b, g).Install(true, true), () => Installer(b, g).RemoveAll() })
                Assert.Equal(GameLock.BusyText, Assert.Throws<IOException>(act).Message);
            Assert.Equal(clean, Files(g));
        }

        [Fact]
        public void AntivirusTakesFile_RefusedBeforeSwap()
        {
            var g = Game();
            using Payload b1 = Bundle(1), b2 = Bundle(2);
            Installer(b1, g).Install(true, true);
            var before = Files(g);
            var i = Installer(b2, g);
            i.Step = x => { var p = Win64(g, @"PWRU_new\bin\dwmapi.dll"); if (x.Contains("UE4SS.dll")) File.Delete(p); };
            Assert.Contains("антивирус", Assert.Throws<IOException>(() => i.Install(true, true)).Message);
            Assert.Equal(before, Files(g));
        }

        [Fact]
        public void ReadOnlyFiles_AreReplacedAndRemoved()
        {
            var g = Game(); var clean = Files(g);
            using Payload b1 = Bundle(1), b2 = Bundle(2);
            Installer(b1, g).Install(true, true);
            foreach (var f in new[] { Voice(g), Win64(g, "dwmapi.dll"), Win64(g, @"Mods\mods.txt"), Movie(g) }) File.SetAttributes(f, FileAttributes.ReadOnly);
            Installer(b2, g).Install(true, true);
            Assert.Equal(Expected(2, true, true), Files(g));
            File.SetAttributes(Win64(g, "UE4SS.dll"), FileAttributes.ReadOnly);
            Installer(b2, g).RemoveAll();
            Assert.Equal(clean, Files(g));
        }

        /// <summary>Так было и в 1.0.8: папка Win64\Mods заменяется и снимается целиком, вместе с чужими модами. В ~mods чужое не трогаем.</summary>
        [Fact]
        public void ForeignMods_SameAsBefore()
        {
            var g = Game();
            using var b = Bundle();
            var i = Installer(b, g);
            string lua = Win64(g, @"Mods\ЧужойМод\main.lua"), pak = Path.Combine(g.ModsDir, "чужой.pak");
            foreach (var p in new[] { lua, pak }) { Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, "мод"); }
            i.Install(true, true);
            Assert.False(File.Exists(lua));
            Directory.CreateDirectory(Path.GetDirectoryName(lua)!); File.WriteAllText(lua, "мод");
            i.Remove(true, false);
            Assert.True(File.Exists(lua));
            i.RemoveAll();
            Assert.False(File.Exists(lua));
            Assert.True(File.Exists(pak));
        }
    }
}
