// 雙螢幕自動恢復：視窗、系統匣圖示與程式進入點
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using GDI = System.Drawing;

[assembly: AssemblyTitle("Dual Display Fix 雙螢幕自動恢復")]
[assembly: AssemblyProduct("Dual Display Fix 雙螢幕自動恢復")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace DualDisplay
{
    public class App
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SetCurrentProcessExplicitAppUserModelID(string id);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int size);
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

        const string MutexName = "Local\\DualDisplayFix", ShowName = "Local\\DualDisplayFixShow", QuitName = "Local\\DualDisplayFixQuit"; static string Title { get { return Lang.T("雙螢幕自動恢復", "Dual Display Fix"); } }

        readonly bool observe; readonly Window win; Forms.NotifyIcon tray; Forms.ToolStripMenuItem trayOpen, trayFix, trayPause, trayExit; EventWaitHandle showEvent; static string langKey = "";
        bool exiting, hintShown, wasWorking; Look look; string themeKey; static string settingsPath; System.Windows.Controls.Primitives.Popup themePopup; StackPanel themeList; readonly Stage stage = new Stage(); readonly Action[] place = new Action[3]; Grid root; Border mapHost, lineHost; string backKey = ""; int[] mapBack; bool relay = true; int sizedAt; EventWaitHandle quitEvent; bool locked; TimeSpan lastFrame; string mapKey = "", trayKey = ""; int seenVersion = -1;
        readonly Canvas map; readonly TextBlock headline, detail, step1Text, step2Text, counts, clock, stats; readonly TextBlock[,] live = new TextBlock[3, 4]; readonly Meter[] meters = { new Meter(Engine.PANEL), new Meter(Engine.HUB), new Meter(Engine.NATIVE) }; readonly Timeline line = new Timeline(); long rateTick, rateChecks; double rate; readonly ProgressBar step1Bar, step2Bar; readonly StackPanel steps, events; readonly Button fix, pause; readonly Ellipse dot;

        T Get<T>(string name) where T : class { T x = win.FindName(name) as T; if (x == null) throw new InvalidOperationException("missing element " + name); return x; }

        App(bool observe, string theme)
        {
            this.observe = observe;
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("MainWindow.xaml")) win = (Window)XamlReader.Load(s); Lang.Apply(win.Resources);
            map = Get<Canvas>("Map"); headline = Get<TextBlock>("Headline"); detail = Get<TextBlock>("Detail"); step1Text = Get<TextBlock>("Step1Text"); step2Text = Get<TextBlock>("Step2Text"); counts = Get<TextBlock>("Counts");
            step1Bar = Get<ProgressBar>("Step1Bar"); step2Bar = Get<ProgressBar>("Step2Bar"); steps = Get<StackPanel>("Steps"); events = Get<StackPanel>("Events"); fix = Get<Button>("FixButton"); pause = Get<Button>("PauseButton"); dot = Get<Ellipse>("Dot"); clock = Get<TextBlock>("Clock"); stats = Get<TextBlock>("Stats");
            line.Meters = meters; line.Paint = Paint; root = Get<Grid>("Root"); lineHost = Get<Border>("TimelineHost"); mapHost = Get<Border>("MapHost"); lineHost.Child = line.View; mapHost.Child = stage.View; Grid lg = Get<Grid>("LiveGrid"); int[] cols = { 0, 2, 3, 4 };
            for (int r = 0; r < 3; r++) for (int c = 0; c < 4; c++) { TextBlock t = new TextBlock(); t.FontSize = c == 3 ? 12 : c == 1 ? 15 : 13; t.FontWeight = c == 1 ? FontWeights.SemiBold : FontWeights.Normal; t.TextAlignment = c == 0 ? TextAlignment.Left : TextAlignment.Right; t.VerticalAlignment = VerticalAlignment.Center; t.TextTrimming = TextTrimming.CharacterEllipsis; if (c == 3) t.SetResourceReference(TextBlock.ForegroundProperty, "Muted"); Grid.SetRow(t, r + 1); Grid.SetColumn(t, cols[c]); lg.Children.Add(t); live[r, c] = t; }
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico"))
            {
                BitmapDecoder d = BitmapDecoder.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad); BitmapFrame big = d.Frames[0]; foreach (BitmapFrame f in d.Frames) if (f.PixelWidth > big.PixelWidth) big = f;
                win.Icon = big; Image img = Get<Image>("TitleIcon"); img.Source = big; RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            }
            Get<Button>("MinButton").Click += delegate { win.WindowState = WindowState.Minimized; }; Get<Button>("CloseButton").Click += delegate { win.Close(); }; Get<Button>("ExitButton").Click += delegate { Exit(); };
            fix.Click += delegate { Engine.RecoverNow(); }; pause.Click += delegate { Engine.SetPaused(!Engine.Paused); Refresh(); };
            map.SizeChanged += delegate { mapKey = ""; sizedAt = Environment.TickCount; Refresh(); }; win.SourceInitialized += delegate { Frame(); };
            themePopup = Get<System.Windows.Controls.Primitives.Popup>("ThemePopup"); themeList = Get<StackPanel>("ThemeList"); int closed = Environment.TickCount - 1000; themePopup.Closed += delegate { closed = Environment.TickCount; }; Get<Button>("ThemeButton").Click += delegate { if (Environment.TickCount - closed < 250) return; FillThemes(); themePopup.IsOpen = true; }; // 選單開著時再按一次只會關閉
            win.KeyDown += delegate(object o, System.Windows.Input.KeyEventArgs e) { System.Windows.Input.Key k = e.Key == System.Windows.Input.Key.ImeProcessed ? e.ImeProcessedKey : e.Key; if (k == System.Windows.Input.Key.T && !e.IsRepeat) NextTheme(); else if (k == System.Windows.Input.Key.L && !e.IsRepeat) SetLang(Lang.En ? "zh" : "en"); else if (k == System.Windows.Input.Key.Escape) themePopup.IsOpen = false; }; // 中文輸入法開啟時也能用
            for (int r = 0; r < 3; r++) for (int c = 1; c < 3; c++) live[r, c].SetResourceReference(TextBlock.FontFamilyProperty, "NumFont"); SetTheme(theme, false);
        }

        // ---------- 外觀 ----------
        Brush Paint(string key) { return (Brush)win.Resources[key]; }
        void SetTheme(string key, bool save)
        {
            Look l = Look.Find(key); if (l == null) key = "auto"; themeKey = key; look = l ?? Look.Find(SystemDark() ? "dark" : "light"); look.Apply(win.Resources); line.Glow = look.Glow; line.Fade = look.Fade; mapKey = ""; trayKey = ""; backKey = ""; relay = true; seenVersion = -1; stage.View.Visibility = look.Glow > 0 ? Visibility.Visible : Visibility.Collapsed; Frame();
            for (int i = 0; i < 3; i++) live[i, 1].Effect = look.Glow > 0 ? Halo(Tone(i), 14) : null; clock.Effect = look.Glow > 0 ? Halo(((SolidColorBrush)Paint("Busy")).Color, 16) : null; Refresh();
            if (save) Save();
        }
        // langKey 是使用者選過的語言；沒選過時是空字串，每次啟動依系統判斷
        void SetLang(string key) { langKey = key; Lang.Set(key); Lang.Apply(win.Resources); TrayWords(); mapKey = ""; trayKey = ""; seenVersion = -1; Refresh(); RefreshLive(); if (themePopup.IsOpen) FillThemes(); Save(); }
        void TrayWords() { if (tray == null) return; trayOpen.Text = Lang.T("開啟視窗", "Open window"); trayFix.Text = Lang.T("立即恢復", "Recover now"); trayExit.Text = Lang.T("結束程式", "Exit"); }
        void Save() { if (observe) return; try { File.WriteAllText(settingsPath, "theme=" + themeKey + (langKey == "" ? "" : "\r\nlang=" + langKey)); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        static string Saved(string key, string none) { try { if (File.Exists(settingsPath)) foreach (string l in File.ReadAllLines(settingsPath)) if (l.StartsWith(key + "=")) return l.Substring(key.Length + 1).Trim(); } catch (IOException) { } catch (UnauthorizedAccessException) { } return none; }
        void NextTheme() { int i = Array.IndexOf(Look.All, Look.Find(themeKey)); SetTheme(Look.All[(i + 1) % Look.All.Length].Key, true); if (themePopup.IsOpen) FillThemes(); }
        Color Hue(string key) { return ((SolidColorBrush)Paint(key)).Color; }
        Color Tone(int i) { return ((SolidColorBrush)Paint("Lane" + i)).Color; }
        static System.Windows.Media.Effects.DropShadowEffect Halo(Color c, double size) { System.Windows.Media.Effects.DropShadowEffect e = new System.Windows.Media.Effects.DropShadowEffect(); e.Color = c; e.BlurRadius = size; e.ShadowDepth = 0; e.Opacity = 0.75; e.Freeze(); return e; }

        void FillThemes()
        {
            themeList.Children.Clear(); List<string> keys = new List<string>(); foreach (Look l in Look.All) keys.Add(l.Key); keys.Add("auto");
            foreach (string key in keys)
            {
                string k = key; Look l = Look.Find(k); Look sample = l ?? Look.Find(SystemDark() ? "dark" : "light"); Button b = new Button(); b.Style = (Style)win.Resources["Choice"]; DockPanel row = new DockPanel();
                Border chip = new Border(); chip.Width = 34; chip.Height = 20; chip.CornerRadius = new CornerRadius(5); chip.Background = Look.Solid(sample.Back[0]); chip.BorderBrush = Paint("Edge"); chip.BorderThickness = new Thickness(1); chip.Margin = new Thickness(0, 0, 10, 0); StackPanel dots = new StackPanel(); dots.Orientation = Orientation.Horizontal; dots.HorizontalAlignment = HorizontalAlignment.Center; dots.VerticalAlignment = VerticalAlignment.Center;
                foreach (string c in sample.Lanes) { Ellipse e = new Ellipse(); e.Width = e.Height = 6; e.Margin = new Thickness(1.5, 0, 1.5, 0); e.Fill = Look.Solid(c); dots.Children.Add(e); } chip.Child = dots; row.Children.Add(chip);
                Choice(b, row, l == null ? Lang.T("跟隨系統", "Follow system") : l.Name, k == themeKey); b.Click += delegate { SetTheme(k, true); FillThemes(); };
            }
            Border rule = new Border(); rule.Height = 1; rule.Margin = new Thickness(8, 5, 8, 5); rule.Background = Paint("Edge"); themeList.Children.Add(rule);
            foreach (string key in new string[] { "zh", "en" }) { string k = key; Button b = new Button(); b.Style = (Style)win.Resources["Choice"]; Choice(b, new DockPanel(), k == "en" ? "English" : "繁體中文", (k == "en") == Lang.En); b.Click += delegate { SetLang(k); }; } // 語言名稱固定用該語言書寫
        }
        void Choice(Button b, DockPanel row, string text, bool on)
        {
            TextBlock mark = new TextBlock(); mark.Text = on ? "\uE73E" : ""; mark.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"); mark.FontSize = 12; mark.VerticalAlignment = VerticalAlignment.Center; mark.Foreground = Paint("Accent"); DockPanel.SetDock(mark, Dock.Right); row.Children.Add(mark);
            TextBlock name = new TextBlock(); name.Text = text; name.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(name); b.Content = row; System.Windows.Automation.AutomationProperties.SetName(b, text + (on ? Lang.T("，使用中", ", selected") : "")); themeList.Children.Add(b);
        }
        void Frame() { IntPtr h = new WindowInteropHelper(win).Handle; if (h == IntPtr.Zero) return; int round = 2, d = look != null && look.Dark ? 1 : 0; DwmSetWindowAttribute(h, 33, ref round, 4); DwmSetWindowAttribute(h, 20, ref d, 4); }
        static bool SystemDark() { object v = Microsoft.Win32.Registry.GetValue("HKEY_CURRENT_USER\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize", "AppsUseLightTheme", 1); return v is int && (int)v == 0; }

        TextBlock Text(string s, double size, string brush, FontWeight w) { TextBlock t = new TextBlock(); t.Text = s; t.FontSize = size; t.Foreground = Paint(brush); t.FontWeight = w; t.TextAlignment = TextAlignment.Center; t.TextWrapping = TextWrapping.Wrap; return t; }

        // ---------- 螢幕排列圖：依實際位置、大小與方向繪製 ----------
        void DrawMap(Screen[] list, Phase p)
        {
            double cw = map.ActualWidth, ch = map.ActualHeight; if (cw < 40 || ch < 40 || list.Length == 0) return;
            double dpi = VisualTreeHelper.GetDpi(win).DpiScaleX; string key = cw + "x" + ch + p + dpi + Lang.En; foreach (Screen s in list) key += "|" + s.Id + "," + s.Name + "," + s.X + "," + s.Y + "," + s.DeskW + "," + s.DeskH + "," + s.Connected + s.Active; if (key == mapKey) return; mapKey = key; map.Children.Clear(); bool motion = SystemParameters.ClientAreaAnimation, done = wasWorking && p == Phase.Watching; wasWorking = p == Phase.Step1 || p == Phase.Step2; int at = -1; foreach (Screen s in list) done &= s.Active;
            double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue; foreach (Screen s in list) { x0 = Math.Min(x0, s.X); y0 = Math.Min(y0, s.Y); x1 = Math.Max(x1, s.X + s.DeskW); y1 = Math.Max(y1, s.Y + s.DeskH); }
            double pad = look.Glow > 0 ? 30 : 24; double k = Math.Min((cw - pad * 2) / (x1 - x0), (ch - pad * 2) / (y1 - y0)), ox = (cw - (x1 - x0) * k) / 2, oy = (ch - (y1 - y0) * k) / 2; Screen first = list[0]; relay = true;
            foreach (Screen s in list)
            {
                bool busy = (p == Phase.Step1 && s.Id == Engine.HUB) || (p == Phase.Step2 && s.Id == Engine.NATIVE), waiting = p == Phase.Step1 && s.Id == Engine.NATIVE; double w = Math.Max(40, s.DeskW * k - 6), h = Math.Max(30, s.DeskH * k - 6);
                Grid g = new Grid(); g.Width = w; g.Height = h; Canvas.SetLeft(g, ox + (s.X - x0) * k + 3); Canvas.SetTop(g, oy + (s.Y - y0) * k + 3);
                at++; string lane = "Lane" + at;
                if (look.Glow > 0) // 有發光效果的主題：由 Glass 逐像素繪製，並對齊實際像素
                {
                    Glass q = stage.Glass[at]; q.Source = meters[at]; q.Offset = -40 * at; int px = (int)Math.Round(Canvas.GetLeft(g) * dpi), py = (int)Math.Round(Canvas.GetTop(g) * dpi), pattern = look.Pattern; double gw = w, gh = h, cx = ((first.X + first.DeskW / 2.0) - (s.X + s.DeskW / 2.0)) * k, cy = ((first.Y + first.DeskH / 2.0) - (s.Y + s.DeskH / 2.0)) * k; Canvas.SetLeft(g, px / dpi); Canvas.SetTop(g, py / dpi);
                    place[at] = delegate { q.Shape(gw, gh, dpi, pattern, cx, cy, px, py, stage.View.W, stage.View.H); };
                    q.Set(busy ? Mood.Busy : s.Active ? Mood.On : waiting ? Mood.Wait : s.Connected ? Mood.Idle : Mood.Off, Hue(busy ? "Busy" : s.Active ? lane : "Edge"), Hue(busy ? "BusyFill" : s.Active ? "LaneFill" + at : "Surface"), Hue(busy ? "Busy" : s.Active ? lane : "Edge"), 0.16 * at); if (!motion) q.Still(); else if (done) q.Wave();
                }
                else
                {
                    Rectangle r = new Rectangle(); r.RadiusX = r.RadiusY = 7; r.StrokeThickness = busy || s.Active ? 2 : 1.5; r.Fill = busy ? Paint("BusyFill") : s.Active ? Paint("LaneFill" + at) : s.Connected ? Paint("Surface") : Brushes.Transparent; r.Stroke = busy ? Paint("Busy") : s.Active ? Paint(lane) : Paint("Edge");
                    if (!s.Active && !busy) r.StrokeDashArray = new DoubleCollection(new double[] { 4, 3 }); g.Children.Add(r);
                    if (busy && motion) { DoubleAnimation a = new DoubleAnimation(1, 0.45, new Duration(TimeSpan.FromMilliseconds(700))); a.AutoReverse = true; a.RepeatBehavior = RepeatBehavior.Forever; r.BeginAnimation(UIElement.OpacityProperty, a); }
                }
                StackPanel t = new StackPanel(); t.VerticalAlignment = VerticalAlignment.Center; t.Margin = new Thickness(6, 0, 6, 0); string state = busy ? Lang.T("啟用中", "Turning on") : waiting ? Lang.T("稍後啟用", "Up next") : s.Active ? Lang.T("使用中", "In use") : s.Connected ? Lang.T("未啟用", "Off") : Lang.T("未連接", "Not connected");
                t.Children.Add(Text(s.Name, 14, s.Connected ? "Ink" : "Muted", FontWeights.SemiBold)); if (s.Id != Engine.PANEL) { TextBlock port = Text(s.Port, 12, "Muted", FontWeights.Normal); port.Margin = new Thickness(0, 2, 0, 0); t.Children.Add(port); }
                TextBlock st = Text(state, 12, busy ? "Busy" : s.Active ? lane : "Muted", FontWeights.SemiBold); st.Margin = new Thickness(0, 6, 0, 0); if (h > 70) t.Children.Add(st); g.Children.Add(t); map.Children.Add(g);
                if (done && motion && look.Glow == 0) { Rectangle f = new Rectangle(); f.RadiusX = f.RadiusY = 7; f.Fill = Paint(lane); f.IsHitTestVisible = false; f.Opacity = 0; g.Children.Add(f); DoubleAnimation a = new DoubleAnimation(0.75, 0, new Duration(TimeSpan.FromMilliseconds(900))); a.BeginTime = TimeSpan.FromMilliseconds(at * 140); a.EasingFunction = new QuadraticEase(); f.BeginAnimation(UIElement.OpacityProperty, a); } // 恢復完成時依序亮起
            }
        }

        // 大小、主題或螢幕狀態改變後，重新準備動畫區的底圖與文字
        void Rebuild()
        {
            relay = false; win.UpdateLayout(); double s = VisualTreeHelper.GetDpi(win).DpiScaleX; int w, h, mw, mh; line.View.Target(out w, out h); stage.View.Target(out mw, out mh); if (w < 40 || h < 40) { relay = true; return; } bool glow = look.Glow > 0 && mw > 40 && mh > 40;
            string key = look.Key + s + "," + w + "," + h + "," + mw + "," + mh + "," + root.ActualWidth + "," + root.ActualHeight;
            if (key != backKey)
            {
                backKey = key; Size whole = new Size(root.ActualWidth, root.ActualHeight); line.Fit(w, h, s, Surface.Backdrop(root.Background, whole, Paint("Well"), 6, new Rect(lineHost.TranslatePoint(new Point(0, 0), root), new Size(w / s, h / s)), s, w, h));
                if (glow) mapBack = Surface.Backdrop(root.Background, whole, Paint("Stage"), 10, new Rect(mapHost.TranslatePoint(new Point(0, 0), root), new Size(mw / s, mh / s)), s, mw, mh);
            }
            if (glow) { stage.Compose(mw, mh, s, mapBack, map); foreach (Action a in place) if (a != null) a(); stage.Step(0); } line.Frame();
        }
        void Ready() { if (line.View.Misfit || (look.Glow > 0 && stage.View.Misfit)) relay = true; if (relay && Environment.TickCount - sizedAt > 120) Rebuild(); }

        static string Span(TimeSpan t) { if (Lang.En) return "Stable for " + (t.TotalHours < 1 ? "" : (int)t.TotalHours + " h ") + (t.TotalMinutes < 1 ? "" : t.Minutes + " min ") + t.Seconds + " s"; if (t.TotalMinutes < 1) return "已穩定 " + (int)t.TotalSeconds + " 秒"; if (t.TotalHours < 1) return "已穩定 " + (int)t.TotalMinutes + " 分 " + t.Seconds.ToString("00") + " 秒"; return "已穩定 " + (int)t.TotalHours + " 小時 " + t.Minutes.ToString("00") + " 分 " + t.Seconds.ToString("00") + " 秒"; }

        // 排列圖的動畫：視窗在前景且插著電源時跟著螢幕更新（每秒約 60 次），其他時候改用計時器，每秒約 30 次；看不到視窗時停止。
        // CompositionTarget.Rendering 會讓 WPF 不停空轉，所以只在需要最流暢時使用。
        DispatcherTimer calm; readonly Stopwatch pace = Stopwatch.StartNew(); double lastPace; int animating; // 0 停止、1 省電、2 流暢
        void Animate(int mode)
        {
            if (mode == animating) return; if (animating == 2) CompositionTarget.Rendering -= Paced; if (animating == 1) calm.Stop(); animating = mode; lastPace = pace.Elapsed.TotalSeconds; lastFrame = TimeSpan.Zero;
            if (calm == null) { calm = new DispatcherTimer(DispatcherPriority.Render); calm.Interval = TimeSpan.FromMilliseconds(32); calm.Tick += delegate { Advance(); }; } if (mode == 2) CompositionTarget.Rendering += Paced; if (mode == 1) calm.Start();
        }
        void Paced(object o, EventArgs e) { TimeSpan t = ((RenderingEventArgs)e).RenderingTime; if (t == lastFrame) return; lastFrame = t; Advance(); }
        void Advance() { double now = pace.Elapsed.TotalSeconds, dt = now - lastPace; lastPace = now; stage.Step(dt > 0.1 ? 1 / 60.0 : dt); }
        int beat;
        void RefreshLive()
        {
            line.Frame(); if (Engine.CurrentPhase == Phase.Step1 || Engine.CurrentPhase == Phase.Step2) clock.Text = Engine.RecoverSeconds.ToString("F1") + Lang.T(" 秒", " s"); if (beat++ % 5 != 0) return; // 波形每次更新，文字約每 0.2 秒更新
            Screen[] list = Engine.Screens; long now = DateTime.Now.Ticks, n = Engine.Checks; if (rateTick == 0) { rateTick = now; rateChecks = n; } else if (now - rateTick >= 10000000) { rate = (n - rateChecks) * 1e7 / (now - rateTick); rateTick = now; rateChecks = n; }
            string per = rate == 0 ? "—" : rate.ToString("F1"), ms = Engine.CheckMs.ToString("F2"), sum = n.ToString("N0"); stats.Text = Lang.T("每秒檢查 " + per + " 次，每次 " + ms + " 毫秒，累計 " + sum + " 次", per + " checks per second, " + ms + " ms each, " + sum + " in total");
            for (int i = 0; i < 3 && list.Length == 3; i++) { Screen s = list[i]; double hz = meters[i].Hz; live[i, 0].Text = s.Name; live[i, 1].Foreground = s.Active && look.Glow > 0 ? Paint("Lane" + i) : Paint("Ink"); live[i, 1].Text = s.Active && hz > 0 ? hz.ToString("F2") + " Hz" : "—"; live[i, 2].Text = meters[i].Frames.ToString("N0"); live[i, 3].Text = !s.Connected ? Lang.T("未連接", "Not connected") : !s.Active ? Lang.T("未啟用", "Off") : s.SigW + "×" + s.SigH + Lang.T("，", ", ") + s.PixelMHz.ToString("F1") + " MHz"; }
        }

        void Refresh()
        {
            Screen[] list = Engine.Screens; Phase p = Engine.CurrentPhase; bool both = Engine.BothConnected, all = list.Length == 3; string hub = Lang.T("Hub 的螢幕", "the hub display"), hdmi = Lang.T("筆電 HDMI 的螢幕", "the laptop HDMI display"); int external = 0;
            foreach (Screen s in list) { all &= s.Active; if (s.Id != Engine.PANEL && s.Connected) external++; if (s.Id == Engine.HUB && s.Connected) hub = s.Name + Lang.T("（Hub）", " (hub)"); if (s.Id == Engine.NATIVE && s.Connected) hdmi = s.Name + Lang.T("（筆電 HDMI）", " (laptop HDMI)"); }
            bool working = p == Phase.Step1 || p == Phase.Step2; string h, d, c;
            if (working) { h = Lang.T("正在恢復畫面", "Recovering displays"); d = Lang.T("請先不要拔線，過程中畫面可能會閃一下。", "Keep the cables connected. The screens may flicker briefly."); c = "Busy"; }
            else if (p == Phase.Retrying) { h = Lang.T("這次沒有成功", "That did not work"); d = Lang.T("馬上會再試一次。", "Trying again in a moment."); c = "Busy"; }
            else if (p == Phase.Paused) { h = observe ? Lang.T("僅顯示狀態", "Display only") : Lang.T("已暫停監看", "Watching paused"); d = observe ? Lang.T("這個模式不會切換畫面。", "This mode never switches displays.") : Lang.T("螢幕有變動時不會自動處理。", "Display changes are not handled automatically."); c = "Muted"; }
            else if (all) { h = Lang.T("三個畫面都正常", "All displays are working"); DateTime since = Engine.AllSince; string last = Engine.LastRecover.ToString("F1"); d = since == DateTime.MinValue ? Lang.T("正在確認狀態", "Checking") : Span(DateTime.Now - since) + (Engine.LastRecover > 0 ? Lang.T("，上次恢復 " + last + " 秒全亮", ", last recovery " + last + " s") : ""); c = "Accent"; }
            else if (both) { h = Lang.T("有畫面沒有啟用", "A display is off"); d = Lang.T("按「立即恢復」可依序重新啟用。", "Press Recover now to turn the displays on one by one."); c = "Alert"; }
            else if (external == 1) { h = Lang.T("已連接一台外接螢幕", "One external display"); d = Lang.T("接上第二台後會自動處理。", "The rest is automatic once you connect the second one."); c = "Accent"; }
            else { h = Lang.T("尚未連接外接螢幕", "No external displays"); d = Lang.T("接上螢幕後會自動處理。", "The rest is automatic once you connect them."); c = "Muted"; }
            headline.Text = h; detail.Text = d; dot.Fill = Paint(c); steps.Visibility = working ? Visibility.Visible : Visibility.Collapsed;
            if (working) { step1Text.Text = Lang.T("1  先啟用 ", "1  Turn on ") + hub; step2Text.Text = p == Phase.Step2 && Engine.RecoverAllOn ? Lang.T("2  三個畫面已全亮，確認是否穩定", "2  All three are on, checking stability") : Lang.T("2  再加開 ", "2  Then add ") + hdmi; step1Bar.Value = p == Phase.Step2 ? 1 : Engine.Progress; step2Bar.Value = p == Phase.Step2 ? Engine.Progress : 0; step2Text.Foreground = Paint(p == Phase.Step2 ? "Ink" : "Muted"); step1Text.Foreground = Paint(p == Phase.Step1 ? "Ink" : "Muted"); }
            clock.Text = working ? Engine.RecoverSeconds.ToString("F1") + Lang.T(" 秒", " s") : ""; fix.IsEnabled = both && !working && !observe; fix.Style = (Style)win.Resources[both && !all ? "Primary" : "Secondary"]; pause.IsEnabled = !observe; pause.Content = Engine.Paused ? Lang.T("繼續監看", "Resume watching") : Lang.T("暫停監看", "Pause watching"); DrawMap(list, p);
            if (seenVersion != Engine.Version)
            {
                seenVersion = Engine.Version; events.Children.Clear(); int n = 0; counts.Text = Engine.ToolFixes + Engine.WindowsFixes == 0 ? "" : Lang.T("工具恢復 " + Engine.ToolFixes + " 次，Windows 自行恢復 " + Engine.WindowsFixes + " 次", "Recovered by tool: " + Engine.ToolFixes + ", by Windows: " + Engine.WindowsFixes);
                foreach (Entry e in Engine.Entries)
                {
                    if (++n > 40) break; Grid g = new Grid(); g.Margin = new Thickness(0, 0, 8, 7); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) }); g.ColumnDefinitions.Add(new ColumnDefinition());
                    TextBlock a = Text(e.Time.ToString("HH:mm:ss"), 12, "Muted", FontWeights.Normal), b = Text(e.Text, 13, e.Kind == 1 ? "Accent" : e.Kind == 2 ? "Busy" : e.Kind == 3 ? "Alert" : "Ink", FontWeights.Normal); a.TextAlignment = b.TextAlignment = TextAlignment.Left; a.Margin = new Thickness(0, 1, 0, 0); Grid.SetColumn(b, 1); g.Children.Add(a); g.Children.Add(b); events.Children.Add(g);
                }
            }
            if (tray != null)
            {
                string key = h + c + Engine.Paused + fix.IsEnabled; if (key != trayKey) { trayKey = key; string tip = Title + "\n" + h; tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip; Color q = ((SolidColorBrush)Paint(c)).Color; GDI.Icon old = tray.Icon; tray.Icon = TrayIcon(GDI.Color.FromArgb(q.R, q.G, q.B)); if (old != null) { DestroyIcon(old.Handle); old.Dispose(); } trayFix.Enabled = fix.IsEnabled; trayPause.Text = (string)pause.Content; }
            }
        }

        // ---------- 系統匣 ----------
        static GDI.Icon TrayIcon(GDI.Color state)
        {
            using (GDI.Bitmap b = new GDI.Bitmap(32, 32)) using (GDI.Graphics g = GDI.Graphics.FromImage(b))
            {
                g.SmoothingMode = GDI.Drawing2D.SmoothingMode.AntiAlias; using (GDI.SolidBrush body = new GDI.SolidBrush(state)) using (GDI.Pen edge = new GDI.Pen(GDI.Color.White, 2)) { g.FillRectangle(body, 2, 3, 19, 14); g.DrawRectangle(edge, 2, 3, 19, 14); g.FillRectangle(body, 11, 13, 19, 14); g.DrawRectangle(edge, 11, 13, 19, 14); }
                return GDI.Icon.FromHandle(b.GetHicon());
            }
        }
        void ShowWindow() { win.Show(); if (win.WindowState == WindowState.Minimized) win.WindowState = WindowState.Normal; win.Activate(); win.Topmost = true; win.Topmost = false; win.Focus(); }
        void Exit() { exiting = true; Engine.Log(Lang.T("程式已結束。", "Tool closed.")); if (tray != null) { tray.Visible = false; tray.Dispose(); } Application.Current.Shutdown(); }

        int Run(EventWaitHandle show, EventWaitHandle quit)
        {
            showEvent = show; quitEvent = quit; Application app = new Application(); app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            app.DispatcherUnhandledException += delegate(object s, DispatcherUnhandledExceptionEventArgs e) { Engine.Log("ui error: " + e.Exception); e.Handled = true; }; app.SessionEnding += delegate { exiting = true; };
            tray = new Forms.NotifyIcon(); Forms.ContextMenuStrip menu = new Forms.ContextMenuStrip(); trayOpen = (Forms.ToolStripMenuItem)menu.Items.Add("", null, delegate { ShowWindow(); }); trayFix = (Forms.ToolStripMenuItem)menu.Items.Add("", null, delegate { Engine.RecoverNow(); }); trayPause = (Forms.ToolStripMenuItem)menu.Items.Add("", null, delegate { Engine.SetPaused(!Engine.Paused); });
            menu.Items.Add(new Forms.ToolStripSeparator()); trayExit = (Forms.ToolStripMenuItem)menu.Items.Add("", null, delegate { Exit(); }); TrayWords(); tray.ContextMenuStrip = menu; tray.MouseClick += delegate(object s, Forms.MouseEventArgs e) { if (e.Button == Forms.MouseButtons.Left) ShowWindow(); };
            win.Closing += delegate(object s, CancelEventArgs e) { if (exiting) return; e.Cancel = true; win.Hide(); if (!hintShown) { hintShown = true; tray.ShowBalloonTip(4000, Lang.T("仍在監看", "Still watching"), Lang.T("點一下這個圖示就能再開啟視窗。", "Click this icon to open the window again."), Forms.ToolTipIcon.None); } };
            Microsoft.Win32.SystemEvents.UserPreferenceChanged += delegate { win.Dispatcher.BeginInvoke(new Action(delegate { if (themeKey == "auto" && look.Dark != SystemDark()) SetTheme("auto", false); })); };
            Microsoft.Win32.SystemEvents.SessionSwitch += delegate(object o, Microsoft.Win32.SessionSwitchEventArgs e) { if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionLock) locked = true; else if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionUnlock) locked = false; };
            Engine.Start(); Refresh(); tray.Visible = true; DispatcherTimer t = new DispatcherTimer(); t.Interval = TimeSpan.FromMilliseconds(250); foreach (Meter m in meters) m.Start(); DispatcherTimer fast = new DispatcherTimer(DispatcherPriority.Render); fast.Interval = TimeSpan.FromMilliseconds(40);
            fast.Tick += delegate { bool seen = !locked && win.IsVisible && win.WindowState != WindowState.Minimized; Meter.Enabled = seen; Animate(!seen || look.Glow == 0 || !SystemParameters.ClientAreaAnimation ? 0 : win.IsActive && SystemParameters.PowerLineStatus != PowerLineStatus.Offline ? 2 : 1); if (seen) { Ready(); RefreshLive(); } }; fast.Start();
            t.Tick += delegate { Refresh(); if (quitEvent != null && Engine.CurrentPhase != Phase.Step1 && Engine.CurrentPhase != Phase.Step2 && Engine.CurrentPhase != Phase.Retrying && quitEvent.WaitOne(0)) { Exit(); return; } if (showEvent != null && showEvent.WaitOne(0)) { ShowWindow(); Screen[] l = Engine.Screens; bool all = l.Length == 3; foreach (Screen s in l) all &= s.Active; if (Engine.BothConnected && !all && Engine.CurrentPhase == Phase.Watching) Engine.RecoverNow(); } }; t.Start();
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "--offscreen") >= 0) { win.WindowStartupLocation = WindowStartupLocation.Manual; win.Left = -20000; win.Top = 0; win.ShowInTaskbar = false; win.ShowActivated = false; } // 測試用，不干擾使用者
            win.Show(); app.Run(); return 0;
        }

        // ---------- 預覽：用假資料把介面存成圖片，不接觸系統設定 ----------
        static Screen Make(uint id, string model, int x, int y, int rot, bool connected, bool active) { Screen s = new Screen(); s.Id = id; s.Model = model; s.X = x; s.Y = y; s.W = 1920; s.H = 1080; s.Rot = rot; s.Connected = connected; s.Active = active; return s; }
        static Entry Ev(int ago, string zh, string en, int kind) { Entry e = new Entry(); e.Time = DateTime.Today.AddHours(14).AddSeconds(-ago); e.Zh = zh; e.En = en; e.Kind = kind; return e; }
        static int Preview(string state, string theme, string file)
        {
            bool one = state == "one", step1 = state == "step1", step2 = state == "step2", fail = state == "fail"; Phase p = step1 ? Phase.Step1 : step2 ? Phase.Step2 : state == "paused" ? Phase.Paused : Phase.Watching; Application app = new Application(); app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Screen[] s = { Make(Engine.PANEL, null, 0, 0, 1, true, true), Make(Engine.HUB, one ? null : "ASUS VZ249", 9, -1088, 1, !one, !one && !step1), Make(Engine.NATIVE, "DELL P2419H", -1071, -1920, 2, true, !step1 && !step2 && !fail) };
            List<Entry> e = new List<Entry>(); string goZh = "開始依序啟用畫面。", goEn = "Turning on the displays one by one."; if (step1 || step2) e.Add(Ev(0, goZh, goEn, 2)); if (fail) e.Add(Ev(0, Engine.FailedZh, Engine.FailedEn, 3)); e.Add(Ev(4, "Hub 的螢幕已連接。", "Hub display connected.", 0)); e.Add(Ev(9, "筆電 HDMI 的螢幕已連接。", "Laptop HDMI display connected.", 0));
            e.Add(Ev(700, "三個畫面都已恢復，8.3 秒全亮。", "All three displays recovered in 8.3 s.", 1)); e.Add(Ev(713, goZh, goEn, 2)); e.Add(Ev(1500, "Windows 已自行啟用三個畫面，不需處理。", "Windows turned on all three displays by itself.", 1)); e.Add(Ev(2400, "已記住目前的螢幕排列。", "Display arrangement saved.", 0)); e.Add(Ev(2411, "開始監看。", "Watching started.", 0));
            Engine.Fake(s, p, 0.6, state == "ok" ? DateTime.Now.AddMinutes(-72) : DateTime.MinValue, e.ToArray(), 1, 4); App a = new App(true, theme); a.win.ShowInTaskbar = false; a.win.ShowActivated = false; a.win.WindowStartupLocation = WindowStartupLocation.Manual; a.win.Left = -20000; a.win.Top = 0; for (int i = 0; i < 3; i++) if (s[i].Active) a.meters[i].Fake(59.94 + i * 0.03, i + 3); foreach (Screen q in s) { q.SigW = 1920; q.SigH = 1080; q.PixelMHz = q.Id == Engine.PANEL ? 138.5 : 148.5; } a.rate = 19.6; a.win.Show(); a.Refresh(); a.RefreshLive(); a.win.UpdateLayout(); a.Rebuild(); foreach (Glass q in a.stage.Glass) q.Demo = true; if (a.look.Glow > 0) for (int i = 0; i < 170; i++) a.stage.Step(1 / 60.0); a.line.Frame();
            FrameworkElement root = (FrameworkElement)a.win.FindName("Root"); if (state == "menu") { a.FillThemes(); root = (FrameworkElement)a.themePopup.Child; root.Measure(new Size(400, 600)); root.Arrange(new Rect(root.DesiredSize)); root.UpdateLayout(); } a.win.Dispatcher.Invoke(new Action(delegate { }), DispatcherPriority.ApplicationIdle); RenderTargetBitmap b = new RenderTargetBitmap((int)(root.ActualWidth * 1.5), (int)(root.ActualHeight * 1.5), 144, 144, PixelFormats.Pbgra32); b.Render(root); if (state != "menu") { double z = VisualTreeHelper.GetDpi(a.win).PixelsPerInchX; DrawingVisual v = new DrawingVisual(); using (DrawingContext g = v.RenderOpen()) { foreach (Surface x in new Surface[] { a.stage.View, a.line.View }) if (x.Visibility == Visibility.Visible) { Point q = x.TranslatePoint(new Point(0, 0), root); g.DrawImage(x.Shot(z), new Rect(q, new Size(x.W * 96 / z, x.H * 96 / z))); } } b.Render(v); } // 直接貼圖的區域要另外疊上去
            PngBitmapEncoder png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(b)); using (FileStream f = File.Create(file)) png.Save(f); return 0;
        }

        static void Tell(string s) { MessageBox.Show(s, Title, MessageBoxButton.OK, MessageBoxImage.Information); }

        [STAThread]
        public static int Main(string[] args)
        {
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly; // 顯示模式切換時，避免硬體加速重設造成視窗異常
            string dir = AppDomain.CurrentDomain.BaseDirectory; bool observe = Array.IndexOf(args, "--observe") >= 0;
            settingsPath = System.IO.Path.Combine(dir, "settings.txt"); langKey = Saved("lang", ""); Lang.Set(langKey);
            if ((args.Length == 4 || args.Length == 5) && args[0] == "--preview") { if (args.Length == 5) Lang.Set(args[4]); return Preview(args[1], args[2], args[3]); }
            if (Array.IndexOf(args, "--check") >= 0) { Engine.Init(dir, true); Console.Write(Engine.Check()); return 0; }
            SetCurrentProcessExplicitAppUserModelID("DualDisplayFix.App"); bool created = true; Mutex m = observe ? null : new Mutex(true, MutexName, out created);
            string own = "Local\\DualDisplayFix-" + File.GetLastWriteTimeUtc(Assembly.GetExecutingAssembly().Location).Ticks;
            if (!created)
            {
                EventWaitHandle other; if (EventWaitHandle.TryOpenExisting(own, out other)) { if (EventWaitHandle.TryOpenExisting(ShowName, out other)) other.Set(); return 0; } // 同一版已在執行：叫出它的視窗
                bool free = false; if (EventWaitHandle.TryOpenExisting(QuitName, out other)) { other.Set(); try { free = m.WaitOne(60000); } catch (AbandonedMutexException) { free = true; } } // 較舊的版本在執行：請它結束後接手，恢復途中會等它做完
                if (!free) { if (EventWaitHandle.TryOpenExisting(ShowName, out other)) other.Set(); Tell(Lang.T("舊版工具還在執行。請按舊視窗右下方的「結束程式」，再重新開啟這個程式。", "An older version is still running. Press Exit in its window, then start this program again.")); return 1; }
            }
            try { EventWaitHandle show = observe ? null : new EventWaitHandle(false, EventResetMode.AutoReset, ShowName), quit = observe ? null : new EventWaitHandle(false, EventResetMode.AutoReset, QuitName), stamp = observe ? null : new EventWaitHandle(false, EventResetMode.ManualReset, own); Engine.Init(dir, observe); int rc = new App(observe, Saved("theme", "neon")).Run(show, quit); GC.KeepAlive(m); GC.KeepAlive(stamp); return rc; }
            catch (Exception e) { Engine.Log("fatal: " + e); Tell(Lang.T("程式無法啟動：", "The program could not start: ") + e.Message); return 2; }
        }
    }
}
