# Dual-display-fix

[繁體中文](README.md) | **English**

Does your laptop screen keep flickering, with no picture on either external monitor, when you use **a USB-C hub's HDMI port** and **the laptop's own HDMI port** at the same time? This small Windows tool detects that situation and turns the three displays on one by one, in an order that works.

It needs no admin rights, installs no drivers and does not modify the registry. The interface is available in English and Traditional Chinese.

![The main window](docs/images/window-en.png)

*Captured on the real setup in `--observe` mode, which never switches displays. All figures are live measurements.*

## Is this your problem?

The tool targets these symptoms:

- Either external monitor works fine on its own.
- With both connected, the laptop screen flickers every few seconds and the external monitors stay blank.
- Unplugging either monitor brings the other one back immediately.

If a single monitor also misbehaves on its own, the cause is more likely the cable, the monitor or the hub itself, and this tool will not help.

It **works around the fault; it does not repair the hub**. The analysis and the full test history are in the [diagnosis report](docs/usb-c-hub-fault-diagnosis.md) (in Traditional Chinese).

## Read this first

**The prebuilt exe will probably do nothing on your computer.** The tool recognises displays by their output IDs, and the IDs of my laptop (a Dell Latitude 3420) are hard-coded. You need to put in your own IDs and rebuild.

You do not need Visual Studio. The compiler that ships with Windows is enough.

## Make it work on your computer

### 1. Get the source

Choose **Code → Download ZIP** at the top of the repository page and extract it, or use `git clone`.

### 2. Find your three output IDs

Connect both external monitors, open PowerShell and run:

```powershell
Get-PnpDevice -Class Monitor -PresentOnly |
  Select-Object FriendlyName, @{ n = 'OutputId'; e = { $_.InstanceId -replace '.*UID', '' } }
```

On my laptop this prints:

```
FriendlyName                  OutputId
------------                  --------
Generic Monitor (VZ249)       8259
Generic Monitor (DELL P2419H) 4145
Integrated Monitor            8388688
```

- If the flicker makes the laptop unusable, connect one monitor at a time and run the command twice.
- The ID belongs to the **port**, not to the monitor. If you move a cable to another port, look the IDs up again.
- If you have two identical monitors, unplug one and run the command again. The one that disappeared is the one you unplugged.

### 3. Put them in the code

Open [`src/Engine.cs`](src/Engine.cs), find this line and replace the numbers:

```csharp
public const uint PANEL = 8388688, HUB = 8259, NATIVE = 4145;
```

| Name | What to enter | Turned on |
|---|---|---|
| `PANEL` | The laptop's built-in display | Always on |
| `HUB` | The output that keeps dropping out, usually the hub or dock | First |
| `NATIVE` | The stable output, usually the laptop's own HDMI port | Last |

If you are not sure which output drops out, start with the hub as `HUB`. If that does not help, swap the `HUB` and `NATIVE` numbers and try again.

### 4. Build the exe

Open PowerShell in the project folder:

```powershell
powershell -ExecutionPolicy Bypass -File .\src\build.ps1
```

It prints `built DualDisplayFix.exe` when it succeeds, and the file appears in the project folder. If the tool is running, press **Exit** first, otherwise the exe cannot be overwritten.

`-ExecutionPolicy Bypass` applies to this one run only. If your company's policy blocks scripts, ask your IT department instead of working around it.

### 5. Check first, then use it

With both monitors connected, run the check. It does not switch any display:

```powershell
.\DualDisplayFix.exe --check | Out-String
```

```
connected: hub=True hdmi=True; active=3
step 1: rc=0
step 2: rc=0 rotation=1 position=-1920,0
```

| Result | Meaning |
|---|---|
| `hub=True hdmi=True` | Both external IDs are right and the monitors are connected |
| `hub=False` or `hdmi=False` | That ID is wrong, or the monitor is not connected |
| `rc=0` for both `step 1` and `step 2` | Windows accepts both configurations; you can use the tool |
| `not available` | A monitor is not connected properly, the built-in display is off, or the displays are not all on the same GPU |
| `rc=` any other number | Windows rejects the configuration; see [Other things you may need to change](#other-things-you-may-need-to-change) |

`rotation` and `position` describe the display that is turned on last. Your values may differ from these.

If everything looks right, start `DualDisplayFix.exe` and press **Recover now** to try it.

The first time it recovers your displays, the tool does not know how they are arranged. It uses a default: the hub monitor above the laptop, the native HDMI monitor to its left, both in landscape. Rearrange them in Windows display settings; the tool remembers the arrangement and uses it from then on.

## Using it

1. Start `DualDisplayFix.exe`.
2. Plug, unplug or power-cycle the external monitors as you like. After the second one is connected, wait about 10–20 seconds.
3. You are done when the window says "All displays are working".

| Action | Effect |
|---|---|
| Close the window (X) | Only hides the window; the tool keeps watching from the notification area |
| Start the exe again | Brings the window back, and recovers at once if a display is off |
| Recover now | Runs the recovery once by hand |
| Pause watching | Use this when you want only the laptop screen; otherwise the tool turns the external displays back on |
| Exit | Stops the tool completely |
| Palette icon, or `T` | Switches the theme: neon, oscilloscope, aurora, dark, light, follow system |
| Palette icon, or `L` | Switches between English and Chinese |

- On first start, the language follows the Windows display language: Chinese on a Chinese system, English on all others. The tool remembers your choice after you switch.
- To change the position or rotation of a display, wait until all three are stable and use Windows display settings. The tool remembers the change.
- The tool does not start with Windows. If you want that, put a shortcut in your Startup folder.

![During recovery](docs/images/recovering-en.png)

*What a recovery looks like. Generated with `--preview` from sample data.*

### Command-line options

| Option | Purpose |
|---|---|
| `--check` | Only checks whether the configuration would work; switches nothing |
| `--observe` | Opens the window in display-only mode; switches nothing and writes no files |
| `--preview <state> <theme> <file.png> [language]` | Renders the interface to an image from sample data. States: `ok` `step1` `step2` `fail` `one` `paused` `menu`. Themes: `neon` `scope` `aurora` `dark` `light`. Languages: `zh` `en` |

## How it works

| | Order | Result |
|---|---|---|
| When the fault occurs | Windows turns on the native HDMI output, then deals with the hub | The hub's video output disappears for about 1.3 seconds, Windows retries, and the cycle repeats about every 4.5 seconds |
| With this tool | Laptop screen + hub only → stable for 4 seconds → add native HDMI | All three displays work |

```
Look for both external monitors every 0.05 s
        │
One has just appeared, and both are connected
        │ wait 0.7 s
All three displays on? ── yes ──> do nothing, keep watching
        │ no
Step 1: turn on only the laptop screen and the hub
        │ apply again if Windows changes it, until there is
        │ no interruption for 4 s
Step 2: leave those two untouched, add native HDMI
        │ watch for 6 s
Success ──> keep watching        Failure ──> retry, up to 3 times
```

Step 2 is the important part: it reuses the current signal settings of the first two displays, so they do not restart.

Displays are switched with the standard Windows functions `QueryDisplayConfig` and `SetDisplayConfig`. The tool deliberately leaves out `SDC_SAVE_TO_DATABASE`, so the configurations it applies are not saved as Windows defaults.

## Other things you may need to change

Everything here is in [`src/Engine.cs`](src/Engine.cs) unless noted otherwise:

| Your situation | What to change |
|---|---|
| External monitors that should not run at 60 Hz | `Put(c.Path, 48, 60); Put(c.Path, 52, 1);` in `Build()`: the numerator and denominator of the refresh rate |
| A hub that takes longer to settle | `SettleSeconds` (step 1, default 4) and `ConfirmSeconds` (step 2, default 6) |
| Too few retries, or retrying for too long | The limits of 45 seconds and 15 attempts in `Recover()`, and the 3 retries in `Loop()` |
| Names in the interface, such as "Hub" and "Laptop HDMI" | Search for them in `Engine.cs` and `App.cs` |
| Adding a third language | The fixed window text is in `Lang.cs`. The rest appears in pairs, as in `Lang.T(chinese, english)` and `Say(chinese, english)` |
| Three or more external monitors | A larger change: `AllOn()`, `Snapshot()`, `Record()`, `Loop()`, and the parts of `App.cs` and `Live.cs` that assume three displays |
| Laptop lid closed, external monitors only | Not supported; `Build()` needs the built-in display to be on |
| Monitors on another GPU, such as a DisplayLink dock | Not supported; `Build()` only handles outputs on the same GPU as the built-in display |

## Files

| File | Contents |
|---|---|
| `src/Engine.cs` | The core: watching, deciding and recovering. **If you only want the function, this is the file to read** |
| `src/App.cs`, `src/MainWindow.xaml` | Window, notification area icon and entry point |
| `src/Lang.cs` | Switching between Chinese and English |
| `src/Live.cs` | Measured refresh rates and the waveform |
| `src/Themes.cs`, `src/Stage.cs`, `src/Surface.cs` | Themes and the animated screen map |
| `src/build.ps1` | Builds the exe |
| `docs/usb-c-hub-fault-diagnosis.md` | The full hub diagnosis (Traditional Chinese) |
| `docs/usb-c-hub-records/` | Raw logs and test programs |

`Engine.cs` does not depend on the window. It only uses the texts from `Lang.cs`, and `Meter.Enabled` (from `Live.cs`) in `Look()`, which sets how often it refreshes. Replace those two to turn it into a console tool or use it in your own program.

The tool creates these files next to the exe. All of them can be deleted:

| File | Contents |
|---|---|
| `layout.txt` | The remembered display arrangement. **Delete it after you change the IDs** |
| `settings.txt` | The selected theme and language |
| `dual-display-fix.log` | Activity log |

## Known limits

- Tested on one computer only: Dell Latitude 3420, Intel Iris Xe, Windows 11.
- An earlier console version recovered the displays twice in real plugging and unplugging, and a test script recovered them once from the flicker loop. The windowed version uses the same recovery logic, but so far it has only been run by hand while the displays were working. **It has not met a real fault yet.**
- Waking from sleep, the lock screen and closing the lid have not been tested.
- If you switch to "PC screen only" with Win+P while the tool is running, it may turn the external displays back on. Press **Pause watching** first.
- It cannot fix other hub faults, such as USB ports that do not respond.

## If the displays end up wrong

1. Press **Exit**.
2. Unplug either external monitor, or press Win+P and choose "PC screen only".
3. If needed, rearrange the displays in Windows display settings.

To remove the tool, exit it and delete the folder.

## License

[MIT](LICENSE). You may use, modify and redistribute it freely, with no warranty.
