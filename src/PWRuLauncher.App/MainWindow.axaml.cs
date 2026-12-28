using System;
using System.Diagnostics;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Rendering.Composition;

namespace PWRuLauncher
{
    public partial class MainWindow : Window
    {
        private readonly MainViewModel _vm;

        public MainWindow()
        {
            InitializeComponent();
            var args = Environment.GetCommandLineArgs();
            string? payload = null, demo = null, releasesUrl = null, shot = null, game = null;
            bool autoCheck = true;
            for (int i = 1; i < args.Length; i++)
            {
                string Next() => i + 1 < args.Length ? args[i + 1].Trim('"', '\'') : "";
                switch (args[i])
                {
                    case "--payload": payload = Next(); break;
                    case "--demo": demo = Next(); break;
                    case "--releases-url": releasesUrl = Next(); break;
                    case "--shot": shot = Next(); break;
                    case "--game": game = Next(); break;
                    case "--no-update-check": autoCheck = false; break;
                }
            }
            if ((demo != null || shot != null) && releasesUrl == null) autoCheck = false;   // показ/скриншот — без сети, если не задан свой источник
            _vm = new MainViewModel(Program.Exe, payload, releasesUrl, autoCheck, game, Program.KeepDisk);
            if (demo != null) _vm.ApplyDemo(demo);
            _vm.RequestClose += () => Avalonia.Threading.Dispatcher.UIThread.Post(Close);
            DataContext = _vm;
            Opened += async (_, _) =>
            {
                _ = System.Threading.Tasks.Task.Run(Program.Cleanup);
                await FirstFrameAsync();
                Drawn = true;
                await System.Threading.Tasks.Task.Delay(WarmUpMs);
                await System.Threading.Tasks.Task.Run(Program.Worked);
            };

            // крестик, Alt+F4, панель задач, выключение Windows
            Closing += (_, e) => { if (!_vm.MayClose(e.CloseReason == WindowCloseReason.OSShutdown)) e.Cancel = true; };
            void Block() => ShutdownBlock.Set(TryGetPlatformHandle()?.Handle ?? IntPtr.Zero, _vm.BusyText);
            _vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.BusyText)) Block(); };
            Win32Properties.AddWndProcHookCallback(this, OnMessage);
            if (_vm.BusyText != null) Opened += (_, _) => Block();                // показ «closing»: состояние раньше окна

            // --shot <png>: окно рендерит себя в файл и закрывается (проверка вида без захвата экрана)
            if (shot != null)
            {
                // за краем экрана и без фокуса: снимок не мешает тому, кто работает за компьютером
                ShowActivated = false;
                WindowStartupLocation = WindowStartupLocation.Manual;
                Position = new Avalonia.PixelPoint(-20000, -20000);
                Opened += async (_, _) =>
                {
                    await System.Threading.Tasks.Task.Delay(releasesUrl != null ? 2000 : 600);
                    if (demo?.StartsWith("closing", StringComparison.Ordinal) == true) { Close(); await System.Threading.Tasks.Task.Delay(300); }     // окно обязано остаться и сказать почему
                    try
                    {
                        var size = new Avalonia.PixelSize((int)Width, (int)Height);
                        using var rtb = new Avalonia.Media.Imaging.RenderTargetBitmap(size, new Avalonia.Vector(96, 96));
                        rtb.Render(this);
                        rtb.Save(shot);
                    }
                    catch (Exception ex) { System.IO.File.WriteAllText(shot + ".err.txt", ex.ToString()); }
                    if (demo != null) _vm.ApplyDemo("ready");                     // снять «идёт запись», иначе окно не закроется
                    Close();
                };
            }
        }

        /// <summary>Выключают Windows. Avalonia отказывает из своего служебного окна, а причина записана у этого: пусть и откажет оно.</summary>
        private IntPtr OnMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const uint QueryEndSession = 0x11;
            if (message != QueryEndSession || _vm.MayClose(byWindows: true)) return IntPtr.Zero;
            handled = true;
            return IntPtr.Zero;                                                   // 0 — «нет»
        }

        /// <summary>Окно хоть раз нарисовано. Закрыли его раньше, чем прошла пауза, — лаунчер всё равно рабочий.</summary>
        internal bool Drawn { get; private set; }
        /// <summary>Пауза после первой отрисовки: видеодрайвер, который роняет окно, успеет это сделать.</summary>
        private const int WarmUpMs = 2500;

        /// <summary>Ждёт, пока поток отрисовки нарисует окно. Два раза: первый кадр может уйти ещё пустым.</summary>
        private async System.Threading.Tasks.Task FirstFrameAsync()
        {
            for (int i = 0; i < 2; i++)
                if (ElementComposition.GetElementVisual(this) is { } visual) await visual.Compositor.RequestCompositionBatchCommitAsync().Rendered;
        }

        // окно без системной рамки: тянем за шапку
        private void Header_PointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
        }

        private void Close_Click(object? sender, RoutedEventArgs e) => Close();
        private void Minimize_Click(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private async void Primary_Click(object? sender, RoutedEventArgs e) => await _vm.PrimaryAsync();

        private void Components_Click(object? sender, RoutedEventArgs e) => _vm.ComponentsOpen = !_vm.ComponentsOpen;
        private void Path_Click(object? sender, RoutedEventArgs e) => _vm.PathOpen = !_vm.PathOpen;

        private void About_Click(object? sender, RoutedEventArgs e) => _vm.AboutOpen = !_vm.AboutOpen;
        private void AboutClose_Click(object? sender, RoutedEventArgs e) => _vm.AboutOpen = false;
        private void Repo_Click(object? sender, RoutedEventArgs e) => OpenUrl(_vm.RepoUrl);
        private void Releases_Click(object? sender, RoutedEventArgs e) => OpenUrl(_vm.ReleasesUrl);
        private void NoteClose_Click(object? sender, RoutedEventArgs e) => _vm.DismissNote();
        private void Cancel_Click(object? sender, RoutedEventArgs e) => _vm.CancelDownload();
        private async void UpdateAction_Click(object? sender, RoutedEventArgs e) => await _vm.UpdateActionAsync();
        private async void Uninstall_Click(object? sender, RoutedEventArgs e) => await _vm.UninstallAsync();

        private static void OpenUrl(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { /* браузера нет — молчим */ }
        }

        private async void Browse_Click(object? sender, RoutedEventArgs e)
        {
            var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Папка Project Wingman",
                AllowMultiple = false,
            });
            var folder = picked.FirstOrDefault();
            if (folder == null) return;
            var path = folder.TryGetLocalPath();
            if (!string.IsNullOrEmpty(path)) _vm.SetPathFromPicker(path!);
        }
    }
}
