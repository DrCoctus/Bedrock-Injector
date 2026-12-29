using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace BedrockInjector;

public partial class MainWindow : Window
{
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int HTCAPTION = 0x0002;
    private const int DWMWA_CLOAK = 13;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern nint SendMessage(nint hWnd, int msg, nint wParam, nint lParam);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("gdi32.dll")]
    private static extern nint CreateRoundRectRgn(
        int nLeftRect,
        int nTopRect,
        int nRightRect,
        int nBottomRect,
        int nWidthEllipse,
        int nHeightEllipse);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(nint hWnd, nint hRgn, bool bRedraw);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hWnd, out RECT lpRect);

    private readonly DispatcherTimer _mcTimer;
    private bool _autoInjectEnabled;
    private int _lastInjectedPid = -1;
    private bool? _lastMcRunning;
    private bool _webRevealed;
    private bool _useWin10RoundedRegion;

    public MainWindow()
    {
        InitializeComponent();

        _mcTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(1200)
        };
        _mcTimer.Tick += McTimer_Tick;

        SourceInitialized += MainWindow_SourceInitialized;
        Loaded += MainWindow_Loaded;
        SizeChanged += (_, _) =>
        {
            if (_useWin10RoundedRegion) ApplyWin10RoundedRegion();
        };
        DpiChanged += (_, _) =>
        {
            if (_useWin10RoundedRegion) ApplyWin10RoundedRegion();
        };
    }

    private void SetCloaked(bool cloak)
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == nint.Zero) return;
            int value = cloak ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DWMWA_CLOAK, ref value, sizeof(int));
        }
        catch
        {
            // Ignore on unsupported systems
        }
    }

    private void ApplyWin10RoundedRegion()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == nint.Zero) return;

            var dpi = VisualTreeHelper.GetDpi(this);
            int widthPx;
            int heightPx;

            if (GetWindowRect(hwnd, out var rect) && rect.Right > rect.Left && rect.Bottom > rect.Top)
            {
                widthPx = rect.Right - rect.Left;
                heightPx = rect.Bottom - rect.Top;
            }
            else
            {
                widthPx = (int)Math.Round(ActualWidth * dpi.DpiScaleX);
                heightPx = (int)Math.Round(ActualHeight * dpi.DpiScaleY);
            }

            if (widthPx <= 0 || heightPx <= 0) return;

            int radiusPx = (int)Math.Round(12 * dpi.DpiScaleX);
            int diameter = Math.Max(12, radiusPx * 2);

            nint hRgn = CreateRoundRectRgn(0, 0, widthPx + 1, heightPx + 1, diameter, diameter);
            if (hRgn != nint.Zero)
            {
                SetWindowRgn(hwnd, hRgn, true);
            }
        }
        catch
        {
            // Ignore if region cannot be applied
        }
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        bool nativeRounded = false;
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (Environment.OSVersion.Version.Build >= 22000)
            {
                int preference = DWMWCP_ROUND;
                int hr = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref preference, sizeof(int));
                nativeRounded = (hr == 0);
            }
        }
        catch
        {
            nativeRounded = false;
        }

        if (!nativeRounded)
        {
            _useWin10RoundedRegion = true;
            ApplyWin10RoundedRegion();
        }

        SetCloaked(true);
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (_useWin10RoundedRegion)
        {
            ApplyWin10RoundedRegion();
        }

        _ = Task.Delay(2500).ContinueWith(_ =>
        {
            Dispatcher.Invoke(() => SetCloaked(false));
        });

        try
        {
            var baseDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "BedrockInjector");
            var userDataDir = Path.Combine(baseDir, "WebView2");
            var wwwDir = Path.Combine(baseDir, "www");
            Directory.CreateDirectory(userDataDir);
            Directory.CreateDirectory(wwwDir);

            string html = LoadEmbeddedHtml();
            File.WriteAllText(Path.Combine(wwwDir, "index.html"), html);
            ExtractEmbeddedFonts(wwwDir);

            var env = await CoreWebView2Environment.CreateAsync(null, userDataDir);
            WebView.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 16, 19, 25);

            await WebView.EnsureCoreWebView2Async(env);
            WebView.ZoomFactor = 1.0;

            var settings = WebView.CoreWebView2.Settings;
            settings.AreDefaultContextMenusEnabled = false;
            settings.AreDevToolsEnabled = false;
            settings.IsStatusBarEnabled = false;
            settings.IsZoomControlEnabled = false;

            WebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                "app.bedrockinjector.local",
                wwwDir,
                CoreWebView2HostResourceAccessKind.Allow);

            WebView.CoreWebView2.WebMessageReceived += CoreWebView2_WebMessageReceived;
            WebView.CoreWebView2.NavigationCompleted += CoreWebView2_NavigationCompleted;

            WebView.Source = new Uri("https://app.bedrockinjector.local/index.html");
            _mcTimer.Start();
        }
        catch (Exception ex)
        {
            SetCloaked(false);
            MessageBox.Show(
                "WebView2 Runtime is required to run Bedrock Injector.\n\n" + ex.Message,
                "Bedrock Injector",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Close();
        }
    }

    private static void ExtractEmbeddedFonts(string wwwDir)
    {
        try
        {
            var fontsDir = Path.Combine(wwwDir, "fonts");
            Directory.CreateDirectory(fontsDir);

            var asm = Assembly.GetExecutingAssembly();
            foreach (var resName in asm.GetManifestResourceNames())
            {
                if (!resName.EndsWith(".woff2", StringComparison.OrdinalIgnoreCase)) continue;
                var parts = resName.Split('.');
                if (parts.Length < 2) continue;

                var fileName = parts[^2] + "." + parts[^1];
                var destPath = Path.Combine(fontsDir, fileName);

                using var stream = asm.GetManifestResourceStream(resName);
                if (stream == null) continue;
                using var fs = File.Create(destPath);
                stream.CopyTo(fs);
            }
        }
        catch
        {
            // Non-fatal if font extraction fails
        }
    }

    private async void CoreWebView2_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        await Task.Delay(60);
        await RevealWebViewAsync();
        SyncMinecraftStatus();
    }

    private async Task RevealWebViewAsync()
    {
        if (_webRevealed) return;
        _webRevealed = true;

        if (_useWin10RoundedRegion)
        {
            ApplyWin10RoundedRegion();
        }

        SetCloaked(false);
        Activate();

        try
        {
            if (WebView.CoreWebView2 != null)
            {
                if (_useWin10RoundedRegion)
                {
                    await WebView.CoreWebView2.ExecuteScriptAsync("document.body.classList.add('win10-rounded');");
                }
                await WebView.CoreWebView2.ExecuteScriptAsync("window.startMorph && window.startMorph();");
            }
        }
        catch
        {
            // Ignore script errors
        }
    }

    private static string LoadEmbeddedHtml()
    {
        var asm = Assembly.GetExecutingAssembly();
        var resName = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("index.html", StringComparison.OrdinalIgnoreCase))
            ?? throw new FileNotFoundException("Embedded index.html not found.");

        using var stream = asm.GetManifestResourceStream(resName)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private async Task<bool> LaunchMinecraftAndWaitAsync()
    {
        try
        {
            Process.Start(new ProcessStartInfo("minecraft://") { UseShellExecute = true });
        }
        catch
        {
            return false;
        }

        for (int i = 0; i < 30; i++)
        {
            var proc = Process.GetProcessesByName("Minecraft.Windows").FirstOrDefault();
            if (proc != null)
            {
                _lastInjectedPid = proc.Id;
                return true;
            }
            await Task.Delay(500);
        }

        return false;
    }

    private async void CoreWebView2_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var typeEl)) return;
            var type = typeEl.GetString();

            switch (type)
            {
                case "ui_ready":
                    await RevealWebViewAsync();
                    SyncMinecraftStatus();
                    break;

                case "drag_window":
                    var hwnd = new WindowInteropHelper(this).Handle;
                    ReleaseCapture();
                    SendMessage(hwnd, WM_NCLBUTTONDOWN, HTCAPTION, 0);
                    break;

                case "close":
                    Close();
                    break;

                case "browse":
                    var dlg = new OpenFileDialog
                    {
                        Title = "Select DLL File",
                        Filter = "DLL Files (*.dll)|*.dll|All Files (*.*)|*.*",
                        CheckFileExists = true
                    };
                    if (dlg.ShowDialog(this) == true)
                    {
                        PostToWeb(new { type = "dll_selected", path = dlg.FileName });
                    }
                    break;

                case "drop_files":
                    if (e.AdditionalObjects is { Count: > 0 })
                    {
                        foreach (var obj in e.AdditionalObjects)
                        {
                            if (obj is CoreWebView2File file &&
                                file.Path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                            {
                                PostToWeb(new { type = "dll_selected", path = file.Path });
                                break;
                            }
                        }
                    }
                    break;

                case "set_auto":
                    _autoInjectEnabled = root.TryGetProperty("enabled", out var en) && en.GetBoolean();
                    if (!_autoInjectEnabled) _lastInjectedPid = -1;
                    break;

                case "launch_mc":
                    bool launched = await LaunchMinecraftAndWaitAsync();
                    _lastMcRunning = launched;
                    PostToWeb(new { type = "mc_launched", success = launched });
                    break;

                case "inject":
                    var dllPath = root.TryGetProperty("path", out var p) ? p.GetString() ?? "" : "";
                    var (success, errorKey, pid) = await Task.Run(() => DllInjector.InjectIntoMinecraft(dllPath));
                    if (success && pid > 0) _lastInjectedPid = pid;
                    PostToWeb(new { type = "inject_result", success, errorKey });
                    break;

                case "open_url":
                    var url = root.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
                    if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                    }
                    break;
            }
        }
        catch
        {
            // Ignore malformed messages
        }
    }

    private void SyncMinecraftStatus()
    {
        if (WebView.CoreWebView2 == null) return;
        bool running = Process.GetProcessesByName("Minecraft.Windows").Any();
        if (_lastMcRunning != running)
        {
            _lastMcRunning = running;
            PostToWeb(new { type = "mc_status", running });
        }
    }

    private void McTimer_Tick(object? sender, EventArgs e)
    {
        if (WebView.CoreWebView2 == null) return;

        var proc = Process.GetProcessesByName("Minecraft.Windows").FirstOrDefault();
        bool running = proc != null;

        if (_lastMcRunning != running)
        {
            _lastMcRunning = running;
            PostToWeb(new { type = "mc_status", running });
        }

        if (!running)
        {
            _lastInjectedPid = -1;
            return;
        }

        if (_autoInjectEnabled && proc!.Id != _lastInjectedPid)
        {
            _lastInjectedPid = proc.Id;
            PostToWeb(new { type = "mc_detected", pid = proc.Id });
        }
    }

    private void PostToWeb(object message)
    {
        if (WebView.CoreWebView2 == null) return;
        var json = JsonSerializer.Serialize(message);
        WebView.CoreWebView2.PostWebMessageAsJson(json);
    }
}
