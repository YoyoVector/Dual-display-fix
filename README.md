# Dual-display-fix

筆電同時接 **USB-C Hub 的 HDMI** 和 **筆電自己的 HDMI** 時，螢幕一直閃、兩台外接螢幕都沒畫面？這個 Windows 小工具會偵測到這種狀況，改用正確的順序把三個畫面依序打開。

不需要管理員權限，不安裝驅動程式，也不修改登錄檔。

> **English:** A small Windows tool that breaks the endless flicker loop when a USB-C hub and the laptop's own HDMI port each drive a monitor. It turns the hub display on first, waits until it is stable, then adds the native HDMI display. No admin rights needed. **The three output IDs are hard-coded for the author's laptop, so you must change them and rebuild.** See [Quick start in English](#quick-start-in-english).

![執行畫面](docs/images/window.png)

*實機畫面，以不切換畫面的 `--observe` 模式擷取，數字都是實測值。*

## 你的情況符合嗎

這個工具針對的是以下症狀：

- 只接其中一台外接螢幕時，一切正常。
- 兩台都接上後，筆電螢幕每隔幾秒閃一次，外接螢幕沒有畫面。
- 拔掉任何一台，另一台馬上恢復。

如果單獨接一台也不正常，問題多半在線材、螢幕或 Hub 本身，這個工具幫不上忙。

它是**避開故障，不是修好 Hub**。原因分析和完整測試過程在[診斷紀錄](docs/usb-c-hub-fault-diagnosis.md)。

## 使用前一定要知道

**直接下載執行檔，在你的電腦上很可能沒有作用。** 程式靠「輸出編號」辨認螢幕，目前寫死的是我這台筆電（Dell Latitude 3420）的編號。你需要換成自己的編號，再重新產生執行檔。

這不需要安裝 Visual Studio，用 Windows 內建的編譯器就能完成。

## 改成你的電腦能用

### 1. 下載原始碼

按這個頁面上方的 **Code → Download ZIP** 並解壓縮，或用 `git clone`。

### 2. 查出你的三個輸出編號

把兩台外接螢幕都接上，開啟 PowerShell 執行：

```powershell
Get-PnpDevice -Class Monitor -PresentOnly |
  Select-Object FriendlyName, @{ n = 'OutputId'; e = { $_.InstanceId -replace '.*UID', '' } }
```

我的電腦會顯示：

```
FriendlyName                  OutputId
------------                  --------
Generic Monitor (VZ249)       8259
Generic Monitor (DELL P2419H) 4145
Integrated Monitor            8388688
```

- 如果閃爍讓你無法操作，就一次只接一台，分兩次查。
- 編號跟著**接孔**走，不是跟著螢幕。之後換孔就要重查。
- 兩台螢幕同型號、分不出來時，拔掉一台再查一次，消失的就是它。

### 3. 填進程式

打開 [`src/Engine.cs`](src/Engine.cs)，找到這一行並換成你的編號：

```csharp
public const uint PANEL = 8388688, HUB = 8259, NATIVE = 4145;
```

| 名稱 | 填什麼 | 啟用順序 |
|---|---|---|
| `PANEL` | 筆電內建螢幕 | 一直開著 |
| `HUB` | 會反覆斷線的那一路，通常是 Hub 或擴充座 | 先開 |
| `NATIVE` | 穩定的那一路，通常是筆電自己的 HDMI | 最後開 |

不確定哪一路會斷線，就先照「Hub 填 `HUB`」試。沒有改善時，把 `HUB` 和 `NATIVE` 的編號對調再試一次。

### 4. 產生執行檔

在專案資料夾開啟 PowerShell：

```powershell
powershell -ExecutionPolicy Bypass -File .\src\build.ps1
```

成功時會顯示 `built DualDisplayFix.exe`，檔案就在專案資料夾裡。如果工具正在執行，要先按「結束程式」，否則檔案無法覆寫。

`-ExecutionPolicy Bypass` 只對這一次執行有效。如果公司政策禁止執行指令碼，請找 IT 協助，不要硬繞。

### 5. 先檢查，再使用

兩台螢幕都接著，先執行不會切換畫面的檢查：

```powershell
.\DualDisplayFix.exe --check | Out-String
```

```
connected: hub=True hdmi=True; active=3
step 1: rc=0
step 2: rc=0 rotation=1 position=-1920,0
```

| 結果 | 意思 |
|---|---|
| `hub=True hdmi=True` | 兩個外接編號都填對了，而且螢幕有接上 |
| `hub=False` 或 `hdmi=False` | 編號不對，或那台螢幕沒有接上 |
| `step 1`、`step 2` 都是 `rc=0` | Windows 接受這兩組設定，可以使用 |
| `not available` | 螢幕沒接好、內建螢幕沒開，或三個畫面不在同一張顯示卡上 |
| `rc=` 其他數字 | Windows 拒絕這組設定，見下方「其他可能要調整的地方」 |

`rotation` 和 `position` 是最後啟用那台螢幕的方向與位置，數字和這裡不同是正常的。

都沒問題後，直接開啟 `DualDisplayFix.exe`，按「立即恢復」試一次。

第一次恢復時，工具還不知道你的螢幕怎麼擺，會先用預設排列：Hub 的螢幕在筆電上方，筆電 HDMI 的螢幕在左邊，都是橫向。到 Windows 顯示設定調整好之後，工具會記住，下次就會照你的排列。

## 使用方式

1. 開啟 `DualDisplayFix.exe`。
2. 之後可以任意插拔或開關兩台外接螢幕。第二台接上後，等約 10–20 秒。
3. 顯示「三個畫面都正常」就完成了。

| 操作 | 效果 |
|---|---|
| 按 X | 只關閉視窗，程式留在右下角繼續監看 |
| 再開一次程式 | 叫出視窗；當時若有畫面沒啟用，會立即恢復 |
| 立即恢復 | 手動執行一次恢復流程 |
| 暫停監看 | 想只用筆電螢幕時使用，否則工具會把外接螢幕打開 |
| 結束程式 | 完全停止 |
| 調色盤圖示，或按 `T` | 切換主題：霓虹、示波器、極光、深色、淺色、跟隨系統 |

- 要調整螢幕位置或旋轉方向，等三個畫面都穩定後，到 Windows 顯示設定修改。工具會自動記住。
- 工具不會隨開機啟動。需要的話，請自行把捷徑放進「啟動」資料夾。

![恢復過程](docs/images/recovering.png)

*恢復過程的示意圖，由 `--preview` 產生，內容是範例資料。*

### 命令列選項

| 選項 | 用途 |
|---|---|
| `--check` | 只檢查設定是否可行，不切換畫面 |
| `--observe` | 開啟視窗但只顯示狀態，不切換畫面，也不寫入檔案 |
| `--preview <狀態> <主題> <檔名.png>` | 用範例資料產生介面圖片。狀態：`ok` `step1` `step2` `fail` `one` `paused` `menu`；主題：`neon` `scope` `aurora` `dark` `light` |

## 運作原理

| | 啟用順序 | 結果 |
|---|---|---|
| 故障時 | Windows 先開筆電 HDMI，再處理 Hub | Hub 的影像消失約 1.3 秒，Windows 重試，約每 4.5 秒循環一次 |
| 這個工具 | 只開「筆電螢幕＋Hub」→ 穩定 4 秒 → 加開筆電 HDMI | 三個畫面都能使用 |

```
每 0.05 秒查看兩台外接螢幕是否存在
        │
有螢幕剛出現，而且兩台都已連接
        │ 等 0.7 秒
三個畫面都已啟用？── 是 ──> 不處理，繼續監看
        │ 否
步驟 1：只啟用「筆電螢幕＋Hub」
        │ 被 Windows 改掉就重新套用，直到連續 4 秒沒有中斷
步驟 2：保持前兩個畫面不變，加開筆電 HDMI
        │ 觀察 6 秒
成功 ──> 繼續監看        失敗 ──> 重試，最多 3 次
```

關鍵在步驟 2：沿用前兩個畫面目前的訊號設定，不讓它們重新啟動。

切換畫面用的是 Windows 內建的 `QueryDisplayConfig` 和 `SetDisplayConfig`，而且刻意不使用 `SDC_SAVE_TO_DATABASE`，所以工具套用的設定不會存成 Windows 的預設值。

## 其他可能要調整的地方

以下都在 [`src/Engine.cs`](src/Engine.cs)，除非另外註明：

| 你的情況 | 要改哪裡 |
|---|---|
| 外接螢幕要用 60Hz 以外的更新率 | `Build()` 裡的 `Put(c.Path, 48, 60); Put(c.Path, 52, 1);`，分別是更新率的分子與分母 |
| Hub 需要更久才會穩定 | `SettleSeconds`（步驟 1，預設 4 秒）、`ConfirmSeconds`（步驟 2，預設 6 秒） |
| 重試太少或太久 | `Recover()` 裡的 45 秒與 15 次上限，`Loop()` 裡的 3 次重試 |
| 介面上的名稱，例如「Hub」「筆電 HDMI」 | 在 `Engine.cs` 和 `App.cs` 搜尋這些文字 |
| 改成其他語言 | 文字在 `Engine.cs`、`App.cs`、`Themes.cs`、`MainWindow.xaml` |
| 三台以上的外接螢幕 | 要改的地方較多：`AllOn()`、`Snapshot()`、`Record()`、`Loop()`，以及 `App.cs`、`Live.cs` 中固定為三個畫面的部分 |
| 闔上筆電只用外接螢幕 | 目前不支援，`Build()` 需要內建螢幕開著 |
| 螢幕接在另一張顯示卡，例如 DisplayLink 擴充座 | 目前不支援，`Build()` 只處理和內建螢幕同一張顯示卡的輸出 |

## 檔案說明

| 檔案 | 內容 |
|---|---|
| `src/Engine.cs` | 核心邏輯：監看、判斷與恢復。**只想要功能的話，看這個就夠** |
| `src/App.cs`、`src/MainWindow.xaml` | 視窗、右下角圖示與程式進入點 |
| `src/Live.cs` | 實測更新率與波形 |
| `src/Themes.cs`、`src/Stage.cs`、`src/Surface.cs` | 主題與螢幕排列圖的動畫 |
| `src/build.ps1` | 產生執行檔 |
| `docs/usb-c-hub-fault-diagnosis.md` | Hub 的完整診斷紀錄 |
| `docs/usb-c-hub-records/` | 測試時的原始紀錄與測試程式 |

`Engine.cs` 不依賴介面，只在 `Look()` 用到 `Live.cs` 的 `Meter.Enabled` 來決定更新頻率。要拿去做命令列版或接到自己的程式，把那一處改掉即可。

程式執行後會在旁邊產生這些檔案，都可以刪除：

| 檔案 | 內容 |
|---|---|
| `layout.txt` | 記住的螢幕排列。**換了編號後請刪掉它** |
| `settings.txt` | 選擇的主題 |
| `dual-display-fix.log` | 執行紀錄 |

## 已知限制

- 只在一台電腦上測試過：Dell Latitude 3420、Intel Iris Xe、Windows 11。
- 早期的命令列版在實際插拔時恢復過 2 次，測試腳本也從閃爍循環中恢復過 1 次。視窗版的恢復邏輯相同，但目前只在畫面正常時手動執行過，**還沒有遇到真正的故障**。
- 睡眠喚醒、鎖定畫面和闔上筆電都還沒測試。
- 執行中按 Win+P 改成「僅電腦螢幕」時，工具可能會把外接螢幕重新打開。請先按「暫停監看」。
- 無法解決 Hub 的其他故障，例如 USB 接孔沒反應。

## 畫面不對時怎麼復原

1. 按「結束程式」。
2. 拔掉任一條外接螢幕線，或按 Win+P 選「僅電腦螢幕」。
3. 需要的話，到 Windows 顯示設定重新排列。

移除工具時，結束程式後刪除整個資料夾即可。

## Quick start in English

1. Download the source (**Code → Download ZIP**).
2. With both external monitors connected, list your output IDs in PowerShell. If the flicker makes that impossible, connect one monitor at a time:
   ```powershell
   Get-PnpDevice -Class Monitor -PresentOnly |
     Select-Object FriendlyName, @{ n = 'OutputId'; e = { $_.InstanceId -replace '.*UID', '' } }
   ```
3. Put them in `src/Engine.cs`: `PANEL` is the built-in display, `HUB` is the output that keeps dropping out (enabled first), `NATIVE` is the stable one (enabled last).
4. Build with the compiler that ships with Windows:
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\src\build.ps1
   ```
5. Run `.\DualDisplayFix.exe --check | Out-String`. It validates the setup without switching anything. You want `hub=True hdmi=True` and `rc=0` for both steps.
6. Run `DualDisplayFix.exe`. The interface is in Traditional Chinese. The first recovery uses a default arrangement (hub display above the laptop, native display to the left). Rearrange the displays in Windows settings and the tool remembers it.

Current limits: exactly three displays, all on the same GPU, laptop lid open, 60 Hz on newly enabled displays. Tested on one laptop only. The windowed version has not yet met a real fault. The earlier console version, which uses the same recovery logic, recovered twice in real use.

## 授權

[MIT](LICENSE)。可以自由使用、修改與散布，不提供任何保證。
