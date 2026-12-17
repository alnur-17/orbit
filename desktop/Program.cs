using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Orbit
{
    static class Program
    {
        // Self-test mode: Orbit.exe --selftest <folder>  → loads the page, saves a screenshot and a report, exits.
        public static string SelfTestDir;

        [STAThread]
        static void Main(string[] args)
        {
            if (args.Length >= 2 && args[0] == "--selftest") SelfTestDir = args[1];

            using var mutex = new Mutex(true, SelfTestDir == null ? "Orbit.SingleInstance" : "Orbit.SelfTest", out bool first);
            if (!first) { Native.ActivateExisting("Orbit"); return; }

            ApplicationConfiguration.Initialize();
            Application.Run(new MainForm());
        }
    }

    static class Native
    {
        public const int WM_NCLBUTTONDOWN = 0xA1;
        public const int HTCAPTION = 2;

        [DllImport("user32.dll")] public static extern bool ReleaseCapture();
        [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int cmd);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hWnd);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        public static void ActivateExisting(string title)
        {
            var h = FindWindow(null, title);
            if (h == IntPtr.Zero) return;
            if (IsIconic(h)) ShowWindow(h, 9 /*SW_RESTORE*/);
            SetForegroundWindow(h);
        }

        public static void RoundCorners(IntPtr hwnd)
        {
            try
            {
                int pref = 2; // DWMWCP_ROUND (Windows 11)
                DwmSetWindowAttribute(hwnd, 33 /*DWMWA_WINDOW_CORNER_PREFERENCE*/, ref pref, sizeof(int));
                int dark = 1;
                DwmSetWindowAttribute(hwnd, 20 /*DWMWA_USE_IMMERSIVE_DARK_MODE*/, ref dark, sizeof(int));
            }
            catch { /* older Windows: ignore */ }
        }
    }

    class WindowBounds { public int X { get; set; } public int Y { get; set; } public int W { get; set; } public int H { get; set; } public bool Max { get; set; } }

    class MainForm : Form
    {
        const string Origin = "https://orbit.invalid/";
        static readonly Color Bg = Color.FromArgb(21, 20, 40);

        readonly WebView2 web = new WebView2();
        readonly string dataDir;
        Rectangle restoreBounds;

        public MainForm()
        {
            dataDir = Program.SelfTestDir != null
                ? Path.Combine(Path.GetTempPath(), "OrbitSelfTest")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Orbit");
            Directory.CreateDirectory(dataDir);

            Text = "Orbit";
            FormBorderStyle = FormBorderStyle.None;
            BackColor = Bg;
            MinimumSize = new Size(980, 620);
            StartPosition = FormStartPosition.Manual;
            try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath); } catch { }

            web.Dock = DockStyle.Fill;
            web.DefaultBackgroundColor = Bg;
            Controls.Add(web);

            LoadBounds();
            Load += async (_, __) => await InitWebAsync();
            FormClosing += (_, __) => SaveBounds();
            Resize += (_, __) => PostState();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.Style |= 0x00020000 /*WS_MINIMIZEBOX*/ | 0x00080000 /*WS_SYSMENU*/; // taskbar click minimizes/restores
                cp.ClassStyle |= 0x00020000; // CS_DROPSHADOW
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.RoundCorners(Handle);
        }

        // ---------- window position memory ----------
        string BoundsFile => Path.Combine(dataDir, "window.json");

        void LoadBounds()
        {
            var wa = Screen.PrimaryScreen.WorkingArea;
            int w = Math.Min(1440, (int)(wa.Width * 0.9)), h = Math.Min(920, (int)(wa.Height * 0.9));
            Bounds = new Rectangle(wa.X + (wa.Width - w) / 2, wa.Y + (wa.Height - h) / 2, w, h);
            try
            {
                if (Program.SelfTestDir != null || !File.Exists(BoundsFile)) return;
                var b = JsonSerializer.Deserialize<WindowBounds>(File.ReadAllText(BoundsFile));
                var r = new Rectangle(b.X, b.Y, Math.Max(b.W, MinimumSize.Width), Math.Max(b.H, MinimumSize.Height));
                foreach (var s in Screen.AllScreens)
                    if (s.WorkingArea.IntersectsWith(r)) { Bounds = r; break; }
                if (b.Max) Shown += (_, __) => ToggleMax();
            }
            catch { }
        }

        void SaveBounds()
        {
            if (Program.SelfTestDir != null) return;
            try
            {
                var r = WindowState == FormWindowState.Normal ? Bounds : (restoreBounds.IsEmpty ? RestoreBounds : restoreBounds);
                File.WriteAllText(BoundsFile, JsonSerializer.Serialize(new WindowBounds
                { X = r.X, Y = r.Y, W = r.Width, H = r.Height, Max = WindowState == FormWindowState.Maximized }));
            }
            catch { }
        }

        void ToggleMax()
        {
            if (WindowState == FormWindowState.Maximized) { WindowState = FormWindowState.Normal; return; }
            restoreBounds = Bounds;
            var s = Screen.FromHandle(Handle);
            // borderless windows would cover the taskbar without this
            MaximizedBounds = new Rectangle(s.WorkingArea.X - s.Bounds.X, s.WorkingArea.Y - s.Bounds.Y, s.WorkingArea.Width, s.WorkingArea.Height);
            WindowState = FormWindowState.Maximized;
        }

        void PostState()
        {
            try { web.CoreWebView2?.PostWebMessageAsJson("{\"t\":\"state\",\"max\":" + (WindowState == FormWindowState.Maximized ? "true" : "false") + "}"); } catch { }
        }

        // ---------- web view ----------
        async Task InitWebAsync()
        {
            try
            {
                var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(dataDir, "WebView2"));
                await web.EnsureCoreWebView2Async(env);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Не удалось запустить встроенный браузер Microsoft Edge WebView2.\n\n" + ex.Message +
                    "\n\nУстановите «WebView2 Runtime» с сайта Microsoft и запустите Orbit снова.", "Orbit", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Close();
                return;
            }

            var core = web.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultScriptDialogsEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;

            core.AddWebResourceRequestedFilter(Origin + "*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (s, e) =>
            {
                var path = new Uri(e.Request.Uri).AbsolutePath;
                if (path == "/" || path == "/index.html")
                {
                    var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("index.html");
                    e.Response = core.Environment.CreateWebResourceResponse(stream, 200, "OK", "Content-Type: text/html; charset=utf-8");
                }
                else e.Response = core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "");
            };

            // links that leave the app open in the normal browser
            core.NavigationStarting += (s, e) =>
            {
                if (e.Uri.StartsWith(Origin)) return;
                e.Cancel = true; OpenExternal(e.Uri);
            };
            core.NewWindowRequested += (s, e) => { e.Handled = true; OpenExternal(e.Uri); };

            core.ScriptDialogOpening += OnScriptDialog;
            core.WebMessageReceived += OnMessage;
            core.NavigationCompleted += async (s, e) =>
            {
                PostState();
                if (Program.SelfTestDir != null) await RunSelfTestAsync(e.IsSuccess);
            };

            core.Navigate(Origin + "index.html");
        }

        static void OpenExternal(string uri)
        {
            if (uri.StartsWith("http://") || uri.StartsWith("https://") || uri.StartsWith("mailto:"))
                try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); } catch { }
        }

        void OnScriptDialog(object sender, CoreWebView2ScriptDialogOpeningEventArgs e)
        {
            var d = e.GetDeferral();
            BeginInvoke(() =>
            {
                try
                {
                    if (e.Kind == CoreWebView2ScriptDialogKind.Confirm)
                    {
                        if (MessageBox.Show(this, e.Message, "Orbit", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) e.Accept();
                    }
                    else if (e.Kind == CoreWebView2ScriptDialogKind.Alert)
                    {
                        MessageBox.Show(this, e.Message, "Orbit"); e.Accept();
                    }
                }
                finally { d.Complete(); }
            });
        }

        void OnMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            JsonElement m;
            try { m = JsonDocument.Parse(e.WebMessageAsJson).RootElement; } catch { return; }
            string t = m.ValueKind == JsonValueKind.String ? m.GetString() : (m.TryGetProperty("t", out var tt) ? tt.GetString() : null);
            switch (t)
            {
                case "close": Close(); break;
                case "min": WindowState = FormWindowState.Minimized; break;
                case "max": ToggleMax(); break;
                case "drag": StartDrag(); break;
                case "resize":
                    if (WindowState != FormWindowState.Normal) break;
                    int ht = m.GetProperty("d").GetString() switch
                    { "l" => 10, "r" => 11, "t" => 12, "tl" => 13, "tr" => 14, "b" => 15, "bl" => 16, "br" => 17, _ => 0 };
                    if (ht > 0) { Native.ReleaseCapture(); Native.SendMessage(Handle, Native.WM_NCLBUTTONDOWN, (IntPtr)ht, IntPtr.Zero); }
                    break;
                case "save": SaveFile(m.GetProperty("name").GetString(), m.GetProperty("data").GetString()); break;
            }
        }

        void StartDrag()
        {
            if (WindowState == FormWindowState.Maximized)
            {
                // pull the window out of maximized state under the cursor, like a normal title bar
                var cur = Cursor.Position;
                double rel = (double)(cur.X - Left) / Math.Max(1, Width);
                var rb = restoreBounds.IsEmpty ? RestoreBounds : restoreBounds;
                WindowState = FormWindowState.Normal;
                Bounds = new Rectangle(cur.X - (int)(rb.Width * rel), cur.Y - 18, rb.Width, rb.Height);
            }
            Native.ReleaseCapture();
            Native.SendMessage(Handle, Native.WM_NCLBUTTONDOWN, (IntPtr)Native.HTCAPTION, IntPtr.Zero);
        }

        void SaveFile(string name, string data)
        {
            using var dlg = new SaveFileDialog
            {
                FileName = name,
                Filter = "Резервная копия Orbit (*.json)|*.json",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                File.WriteAllText(dlg.FileName, data);
                web.CoreWebView2.PostWebMessageAsJson("{\"t\":\"saved\"}");
            }
            catch (Exception ex) { MessageBox.Show(this, "Не удалось сохранить файл:\n" + ex.Message, "Orbit"); }
        }

        // ---------- self test ----------
        async Task RunSelfTestAsync(bool ok)
        {
            var dir = Program.SelfTestDir;
            Directory.CreateDirectory(dir);
            await Task.Delay(1200);
            string report = "navigation=" + ok;
            try
            {
                report += "\nhost=" + await web.CoreWebView2.ExecuteScriptAsync("!!(window.chrome&&window.chrome.webview)");
                report += "\ndesk=" + await web.CoreWebView2.ExecuteScriptAsync("document.documentElement.classList.contains('desk')");
                report += "\nsidebar=" + await web.CoreWebView2.ExecuteScriptAsync("document.querySelector('#sb').innerText.split('\\n').length");
                report += "\nevents=" + await web.CoreWebView2.ExecuteScriptAsync("S.events.length");
                report += "\nstorage=" + await web.CoreWebView2.ExecuteScriptAsync("(()=>{try{localStorage.setItem('x','1');return localStorage.getItem('x')}catch(e){return 'ERR '+e.message}})()");
                report += "\nresizers=" + await web.CoreWebView2.ExecuteScriptAsync("document.querySelectorAll('.rz').length");
                string[] views = { "calendar", "goals", "kanban", "heatmap" };
                foreach (var v in views)
                {
                    await web.CoreWebView2.ExecuteScriptAsync($"go('{v}')");
                    await Task.Delay(500);
                    using var fs = File.Create(Path.Combine(dir, v + ".png"));
                    await web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs);
                }
                await web.CoreWebView2.ExecuteScriptAsync("A.winMax()");
                await Task.Delay(600);
                report += "\nmaxButton=" + (WindowState == FormWindowState.Maximized);
                report += "\nmaxedClass=" + await web.CoreWebView2.ExecuteScriptAsync("document.documentElement.classList.contains('maxed')");
                await web.CoreWebView2.ExecuteScriptAsync("A.winMax()");
                await Task.Delay(600);
                report += "\nrestored=" + (WindowState == FormWindowState.Normal);
                await web.CoreWebView2.ExecuteScriptAsync("go('calendar')");
            }
            catch (Exception ex) { report += "\nerror=" + ex.Message; }
            File.WriteAllText(Path.Combine(dir, "report.txt"), report);
            Close();
        }
    }
}
