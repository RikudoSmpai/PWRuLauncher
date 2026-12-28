using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using PWRuLauncher.Core;

namespace PWRuLauncher.Tests
{
    /// <summary>Поддельная папка игры и маленькие бандлы.</summary>
    internal static class Fake
    {
        public const string Intro = "HumbleIntro_PW.mp4";
        public static readonly IProgress<InstallProgress> NoProgress = new SyncProgress<InstallProgress>(_ => { });

        public static byte[] Noise(int seed, int size) { var b = new byte[size]; new Random(seed).NextBytes(b); return b; }

        public static string Sha(byte[] data)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
        }

        /// <summary>Игра «как из Steam»: exe-пустышка, пак, родное интро. Место на диске не проверяется настоящим.</summary>
        public static GameInstall Game()
        {
            var root = Path.Combine(TestDir.New(), "Project Wingman");
            Put(root, GameInstall.ShippingExeRelative, Noise(1, 100));
            Put(root, @"ProjectWingman\Content\Paks\ProjectWingman-WindowsNoEditor.pak", Noise(2, 500));
            Put(root, @"ProjectWingman\Content\Movies\" + Intro, Noise(3, 300));
            Put(root, @"ProjectWingman\Content\Movies\Other.mp4", Noise(4, 200));
            return GameInstall.FromAnyPath(root)!;
        }

        private static void Put(string root, string rel, byte[] data)
        {
            var p = Path.Combine(root, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllBytes(p, data);
        }

        /// <summary>Бандл версии n: все файлы другие, размеры и штамп тоже.</summary>
        public static string BundleFile(int n = 1)
        {
            var path = Path.Combine(TestDir.New(), "payload.zip");
            using var z = ZipFile.Open(path, ZipArchiveMode.Create);
            void Add(string name, byte[] data) { using var s = z.CreateEntry(name, CompressionLevel.NoCompression).Open(); s.Write(data, 0, data.Length); }
            Add("manifest.txt", Encoding.UTF8.GetBytes($"version=1.0.{n}\nvoice_size={40000 + n}\nsubs_size={3000 + n}\nbundle_stamp={7000 + n}\nmovies={Intro}\n"));
            Add(Payload.VoiceEntry, Noise(10 * n, 40000 + n));
            Add(Payload.SubsEntry, Noise(10 * n + 1, 3000 + n));
            Add("text/ue4ss/Win64/dwmapi.dll", Noise(10 * n + 2, 700 + n));
            Add("text/ue4ss/Win64/UE4SS.dll", Noise(10 * n + 3, 900 + n));
            Add("text/ue4ss/Win64/UE4SS-settings.ini", Noise(10 * n + 4, 50 + n));
            Add("text/ue4ss/Win64/Mods/mods.txt", Noise(10 * n + 5, 20 + n));
            Add("text/ue4ss/Win64/Mods/PWTextRU/enabled.txt", new byte[0]);
            Add($"text/ue4ss/Win64/Mods/PWTextRU/scripts/main{n}.lua", Noise(10 * n + 6, 400 + n));
            Add("text/ue4ss/Movies/" + Intro, Noise(10 * n + 7, 350 + n));
            return path;
        }

        public static Payload Bundle(int n = 1) => Payload.TryOpen("нет.exe", BundleFile(n))!;

        public static Installer Installer(Payload b, GameInstall g) => new Installer(b, g);
        public static void Install(this Installer i, bool voice, bool text) => i.InstallAsync(voice, text, NoProgress, CancellationToken.None).GetAwaiter().GetResult();
        public static void Remove(this Installer i, bool voice, bool text) => i.RemoveAsync(voice, text, NoProgress).GetAwaiter().GetResult();
        public static void RemoveAll(this Installer i) => i.RemoveAllAsync().GetAwaiter().GetResult();

        /// <summary>Все файлы игры: путь → сумма.</summary>
        public static SortedDictionary<string, string> Files(GameInstall g)
        {
            var d = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in Directory.GetFiles(g.Root, "*", SearchOption.AllDirectories)) d[f.Substring(g.Root.Length + 1)] = Sha(File.ReadAllBytes(f));
            return d;
        }

        /// <summary>Копия папки игры такой, какая она на диске сейчас: столько останется, если отключить питание.</summary>
        public static GameInstall Copy(GameInstall g)
        {
            var to = Path.Combine(TestDir.New(), "Project Wingman");
            foreach (var d in Directory.GetDirectories(g.Root, "*", SearchOption.AllDirectories)) Directory.CreateDirectory(to + d.Substring(g.Root.Length));
            foreach (var f in Directory.GetFiles(g.Root, "*", SearchOption.AllDirectories)) File.Copy(f, to + f.Substring(g.Root.Length));
            return GameInstall.FromAnyPath(to)!;
        }

        /// <summary>Наши временные папки и .part.</summary>
        public static IEnumerable<string> Scraps(GameInstall g) => Directory.GetFileSystemEntries(g.Root, "*", SearchOption.AllDirectories)
            .Where(p => p.EndsWith(".part") || Path.GetFileName(p).StartsWith("PWRU_new") || Path.GetFileName(p).StartsWith("PWRU_old"));
    }
}
