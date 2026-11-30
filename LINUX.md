# LiveSplit Linux (Native .NET 10 + Avalonia Port)

Нативный порт оригинального **LiveSplit** под Linux (Wayland и X11) с поддержкой автосплиттеров для **нативных Linux-игр (ELF)** и **Windows-игр через Proton / Wine (PE32 WoW64 & PE32+ x64)**, спроектированный для **безконфликтного `git merge` из оригинального репозитория `LiveSplit/LiveSplit`**.

---

## Архитектура и лёгкий merge с апстримом

Весь Linux-слой изолирован в каталоге `linux/` и отдельном решении `LiveSplit.Linux.slnx`.  
**Оригинальные файлы (`LiveSplit.slnx`, `src/*`, `test/*`) и все 27 git-сабмодулей (`components/*`, `lib/*`) не модифицируются вообще.**

- `linux/src/LiveSplit.Linux.Compat` — кроссплатформенный `System.Drawing` на базе **SkiaSharp**, минимальный слой совместимости `System.Windows.Forms` + безопасный MS-NRBF сериализатор `Font`/`Bitmap` (полная совместимость форматов `.lss` и `.lsl` с Windows-версией LiveSplit).
- `linux/src/LiveSplit.Linux.Native` — нативный системный движок Linux:
  - **Чтение/запись памяти**: `process_vm_readv` / `process_vm_writev` с fallback на `/proc/<pid>/mem`, парсер `/proc/<pid>/maps`.
  - **Поиск процессов (Native + Proton/Wine)**: `/proc/<pid>/cmdline`, `/proc/<pid>/exe`, `/proc/<pid>/environ` — корректно находит игры с длинными именами (>15 символов, которые обрезаются в `/proc/pid/comm`), пробелами и `.exe` под Proton/Wine, игнорируя обёртки (`reaper`, `proton`, `winedevice.exe` и т.д.).
  - **Модули (ELF + PE32 / PE32+)**: парсинг ELF32/ELF64 и Windows PE32/PE32+ заголовков прямо из памяти (включая анонимно замапленные Wine/Proton DLL через экспорт-директорию и корректное определение `Is64Bit()` для 32-bit игр под 64-bit WoW64 Proton).
  - **Глобальные хоткеи и геймпады**: комбинированный движок — `xdg-desktop-portal` `GlobalShortcuts` (нативно под Wayland / KDE Plasma / GNOME / Hyprland) + `evdev` (`/dev/input/event*` для клавиатуры, мыши и геймпадов поверх полноэкранных игр) + `X11` (`libX11` `XGrabKey`) + локальные хоткеи окна.
- `linux/src/LiveSplit.Core.Linux` — собирает оригинальный `src/LiveSplit.Core` напрямую под `.NET 10`, подменяя только Windows-специфичные файлы (`WinAPI`, `ProcessExtensions`, `InputHooks`, `ComponentManager`, `SettingsHelper`, `LiveSplitCoreFactory`, `Log`, `CredentialManager`).
- `linux/src/LiveSplit.Components.Linux` — собирает **22 официальных компонента** напрямую из сабмодулей `components/*`, включая:
  - **ASL (`LiveSplit.ScriptableAutoSplit`)** — Roslyn под `.NET 10` + поиск процессов Linux & Proton/Wine.
  - **ASR (`LiveSplit.AutoSplittingRuntime`)** — нативный Rust WASM-рантайм `libasr_capi.so`.
  - Все визуальные компоненты (`Title`, `Splits`, `Subsplits`, `Timer`, `DetailedTimer`, `PreviousSegment`, `PossibleTimeSave`, `SumOfBest`, `Delta`, `CurrentComparison`, `ComparisonTime`, `RunPrediction`, `TotalPlaytime`, `WorldRecord`, `Text`, `Counter`, `Graph`, `BlankSpace`, `HotkeyIndicator`, `TheRun`).
- `linux/src/LiveSplit.Linux.UI` — нативный интерфейс на **Avalonia UI** (Wayland + X11) с SkiaSharp-рендером лейаута (60 FPS), редакторами сплитов/лейаута/настроек, мостом настроек компонентов и встроенным **Process & Module Inspector (Native / Proton)**.

---

## Требования и сборка

### Зависимости
- **.NET 10 SDK** (`dotnet --version` >= 10.0)
- **Rust / Cargo** (для сборки нативных `liblivesplit_core.so` и `libasr_capi.so`)
- Инициализированные сабмодули: `git submodule update --init --recursive`

### Сборка и запуск
```bash
# 1. Полная сборка (Rust .so + .NET 10 + 22 компонента + Avalonia UI)
./linux/scripts/build-linux.sh Release

# 2. Запуск (можно передать -s splits.lss -l layout.lsl -a autosplitter.asl/.wasm)
./linux/artifacts/build/release/LiveSplit

# 3. Запуск всех тестов (апстрим + Linux/Proton/ASL/ASR/Skia)
dotnet test linux/test/LiveSplit.Linux.Tests/LiveSplit.Linux.Tests.csproj

# 4. Релиз, как zip оригинала: один исполняемый LiveSplit (self-contained single-file, .NET внутри)
#    рядом с Components/, и архив linux/artifacts/release/LiveSplit_<версия>_linux-x64.tar.gz
./linux/scripts/publish-linux.sh <версия>
```

В single-file-сборке у сборок нет файлов на диске, поэтому ASL-скрипты компилируются по reference-сборкам .NET из
`Components/asl-ref` (их кладёт туда сборка компонента), а сборки самого LiveSplit берутся из памяти
(`Assembly.TryGetRawMetadata`).

---

## Права Linux для автосплиттеров и глобальных хоткеев

### 1. Чтение памяти игр (`process_vm_readv` / `ptrace_scope`)
На многих дистрибутивах Linux `kernel.yama.ptrace_scope = 1` запрещает чтение памяти сторонних процессов (как нативных, так и Proton-игр) без явного разрешения.

Рекомендуемый способ — выдать capability `CAP_SYS_PTRACE` бинарнику LiveSplit:
```bash
sudo setcap cap_sys_ptrace=eip ./linux/artifacts/build/release/LiveSplit
```
*(Альтернативно, временно для текущей сессии: `sudo sysctl kernel.yama.ptrace_scope=0`.)*

Статус доступа и найденные процессы/модули (ELF & PE) всегда можно проверить прямо в приложении:  
**ПКМ → Auto-Splitter (Linux & Proton) → Process & Module Inspector**.

### 2. Глобальные хоткеи и геймпады на Wayland / X11
- **Wayland (KDE Plasma 6, GNOME, Hyprland)**: работает `xdg-desktop-portal` GlobalShortcuts без доп. прав.
- **Полноэкранные Proton-игры + геймпады (`evdev`)**: чтобы читать `/dev/input/event*` напрямую без `root`, добавьте пользователя в группу `input` и перелогиньтесь:
  ```bash
  sudo usermod -aG input "$USER"
  ```

---

## Обновление из оригинального LiveSplit (Upstream Merge)

Благодаря полной изоляции Linux-порта в `linux/`, слияние изменений из оригинального репозитория выполняется одной командой:

```bash
./linux/scripts/merge-upstream.sh
```

Если в апстриме обновились `lib/livesplit-core` или `components/LiveSplit.AutoSplittingRuntime`:
```bash
REBUILD_NATIVE=1 ./linux/scripts/build-linux.sh Release
```
