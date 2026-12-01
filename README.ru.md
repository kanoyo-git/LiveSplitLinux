<h1> <img src="https://raw.githubusercontent.com/LiveSplit/LiveSplit/master/res/Icon.svg" alt="LiveSplit" height="42" align="top"/> LiveSplit для Linux</h1>

[![GitHub release](https://img.shields.io/github/release/kanoyo-git/LiveSplitLinux.svg)](https://github.com/kanoyo-git/LiveSplitLinux/releases/latest)
[![GitHub license](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
[![Original](https://img.shields.io/badge/based%20on-LiveSplit%201.8.37-2c7be5.svg)](https://github.com/LiveSplit/LiveSplit)

**[English version](README.md)**

Нативный порт **[LiveSplit](https://github.com/LiveSplit/LiveSplit)**, таймера для спидраннеров, под Linux. Без Wine:
код оригинального LiveSplit и его официальные компоненты, собранные под .NET 10, с интерфейсом на
[Avalonia](https://avaloniaui.net/) и автосплиттерами для нативных Linux-игр и для Windows-игр через Proton / Wine.

Это неофициальный порт. LiveSplit создали [его авторы](https://github.com/LiveSplit/LiveSplit/graphs/contributors);
о проблемах Linux-версии пишите [сюда](https://github.com/kanoyo-git/LiveSplitLinux/issues), а не в оригинальный проект.

<p align="center">
  <img src="linux/docs/screenshots/timer.png" alt="LiveSplit для Linux" height="420"/>
  &nbsp;&nbsp;
  <img src="linux/docs/screenshots/menu.png" alt="Меню" height="420"/>
</p>

## Скачать и запустить

1. Скачайте `LiveSplit_<версия>_linux-x64.tar.gz` из [Releases](https://github.com/kanoyo-git/LiveSplitLinux/releases/latest).
2. Распакуйте куда угодно и запустите файл **`LiveSplit`** в папке (двойным щелчком или `./LiveSplit` в терминале).

Как и у оригинала, больше ничего не нужно: одна программа рядом с папкой `Components`, без установки. .NET встроен.

Нужен 64-битный (x86_64) Linux с glibc и рабочим столом X11 или Wayland (на Wayland LiveSplit работает через XWayland).

### Автосплиттеры: чтение памяти игр

В большинстве дистрибутивов (`kernel.yama.ptrace_scope = 1`) одна программа не может читать память другой, а
автосплиттерам это нужно. При первом запуске LiveSplit один раз спросит пароль (обычным окном рабочего стола), чтобы
выдать себе это право. Можно сделать это и самому:

```bash
sudo setcap cap_sys_ptrace=eip ./LiveSplit
```

Повторите после замены файла `LiveSplit` новой версией.

### Глобальные горячие клавиши

Глобальные хоткеи (работающие, пока в фокусе игра) используют то, что есть на вашем рабочем столе, в таком порядке:
портал (`GlobalShortcuts`: KDE Plasma, GNOME, Hyprland), `evdev` (клавиатуры, мыши и геймпады; пользователь должен
быть в группе `input`: `sudo usermod -aG input $USER`, затем перелогиньтесь) и X11. Какие из них работают, видно в
*Settings → Input Backend*.

## Что работает

- **Сплиты и лейауты** в форматах оригинала `.lss` и `.lsl`: файлы из Windows-версии открываются как есть, и обратно.
- **Редактор сплитов, редактор лейаута и настройки**, сравнения, Real Time и Game Time, профили хоткеев.
- **23 официальных компонента**: Title, Splits, Subsplits, Timer, Detailed Timer, Previous Segment, Possible Time Save,
  Sum of Best, Delta, Current Comparison, Comparison Time, Run Prediction, Total Playtime, World Record, Text, Counter,
  Graph, Blank Space, Hotkey Indicator, therun.gg, Video (нужен установленный VLC 3 / `libvlc`) и среды автосплиттеров
  ниже.
- **Автосплиттеры**: ASL-скрипты (`.asl`) и Auto Splitting Runtime (`.wasm`), которые, как в оригинале, скачиваются для
  вашей игры; для нативных Linux-игр и для Windows-игр под Proton / Wine.
- **SourceSplit и BunnySplit** для нативных игр на Source и GoldSrc (Half-Life 2 и моды к нему, Half-Life).
- **Сервер LiveSplit**: TCP, WebSocket и именованный канал `LiveSplit` (Unix-сокет) с
  [командами](https://github.com/LiveSplit/LiveSplit#the-livesplit-server) оригинала.
- **Process & Module Inspector** (меню *Auto-Splitter*): какие процессы и модули игры видит LiveSplit, нативные или Proton.
- **Гонки racetime.gg**: список гонок в меню, окно гонки с чатом, командами и участниками, сравнения гонки; вход через
  браузер. Окно гонки нативное (оригинал показывает страницу racetime.gg в WebView2, которого на Linux нет).
- **speedrun.com**: вкладка *Дополнительно* в редакторе сплитов (регион, платформа, эмулятор, переменные, правила),
  *Связать с забегом на speedrun.com* и *Отправить забег* с вашим ключом API.
- **Поделиться...**: X, Bluesky, Twitch, скриншот, Imgur, Excel и speedrun.com, как в оригинале.
- **Открыть сплиты / макет по URL**, *Редактировать историю*, *Закрыть сплиты*, *Отменить все паузы* и переключатель
  *Глобальные горячие клавиши*.
- Интерфейс на английском и русском.

Нет в Linux-версии: гонок SpeedRunsLive.

<p align="center">
  <img src="linux/docs/screenshots/editor.png" alt="Редактор сплитов" width="640"/>
</p>
<p align="center">
  <img src="linux/docs/screenshots/layout.png" alt="Редактор лейаута" width="420"/>
  &nbsp;
  <img src="linux/docs/screenshots/settings.png" alt="Настройки" width="360"/>
</p>

## Сборка из исходников

Нужны [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) и Rust (`cargo`: для нативного `livesplit-core`
и среды автосплиттеров).

```bash
git clone --recursive https://github.com/kanoyo-git/LiveSplitLinux.git
cd LiveSplitLinux
./linux/scripts/build-linux.sh Release      # сборка для разработки: linux/artifacts/build/release/LiveSplit
./linux/scripts/publish-linux.sh 1.0        # релиз: linux/artifacts/release/LiveSplit/ и .tar.gz
dotnet test linux/test/LiveSplit.Linux.Tests/LiveSplit.Linux.Tests.csproj
```

Вся Linux-часть лежит в [`linux/`](linux) и `LiveSplit.Linux.slnx`; код и компоненты оригинала собираются из своих
папок без изменений, поэтому порт обновляется из оригинала обычным `git merge` (`linux/scripts/merge-upstream.sh`).
Как устроен порт: [LINUX.md](LINUX.md).

## Лицензия

MIT, как у оригинала: [LICENSE](LICENSE). LiveSplit © авторы LiveSplit; лицензии сторонних библиотек — в `Licenses.txt`
рядом с программой.
