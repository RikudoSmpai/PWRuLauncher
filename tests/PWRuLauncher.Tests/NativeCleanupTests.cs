using System;
using System.IO;
using System.Runtime.InteropServices;
using PWRuLauncher.Core;
using Xunit;

namespace PWRuLauncher.Tests
{
    public class NativeCleanupTests
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr LoadLibrary(string path);
        [DllImport("kernel32.dll")] private static extern bool FreeLibrary(IntPtr h);

        [Fact]
        public void OnlyOwnOlderFolders_AndOnlyIfNobodyHoldsThem()
        {
            var root = Path.Combine(TestDir.New(), "native");
            var day = DateTime.UtcNow.AddDays(-10);
            string Dir(string name, int age, params string[] files)
            {
                var d = Path.Combine(root, name);
                Directory.CreateDirectory(d);
                foreach (var f in files) File.Copy(Path.Combine(Environment.SystemDirectory, "version.dll"), Path.Combine(d, f));
                Directory.SetCreationTimeUtc(d, day.AddDays(age));
                return d;
            }
            string old = Dir("0123456789ab", 1, "libSkiaSharp.dll", "libHarfBuzzSharp.dll", "av_libglesv2.dll.part"),
                   held = Dir("0123456789ac", 2, "libHarfBuzzSharp.dll", "libSkiaSharp.dll"),
                   mixed = Dir("0123456789ad", 3, "libSkiaSharp.dll", "чужой.dll"),
                   named = Dir("мои библиотеки", 3, "libSkiaSharp.dll"),
                   mine = Dir("0123456789ae", 5, "libSkiaSharp.dll"),
                   newer = Dir("0123456789af", 6, "libSkiaSharp.dll");
            var lib = LoadLibrary(Path.Combine(held, "libSkiaSharp.dll"));        // второе окно прежней версии
            Assert.NotEqual(IntPtr.Zero, lib);
            try
            {
                NativeCleanup.Clean(mine);
                Assert.False(Directory.Exists(old));
                Assert.Equal(2, Directory.GetFiles(held).Length);                 // не удалена ни одна, даже свободная
            }
            finally { FreeLibrary(lib); }
            NativeCleanup.Clean(mine);
            Assert.False(Directory.Exists(held));
            Assert.Equal(2, Directory.GetFiles(mixed).Length);
            foreach (var d in new[] { named, mine, newer }) Assert.Single(Directory.GetFiles(d));
        }
    }
}
