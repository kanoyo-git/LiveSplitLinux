<h1> <img src="https://raw.githubusercontent.com/LiveSplit/LiveSplit/master/res/Icon.svg" alt="LiveSplit" height="42" align="top"/> LiveSplit for Linux</h1>

[![GitHub release](https://img.shields.io/github/release/kanoyo-git/LiveSplitLinux.svg)](https://github.com/kanoyo-git/LiveSplitLinux/releases/latest)
[![GitHub license](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
[![Original](https://img.shields.io/badge/based%20on-LiveSplit%201.8.37-2c7be5.svg)](https://github.com/LiveSplit/LiveSplit)

**[Русская версия](README.ru.md)**

A native Linux port of **[LiveSplit](https://github.com/LiveSplit/LiveSplit)**, the timer program for speedrunners.
No Wine: the original LiveSplit code and its official components, built for .NET 10 with an [Avalonia](https://avaloniaui.net/)
interface, with auto splitters for native Linux games and for Windows games running through Proton / Wine.

This is an unofficial port. All credit for LiveSplit goes to [its authors](https://github.com/LiveSplit/LiveSplit/graphs/contributors);
please report problems of the Linux version [here](https://github.com/kanoyo-git/LiveSplitLinux/issues), not to the original project.

<p align="center">
  <img src="linux/docs/screenshots/timer.png" alt="LiveSplit for Linux" height="420"/>
  &nbsp;&nbsp;
  <img src="linux/docs/screenshots/menu.png" alt="Menu" height="420"/>
</p>

## Download and run

1. Download `LiveSplit_<version>_linux-x64.tar.gz` from [Releases](https://github.com/kanoyo-git/LiveSplitLinux/releases/latest).
2. Extract it anywhere and start the **`LiveSplit`** file in the folder (double-click it, or `./LiveSplit` in a terminal).

As with the original, that is all: one program next to its `Components` folder, nothing to install. .NET is built in.

You need a 64-bit (x86_64) Linux with glibc and an X11 or Wayland desktop (on Wayland LiveSplit runs through XWayland).

### Auto splitters: reading game memory

Most distributions (`kernel.yama.ptrace_scope = 1`) do not let one program read another one's memory, which auto
splitters need. On its first start LiveSplit asks for your password once (the desktop's own dialog) to give itself
that right; you can also do it yourself:

```bash
sudo setcap cap_sys_ptrace=eip ./LiveSplit
```

Do it again after you replace the `LiveSplit` file with a new version.

### Global hotkeys

Global hotkeys (hotkeys that work while the game has focus) use, in this order, what your desktop offers:
the desktop portal (`GlobalShortcuts`: KDE Plasma, GNOME, Hyprland), `evdev` (keyboards, mice and gamepads; your user
must be in the `input` group: `sudo usermod -aG input $USER`, then log in again) and X11. *Settings → Input Backend*
shows which ones are active.

## What works

- **Splits and layouts** in the original's `.lss` and `.lsl` formats: files from Windows LiveSplit open as they are and back.
- **Splits Editor, Layout Editor and Settings**, comparisons, Real Time and Game Time, hotkey profiles.
- **23 official components**: Title, Splits, Subsplits, Timer, Detailed Timer, Previous Segment, Possible Time Save,
  Sum of Best, Delta, Current Comparison, Comparison Time, Run Prediction, Total Playtime, World Record, Text, Counter,
  Graph, Blank Space, Hotkey Indicator, therun.gg, Video (needs VLC 3 / `libvlc` installed), and the auto splitting
  runtimes below.
- **Auto splitters**: ASL scripts (`.asl`) and the Auto Splitting Runtime (`.wasm`), downloaded for your game as in the
  original; for native Linux games and Windows games under Proton / Wine.
- **SourceSplit and BunnySplit** for native Source and GoldSrc games (Half-Life 2 and its mods, Half-Life).
- **The LiveSplit Server**: TCP, WebSocket and the `LiveSplit` named pipe (a Unix socket), with the original's
  [commands](https://github.com/LiveSplit/LiveSplit#the-livesplit-server).
- **Process & Module Inspector** (*Auto-Splitter* menu): which game processes and modules LiveSplit sees, native or Proton.
- **racetime.gg races**: the race list in the menu, the race window with the chat, commands and entrants, the race
  comparisons; you log in through your browser. The race window is native (the original shows racetime.gg's page in
  WebView2, which Linux does not have).
- **speedrun.com**: the *Additional Info* tab of the Splits Editor (region, platform, emulator, variables, rules),
  *Associate with Speedrun.com*, and *Submit Run* with your API key.
- **Share...**: X, Bluesky, Twitch, a screenshot, Imgur, Excel and speedrun.com, as in the original.
- **Open Splits / Open Layout From URL**, *Edit History*, *Close Splits*, *Undo All Pauses* and the *Global Hotkeys* toggle.
- English and Russian interface.

Not in the Linux version: SpeedRunsLive races.

<p align="center">
  <img src="linux/docs/screenshots/editor.png" alt="Splits Editor" width="640"/>
</p>
<p align="center">
  <img src="linux/docs/screenshots/layout.png" alt="Layout Editor" width="420"/>
  &nbsp;
  <img src="linux/docs/screenshots/settings.png" alt="Settings" width="360"/>
</p>

## Building from source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and Rust (`cargo`, for LiveSplit's native
`livesplit-core` and the auto splitting runtime).

```bash
git clone --recursive https://github.com/kanoyo-git/LiveSplitLinux.git
cd LiveSplitLinux
./linux/scripts/build-linux.sh Release      # development build: linux/artifacts/build/release/LiveSplit
./linux/scripts/publish-linux.sh 1.0        # release: linux/artifacts/release/LiveSplit/ and a .tar.gz
dotnet test linux/test/LiveSplit.Linux.Tests/LiveSplit.Linux.Tests.csproj
```

The whole Linux part lives in [`linux/`](linux) and `LiveSplit.Linux.slnx`; the original's code and components are
built from their own folders unchanged, so the port follows the original with an ordinary `git merge`
(`linux/scripts/merge-upstream.sh`). How the port is put together: [LINUX.md](LINUX.md).

## License

MIT, as the original: [LICENSE](LICENSE). LiveSplit is © the LiveSplit authors; third-party licenses are in
`Licenses.txt` next to the program.
