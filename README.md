# TxtConverter

[🇷🇺 Читать на русском](#-txtconverter-ru)

**TxtConverter** is a professional desktop utility designed to quickly and safely prepare project source code for analysis by Neural Networks (LLMs), archiving, or sharing in chats.

The application scans your project folder and creates an optimized single text file that is easy to feed into ChatGPT, Claude, DeepSeek, or Gemini.

**⚡ Now rebuilt with .NET 10 & WPF for maximum performance!**

<!-- Screenshots Side-by-Side -->
<p align="center">
  <img src="docs/screenshot_en.png" width="48%" alt="English Interface" />
  <img src="docs/screenshot_ru.png" width="48%" alt="Russian Interface" />
</p>

---

## 🚀 Why the New Version?
This project is a complete rewrite of the original Java version.
*   **Native Performance:** Built on .NET 10 and WPF.
*   **Single File EXE:** No installation required. Just run and use.
*   **Modern UI:** Dark theme, flat design, responsive interface.

---

## 🔥 Unique Feature: Godot Scene Optimizer
**TxtConverter** features a **unique compression algorithm** specifically designed for **Godot Engine** (`.tscn`, `.tres`, `project.godot`) files.

Standard Godot scene files are very verbose and consume a huge amount of LLM context tokens. Our Godot AST optimizer parses the scene tree and applies semantic optimization:

1.  **Smart Abbreviation & Resource Deduplication:** Maps external resources (`[ext]`), deduplicates repeated sub-resources (`[defs]` with `$D0` handles), and shortens verbose type names (`MeshInstance3D` → `Mesh`, `CollisionShape3D` → `ColShape`).
2.  **Transform3D & Vector Compaction:** Compresses `Vector3(0, 1, 0)` into `[0,1,0]` and decomposes `Transform3D(...)` into concise `pos:[...] rot:[...] scale:[...]` entries.
3.  **Geometry Blob Elision:** Replaces massive `PackedByteArray`, `PackedVector3Array`, and `ArrayMesh._surfaces` payloads with compact size markers (`<Vec3[N]>`, `<Bytes:NB>`).
4.  **Lossless Grouping:** Collapses runs of identical leaf siblings into `@Group(N)` blocks while preserving every node's name and transform.

**Result:** A `.tscn` file that used to take **5000 tokens** can be compressed to **~500 tokens**, while keeping the hierarchy fully understandable for the AI.

---

## 🌍 Multilingual Support
The application fully supports **English** and **Russian** languages.
*   **First Run:** You will be prompted to select your preferred language.
*   **Settings:** You can change the language at any time using the Settings (⚙) menu.
*   **Persistence:** Your choice is saved automatically for future sessions.

---

## ⚡ Key Features

### 🚀 Smart Automation & UX
*   **Drag & Drop:** Simply drag your project folder into the application window to start.
*   **Auto-Detection:** The app automatically analyzes project files (e.g., `package.json`, `pom.xml`, `project.godot`) and selects the correct Preset for you.
*   **Smart Persistence:** The app remembers your last used folder, settings, and window position.

### 🧠 Optimization for LLMs (AI)
*   **Granular Token Compression (Checkbox-driven):**
    *   **Master Switch (`--compress`):** Enable or disable all token compression cleanly.
    *   **Whitespace & Indentation:** Collapses blank lines, folds braces, and normalizes Python/GDScript/YAML indentation.
    *   **Engine Scenes & Configs:** Godot AST & `project.godot` compaction + Unity YAML hierarchy folding.
    *   **Geometry Blob Stripping:** Replaces raw mesh/collision packed arrays with compact size markers.
    *   **JSON Compaction:** Lossless hybrid JSON formatter keeping small primitives/arrays inline.
    *   **Strip Comments & Docstrings (Optional, off by default):** String-aware lexer removes comments and Python docstrings without breaking `#define`, hex colors, or URLs.
*   **Smart Merging:** You can choose which files to include **fully** and which to keep as **stubs**.
    *   *Example:* If a file is found but not selected for merging, the report will contain: `(Stub)`. This gives the AI context about the file's existence without wasting tokens on its content.

### ⚡ Performance & Safety
*   **Turbo Scanning:** Optimized algorithm instantly skips massive ignored folders (like `node_modules`, `.git`, or `Library`).
*   **Non-Destructive:** The app **never** modifies your source files. All results are saved in a separate `_ConvertedToTxt` folder inside your project.

### ⚙️ Flexibility
*   **Presets:** Ready-made settings for:
    *   **Unity Engine** / **Godot Engine**
    *   **Java (Maven/Gradle)**
    *   **Web (TypeScript/React)** / **Web (JavaScript/Legacy)**
    *   **Python**
    *   **C# (.NET / Visual Studio)**
*   **Structure Map:** Optional generation of a `_FileStructure.md` file (Tree or Flat list).
*   **CLI Version:** The same executable is also a full command line interface for automation and CI (see below).

---

## 🖥️ CLI Version (Automation & CI)

`TxtConverter.exe` is **dual-mode**: launch it without arguments and the graphical window opens, pass a command and it runs in the console. Same file, same conversion pipeline, nothing extra to download. A few interactions are intentionally GUI-only (see [docs/CLI.md](docs/CLI.md#intentional-cli-differences)).

```bat
REM Full reference: docs/CLI.md
TxtConverter.exe test                                              REM verify the installation
TxtConverter.exe scan "C:\Projects\MyGame" --stats
TxtConverter.exe convert "C:\Projects\MyGame" --preset "Godot Engine" --compress
TxtConverter.exe convert "C:\Projects\MyGame" --include "scripts/**" --strip-comments --dry-run
TxtConverter.exe update check --open
```

| Command | What it does |
|---|---|
| `convert` | Full pipeline: scan → file selection → txt / merged reports |
| `scan` | List and count the files a conversion would pick up |
| `detect` | Show the auto-detected preset |
| `presets` | `list` / `show` / `save` / `delete` preset definitions |
| `config` | `list` / `get` / `set` / `path` — settings shared with the GUI |
| `update` | Check GitHub for a newer release (`--open` opens the release page) |
| `test` | Self test: builds a sample project and verifies the whole pipeline |

*   **Scriptable selection:** globs (`--include "src/**"`), or path lists (`--include-file`).
*   **Granular compression flags:** toggle per run (`--compress`, `--no-compress`, `--strip-comments`, `--no-strip-geometry-blobs`, ...) or store defaults once (`config set strip-comments on`) — shared with the GUI Conversion Settings.
*   **CI friendly:** `--json` output, progress on stderr, meaningful exit codes, `--quiet`.
*   **Interactive console:** after a command finishes the window stays open (`Press any key to return to
    the command prompt...`); it is skipped automatically for redirected/piped output, `--json` and
    `--quiet`, and can be disabled with `--no-pause`.
*   **Shared settings:** presets, compression flags and custom presets are identical in the GUI and in the CLI.
*   📖 Full documentation: [docs/CLI.md](docs/CLI.md)

---

## 🚀 How to Use

1.  Download `TxtConverter.exe` from Releases.
2.  Run it (No installation needed).
3.  **Drag & Drop** your project folder into the window.
4.  The app will try to **Auto-Detect** the preset.
5.  Click **"Rescan"** (if not triggered automatically).
6.  (Optional) Click **"Select Files..."** to check only the scripts you need in full.
7.  Open **"Conversion Settings"** to toggle compression options (whitespace, scenes, geometry blobs, JSON, comments).
8.  Click the big blue button **"START CONVERSION"**.

---

<br>
<br>

# 🇷🇺 TxtConverter (RU)

## Видеоруководство: https://youtu.be/6TbXI-DpYO8

**TxtConverter** — это профессиональная десктопная утилита для быстрой и безопасной подготовки исходного кода проектов к анализу нейросетями (LLM), архивации или отправке в чаты.

**⚡ Полностью переписанная версия на .NET 10 (WPF)!**

---

## 🔥 Уникальная фишка: Godot Scene Optimizer
В **TxtConverter** встроен **уникальный алгоритм сжатия**, разработанный специально для файлов **Godot Engine** (`.tscn`, `.tres`, `project.godot`).

Файлы сцен Godot обычно очень объемные и быстро "съедают" контекст нейросети. Наш AST-оптимизатор разбирает сцену и применяет семантическую оптимизацию:

1.  **Умные сокращения и дедупликация:** Выносит внешние ресурсы (`[ext]`), дедуплицирует одинаковые подресурсы (`[defs]` со ссылками `$D0`) и сокращает длинные имена типов (`MeshInstance3D` → `Mesh`, `CollisionShape3D` → `ColShape`).
2.  **Сжатие Transform3D и векторов:** Превращает `Vector3(0, 1, 0)` в `[0,1,0]`, а `Transform3D(...)` — в компактные `pos:[...] rot:[...] scale:[...]`.
3.  **Скрытие бинарных и геометрических блобов:** Заменяет огромные `PackedByteArray`, `PackedVector3Array` и `ArrayMesh._surfaces` на маркеры размера (`<Vec3[N]>`, `<Bytes:NB>`).
4.  **Группировка без потери данных:** Сворачивает серии однотипных соседних узлов в блок `@Group(N)` с сохранением имени и позиции каждого узла.

**Результат:** Файл сцены, который занимал **5000 токенов**, сжимается до **~500 токенов**, при этом ИИ прекрасно понимает структуру сцены.

---

## 🚀 В чем отличия от старой версии?
*   **Скорость:** Нативный код .NET работает значительно быстрее.
*   **Портативность:** Один `exe` файл, не требует установки.
*   **Дизайн:** Современная темная тема и удобный интерфейс.

---

## 🔥 Ключевые возможности

### 🚀 Автоматизация
*   **Drag & Drop:** Просто перетащите папку проекта в окно программы.
*   **Авто-определение:** Приложение само находит ключевые файлы (`project.godot`, `pom.xml`, `package.json`) и выставляет нужный пресет.
*   **Сохранение настроек:** Программа запоминает последнюю папку, пресет и галочки настроек.

### 🧠 Оптимизация для LLM (ИИ)
*   **Гибкое сжатие токенов (настраивается чекбоксами):**
    *   **Общий переключатель:** Включение и отключение сжатия токенов.
    *   **Пробелы и отступы:** Удаление лишних пустых строк и компактные отступы для Python/GDScript/YAML.
    *   **Сцены и конфиги движков:** Оптимизатор сцен Godot, `project.godot` и иерархии Unity YAML.
    *   **Сырые массивы геометрии:** Замена `Packed*Array` и меш-буферов на маркеры размера.
    *   **Компактный JSON:** Полноценный безпотерьный форматер JSON.
    *   **Комментарии и докстринги (по желанию, выключено по умолчанию):** Аккуратное удаление комментариев с защитой строковых литералов, `#define` и URL.
*   **Умное слияние:** Выбор файлов, которые нужны **полностью**, и файлов, которые нужны только как **заглушки** (для контекста).

### ⚙️ Пресеты
*   **GameDev:** Unity, Godot.
*   **Web:** TypeScript (Modern), JavaScript (Classic).
*   **Backend:** Java, Python, C# (.NET).

---

## 🖥️ CLI версия (автоматизация и CI)

`TxtConverter.exe` **два в одном**: запустите его без аргументов — откроется окно, добавьте команду — запустится консоль. Тот же файл, тот же конвейер конвертации, ничего дополнительно скачивать не нужно. Несколько взаимодействий намеренно доступны только в окне (см. [docs/CLI.md](docs/CLI.md#intentional-cli-differences)).

```bat
REM Полная справка: docs/CLI.md
TxtConverter.exe test                                              REM проверить установку
TxtConverter.exe scan "C:\Projects\MyGame" --stats
TxtConverter.exe convert "C:\Projects\MyGame" --preset "Godot Engine" --compress
TxtConverter.exe convert "C:\Projects\MyGame" --include "scripts/**" --strip-comments --dry-run
TxtConverter.exe update check --open
```

| Команда | Что делает |
|---|---|
| `convert` | Полный цикл: сканирование → выбор файлов → txt / общий файл |
| `scan` | Показывает список файлов, которые попадут в конвертацию |
| `detect` | Показывает автоматически определённый пресет |
| `presets` | `list` / `show` / `save` / `delete` — работа с пресетами |
| `config` | `list` / `get` / `set` / `path` — настройки, общие с окном программы |
| `update` | Проверка обновлений на GitHub (`--open` открывает страницу релиза) |
| `test` | Самопроверка: создаёт тестовый проект и проверяет весь конвейер |

*   **Выбор файлов в скриптах:** маски (`--include "src/**"`), или список путей (`--include-file`).
*   **Гибкие флаги сжатия:** на каждый запуск (`--compress`, `--no-compress`, `--strip-comments`, `--no-strip-geometry-blobs`, ...) или сохранить один раз (`config set strip-comments on`) — общие с окном программы.
*   **Для CI:** вывод `--json`, прогресс в stderr, понятные коды возврата, `--quiet`.
*   **Общие настройки:** пресеты, параметры сжатия и свои пресеты одинаковы для окна и для консоли.
*   📖 Полная документация: [docs/CLI.md](docs/CLI.md)

---

## 🚀 Как использовать

1.  Скачайте `TxtConverter.exe`.
2.  Запустите (Установка не требуется).
3.  **Перетащите папку** проекта в окно.
4.  Приложение автоматически определит тип проекта.
5.  Нажмите **"Начать конвертацию"**.
6.  Заберите готовый файл в папке `_ConvertedToTxt`.

---

*TxtConverter — Making AI coding easier.*