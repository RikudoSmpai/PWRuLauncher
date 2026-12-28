using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PWRuLauncher.Core;
using Xunit;

namespace PWRuLauncher.Tests
{
    /// <summary>Обновление лаунчера: сервер замолчал или оборвал связь, отмена, мало места, новый exe не запускается.
    /// Сервер свой, на этом же компьютере; вместо лаунчера — маленькие exe.</summary>
    public class UpdateTests
    {
        /// <summary>Отдаёт файлы. stopAt — после стольких байт файла замолчать (hang) или оборвать связь.</summary>
        internal sealed class Server : IDisposable
        {
            private readonly TcpListener _l = new TcpListener(IPAddress.Loopback, 0);
            private readonly List<TcpClient> _open = new List<TcpClient>();
            public readonly Dictionary<string, byte[]> Files = new Dictionary<string, byte[]>();
            public int StopAt = int.MaxValue;
            public bool Hang;
            public string Url => "http://127.0.0.1:" + ((IPEndPoint)_l.LocalEndpoint).Port + "/";

            public Server() { _l.Start(); Task.Run(Accept); }

            private async Task Accept()
            {
                while (true)
                {
                    TcpClient c;
                    try { c = await _l.AcceptTcpClientAsync(); } catch { return; }
                    _ = Task.Run(() => Serve(c));
                }
            }

            private void Serve(TcpClient c)
            {
                try
                {
                    var s = c.GetStream();
                    var r = new StreamReader(s);
                    var name = (r.ReadLine() ?? "").Split(' ')[1].Trim('/');
                    while (!string.IsNullOrEmpty(r.ReadLine())) { }
                    var data = Files[name];
                    var head = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {data.Length}\r\nConnection: close\r\n\r\n");
                    s.Write(head, 0, head.Length);
                    int n = name.EndsWith(".exe") ? Math.Min(StopAt, data.Length) : data.Length;
                    for (int at = 0; at < n; at += 250000) { if (at > 0 && n < data.Length) Thread.Sleep(50); s.Write(data, at, Math.Min(250000, n - at)); }
                    s.Flush();
                    if (n < data.Length && Hang) { lock (_open) _open.Add(c); return; }
                    c.Close();
                }
                catch { c.Close(); }
            }

            public void Dispose() { _l.Stop(); lock (_open) foreach (var c in _open) c.Close(); }
        }

        internal sealed class Desk : IDisposable
        {
            public readonly Server Web = new Server();
            public readonly string Exe = Path.Combine(TestDir.New(), "PWRuLauncher.exe");
            public Desk(byte[] next)
            {
                File.WriteAllText(Exe, "прежний");
                Web.Files["PWRuLauncher.exe"] = next;
                Web.Files["sha"] = Encoding.ASCII.GetBytes(Fake.Sha(next) + "  PWRuLauncher.exe");
                Web.Files["latest.json"] = Encoding.UTF8.GetBytes("{\"tag_name\":\"v9.0.0\",\"assets\":[" +
                    $"{{\"name\":\"PWRuLauncher.exe\",\"browser_download_url\":\"{Web.Url}PWRuLauncher.exe\",\"size\":{next.Length}}}," +
                    $"{{\"name\":\"PWRuLauncher.exe.sha256\",\"browser_download_url\":\"{Web.Url}sha\",\"size\":80}}]}}");
            }
            public Task<ReleaseInfo> Latest() => Updates.FetchLatestAsync(Web.Url + "latest.json", CancellationToken.None);
            public void Dispose() { Web.Dispose(); SelfUpdate.DiskFree = Disks.Free; }
        }

        private static readonly IProgress<InstallProgress> None = new Progress<InstallProgress>(_ => { });
        internal static string[] Staged => Directory.Exists(SelfUpdate.StagingDir) ? Directory.GetFiles(SelfUpdate.StagingDir) : new string[0];

        [Fact]
        public async Task Download_Whole_IsVerified_BadSumIsRefused()
        {
            using var d = new Desk(Fake.Noise(1, 3000000));
            var r = (await d.Latest())!;
            var flushed = new List<string>();
            void Note(string p) { lock (flushed) flushed.Add(p); }
            SafeFile.Flushed += Note;
            string staged;
            try { staged = await Updates.DownloadVerifiedAsync(r, d.Exe, None, CancellationToken.None); }
            finally { SafeFile.Flushed -= Note; }
            Assert.Contains(staged + ".part", flushed);                           // на диске раньше, чем получил своё имя
            Assert.Equal(d.Web.Files["PWRuLauncher.exe"], File.ReadAllBytes(staged));
            d.Web.Files["sha"] = Encoding.ASCII.GetBytes(new string('0', 64));
            Assert.Contains("sha256", (await Assert.ThrowsAsync<UpdateException>(() => Updates.DownloadVerifiedAsync(r, d.Exe, None, CancellationToken.None))).Message);
            Assert.Empty(Staged);
        }

        [Fact]
        public async Task ServerSilentOrGone_ErrorInsteadOfHanging()
        {
            using var d = new Desk(Fake.Noise(2, 3000000));
            var r = (await d.Latest())!;
            d.Web.StopAt = 1000000;
            foreach (var hang in new[] { true, false })
            {
                d.Web.Hang = hang;
                var load = Updates.DownloadVerifiedAsync(r, d.Exe, None, CancellationToken.None, stallMs: 700);
                Assert.Same(load, await Task.WhenAny(load, Task.Delay(30000)));
                Assert.Contains("загрузка прервалась", (await Assert.ThrowsAsync<UpdateException>(() => load)).Message);
                Assert.Empty(Staged);                                             // недокачанное не занимает место
            }
        }

        [Fact]
        public async Task NoRoom_RefusedBeforeDownload()
        {
            using var d = new Desk(Fake.Noise(3, 1000));
            var r = (await d.Latest())!;
            r.Exe!.Size = 200L << 20;
            string own = Path.GetPathRoot(d.Exe), other = own.StartsWith("Q", StringComparison.OrdinalIgnoreCase) ? @"R:\" : @"Q:\";
            SelfUpdate.DiskFree = disk => 100L << 20;
            var ex = await Assert.ThrowsAsync<UpdateException>(() => Updates.DownloadVerifiedAsync(r, d.Exe, None, CancellationToken.None));
            Assert.Contains("мало места на диске " + own.TrimEnd('\\'), ex.Message);
            var asked = new List<string>();
            SelfUpdate.DiskFree = disk => { asked.Add(disk); return 300L << 20; };
            SelfUpdate.EnsureRoom(r.Exe.Size, d.Exe);
            Assert.Single(asked);                                                 // диск один — спрашиваем раз
            Assert.Empty(Staged);
            Assert.False(File.Exists(d.Exe + SelfUpdate.NewSuffix));
            Assert.Equal("прежний", File.ReadAllText(d.Exe));
            // лаунчер на другом диске: место нужно на обоих
            var root = AppData.Root;
            try
            {
                AppData.Root = other + "данные"; asked.Clear();
                SelfUpdate.DiskFree = disk => { asked.Add(disk); return disk.StartsWith(other, StringComparison.OrdinalIgnoreCase) ? 300L << 20 : 100L << 20; };
                Assert.Contains("диске " + own.TrimEnd('\\'), Assert.Throws<UpdateException>(() => SelfUpdate.EnsureRoom(r.Exe.Size, d.Exe)).Message);
                Assert.Equal(2, asked.Count);
            }
            finally { AppData.Root = root; }
        }

        /// <summary>Проверка обновлений: сервер молчит совсем или замолчал посреди ответа — ошибка в срок, а не вечное ожидание.</summary>
        [Fact]
        public async Task Check_SilentServer_ErrorInTime()
        {
            Assert.Equal(20000, Updates.TextMs);
            using var d = new Desk(new byte[10]);
            foreach (var (stopAt, name) in new[] { (0, "latest.json.exe"), (30, "latest.json.exe") })
            {
                d.Web.Files[name] = d.Web.Files["latest.json"];
                d.Web.StopAt = stopAt; d.Web.Hang = true;
                var check = Updates.FetchLatestAsync(d.Web.Url + name, CancellationToken.None, limitMs: 700);
                Assert.Same(check, await Task.WhenAny(check, Task.Delay(30000)));
                Assert.Contains("не ответил", (await Assert.ThrowsAsync<UpdateException>(() => check)).Message);
            }
        }
    }

    /// <summary>Подмена exe.</summary>
    public class SwapTests
    {
        /// <summary>Маленький exe вместо лаунчера: body — что он делает, a — его ключи.</summary>
        private static byte[] Program(string body)
        {
            using var c = CodeDomProvider.CreateProvider("CSharp");
            var o = new CompilerParameters { GenerateExecutable = true, OutputAssembly = Path.Combine(TestDir.New(), "x.exe"), CompilerOptions = "/target:winexe" };
            o.ReferencedAssemblies.Add("System.dll"); o.ReferencedAssemblies.Add("System.Core.dll");
            var r = c.CompileAssemblyFromSource(o, "using System; using System.Threading; class P { static int Main(string[] a) { " +
                "var e = a[Array.IndexOf(a, \"--started\") + 1]; " + body + " } }");
            Assert.Empty(r.Errors.Cast<CompilerError>().Select(x => x.ErrorText));
            return File.ReadAllBytes(o.OutputAssembly);
        }

        [Fact]
        public void NewExe_DoesNotStart_OldOneComesBack()
        {
            var exe = Path.Combine(TestDir.New(), "PWRuLauncher.exe");
            foreach (var next in new[] { Encoding.ASCII.GetBytes("не программа"), Program("return 3;"), Program("Thread.Sleep(60000); return 0;") })
            {
                File.WriteAllText(exe, "прежний");
                var staged = Path.Combine(TestDir.New(), "новый.exe"); File.WriteAllBytes(staged, next);
                Assert.Contains("Прежняя на месте", Assert.Throws<UpdateException>(() => SelfUpdate.SwapAndStart(exe, staged, "", waitMs: 1500)).Message);
                Assert.Equal("прежний", File.ReadAllText(exe));
                Assert.Equal(new[] { exe }, Directory.GetFiles(Path.GetDirectoryName(exe)!));
                Assert.False(File.Exists(staged));
            }
            // прежний был «только чтение» и возвращается таким же
            File.SetAttributes(exe, FileAttributes.ReadOnly);
            var bad = Path.Combine(TestDir.New(), "новый.exe"); File.WriteAllBytes(bad, Program("return 3;"));
            Assert.Throws<UpdateException>(() => SelfUpdate.SwapAndStart(exe, bad, "", waitMs: 1500));
            Assert.Equal("прежний", File.ReadAllText(exe));
            File.SetAttributes(exe, FileAttributes.Normal);
            // антивирус унёс новый файл
            File.Move(exe, exe + SelfUpdate.OldSuffix);
            SelfUpdate.Restore(exe);
            Assert.Equal("прежний", File.ReadAllText(exe));
        }

        [Fact]
        public void NewExe_Opened_OldOneIsLeftForIt()
        {
            var exe = Path.Combine(TestDir.New(), "PWRuLauncher.exe");
            File.WriteAllText(exe, "прежний"); File.WriteAllText(exe + SelfUpdate.OldSuffix, "позапрошлый");
            var next = Program("Thread.Sleep(300); EventWaitHandle.OpenExisting(e).Set(); Thread.Sleep(500); return Array.IndexOf(a, \"--updated-from\") == 0 ? 0 : 1;");
            var staged = Path.Combine(TestDir.New(), "новый.exe"); File.WriteAllBytes(staged, next);
            string? atFlush = null;
            void Note(string p) { if (p == exe + SelfUpdate.NewSuffix) atFlush = File.ReadAllText(exe) + "+" + File.ReadAllText(exe + SelfUpdate.OldSuffix); }
            SafeFile.Flushed += Note;
            try { SelfUpdate.SwapAndStart(exe, staged, "", waitMs: 60000); }
            finally { SafeFile.Flushed -= Note; }
            Assert.Equal("прежний+позапрошлый", atFlush);                         // новый уже на диске, а прежние ещё на месте
            Assert.Equal(next, File.ReadAllBytes(exe));
            Assert.Equal("прежний", File.ReadAllText(exe + SelfUpdate.OldSuffix));
        }

        [Fact]
        public void OldExe_StaysUntilNewOneHasWorkedOnce()
        {
            string exe = Path.Combine(TestDir.New(), "PWRuLauncher.exe"), old = exe + SelfUpdate.OldSuffix, fresh = exe + SelfUpdate.NewSuffix;
            void Launch(bool works)
            {
                bool before = SelfUpdate.WorkedBefore(exe);
                SelfUpdate.CleanupAtStart(exe, before);
                if (works) SelfUpdate.MarkWorked(exe);
            }
            for (int version = 1; version <= 2; version++)                        // второй раз — «только чтение» и та же папка
            {
                File.WriteAllText(exe, "новый " + version); File.WriteAllText(old, "прежний"); File.WriteAllText(fresh, "обрывок");
                if (version == 2) foreach (var p in new[] { exe, old, fresh }) File.SetAttributes(p, FileAttributes.ReadOnly);
                Launch(works: false);                                             // упал на отрисовке
                Assert.False(File.Exists(fresh));                                 // обрывок не нужен никому
                Launch(works: false);
                Launch(works: true);
                Assert.Equal("прежний", File.ReadAllText(old));                   // отработал только что, удалит следующий запуск
                Launch(works: true);
                Assert.False(File.Exists(old));
                Assert.True(File.Exists(exe));
                File.SetAttributes(exe, FileAttributes.Normal);
            }
        }

        [Fact]
        public void ReadOnlyExe_UpdatesAgainAndAgain()
        {
            var exe = Path.Combine(TestDir.New(), "PWRuLauncher.exe");
            File.WriteAllText(exe, "прежний");
            var next = Program("EventWaitHandle.OpenExisting(e).Set(); return 0;");
            for (int i = 0; i < 3; i++)
            {
                File.SetAttributes(exe, FileAttributes.ReadOnly);
                var staged = Path.Combine(TestDir.New(), "новый.exe"); File.WriteAllBytes(staged, next);
                SelfUpdate.SwapAndStart(exe, staged, "", waitMs: 60000);
            }
            Assert.Equal(next, File.ReadAllBytes(exe));
        }

        [Fact]
        public void WhileSwapping_OtherWindowDoesNotCleanUp()
        {
            var exe = Path.Combine(TestDir.New(), "PWRuLauncher.exe");
            File.WriteAllText(exe, "прежний"); File.WriteAllText(exe + SelfUpdate.NewSuffix, "новый");
            void Other(Action a) { var t = new Thread(() => a()); t.Start(); t.Join(); }
            GameLock.Try(exe, () => Other(() => SelfUpdate.CleanupAtStart(exe, true)));
            Assert.True(File.Exists(exe + SelfUpdate.NewSuffix));
            Other(() => SelfUpdate.CleanupAtStart(exe, true));
            Assert.False(File.Exists(exe + SelfUpdate.NewSuffix));
        }
    }
}
