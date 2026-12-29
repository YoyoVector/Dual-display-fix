// 雙螢幕自動恢復：介面語言（繁體中文、英文）
// 加入其他語言時：視窗的固定文字在下面的 Fixed，其他文字在 Lang.T(中文, 英文)、Say(中文, 英文) 等成對出現的地方。
using System.Globalization;
using System.Windows;

namespace DualDisplay
{
    public static class Lang
    {
        static volatile bool en;
        public static bool En { get { return en; } }
        public static string T(string zh, string english) { return en ? english : zh; }

        // key 為 zh 或 en；其他值代表使用者還沒選過，依 Windows 的顯示語言決定
        public static void Set(string key) { en = key == "en" || (key != "zh" && CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "zh"); }

        // MainWindow.xaml 使用的固定文字
        static readonly string[,] Fixed =
        {
            { "TxTitle", "雙螢幕自動恢復", "Dual Display Fix" },
            { "TxLook", "切換主題（T）或語言（L）", "Theme (T) and language (L)" },
            { "TxMin", "最小化", "Minimize" },
            { "TxClose", "關閉視窗，繼續在右下角監看", "Close the window and keep watching from the tray" },
            { "TxMap", "螢幕排列圖", "Display arrangement" },
            { "TxFix", "立即恢復", "Recover now" },
            { "TxRecent", "最近動態", "Recent activity" },
            { "TxExit", "結束程式", "Exit" },
            { "TxTray", "關閉視窗後，會在右下角繼續監看。", "Closing the window keeps the tool in the tray." },
            { "TxLive", "即時訊號", "Live signal" },
            { "TxRate", "實測更新率", "Measured rate" },
            { "TxFrames", "累計畫面", "Frames" },
            { "TxSignal", "輸出訊號", "Output signal" },
            { "TxWave", "畫面為最近 60 秒，每格 10 秒。線的高低是連線狀態；使用中的抖動是畫面到達時間的實測偏差（上下限 1 毫秒，包含程式本身的量測誤差）。", "The last 60 seconds, 10 seconds per division. The height of a line shows the connection state. The jitter of a display in use is the measured deviation of frame arrival times (limited to 1 ms, including this program's own measurement error)." }
        };
        public static void Apply(ResourceDictionary r) { for (int i = 0; i < Fixed.GetLength(0); i++) r[Fixed[i, 0]] = Fixed[i, en ? 2 : 1]; }
    }
}
