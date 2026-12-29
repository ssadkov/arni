# Arni (0.1.16)

Лёгкое приложение для Windows 7 SP1 и новее. Чаты с моделями Arni, агент в папке проекта и установка отдельно для 32- и 64-битной Windows. Нужен .NET Framework 4.8.

## Возможности

- Чаты по папке проекта и потоковый ответ модели. Папку можно привязать к открытому чату через «Без проекта» или панель «Файлы». Левую панель проектов можно растянуть от 10% до 50% ширины окна. По умолчанию сверху проект с самыми свежими чатами, внутри проекта чаты идут по изменению; проекты можно также упорядочить по алфавиту. В каждой папке сначала видно пять чатов, остальные открываются через «Показать ещё…». Чат или проект можно переименовать или отправить в архив правой кнопкой; вернуть архивные записи можно в настройках.
- Копирование ответа целиком и отдельного блока кода. Кнопка на секунду становится галочкой.
- Выделение текста в ответе, в том числе оформленного на нескольких строках, и «Копировать в чат» цитатой.
- Запланировано: список задач, отдельная форма, история запусков, «Проверить в Arni», сводка в Telegram или копия результата в папку. Пока окно закрыто, пропущенный срок даёт один догон; при включённом фоне приложение остаётся в трее.
- Вход через Яндекс или Google в браузере. Сессия хранится только у текущего пользователя Windows.
- Счёт и лимиты аккаунта справа вверху: активный тариф и процент остатка в чипе и карточках (основной лимит, бонус Amazon, окна «5 часов» и «Неделя»), кнопки «Тариф» (`#plan`), «Пополнить», «Расходы» и выход. Звёздочка у суммы отмечает бонус DeepSeek.
- Агент читает и ищет файлы проекта, предлагает правки и выполняет команды после подтверждения. На ответ агент запрашивает до 16000 токенов. Если модель обрезала JSON вызова инструмента, агент один раз повторяет действие; лимит одного хода — 45 минут.
- Чтение PDF прямо в приложении: текст постранично с номерами страниц, до 100 страниц за вызов. Скан без текстового слоя агент не распознаёт.
- Чтение открытой веб-страницы по адресу, в том числе в запуске по расписанию.
- Поиск в интернете. В ответ попадают заголовок, адрес и короткий фрагмент, без открытия страницы.
- Несколько MCP-серверов: адрес и необязательный ключ. Подключение проверяется при добавлении.
- Правила проекта из `AGENTS.md` и навыки: встроенные и свои в `.github/skills`.
- Генерация одного изображения PNG в папку проекта.
- Вложения в чат: выбор файлов, перетаскивание, вставка файла и картинки из буфера.
- Просмотр текста, кода и картинок проекта.
- Диктовка с микрофона на русском, английском и казахском. Запись вставляется в черновик и сама не отправляется.
- Язык интерфейса: русский, английский, казахский.
- Проверка обновлений и установка только по кнопке.
- Журнал диагностики без токенов и ключей. Его можно сохранить в ZIP.

## Features

Lightweight client for Windows 7 SP1 and newer. Arni chats, a project agent, and separate 32-bit and 64-bit installers. Requires .NET Framework 4.8.

- Project chats with streaming model responses. Link a folder to an open chat from “No project” or the Files panel. Drag the left projects panel between 10% and 50% of the window width. By default the project with the newest chats stays on top, chats inside a project follow the last change, and projects can also be sorted alphabetically. Each folder first shows five chats, with “Show more…” for the rest. Right-click a chat or project to rename or archive it; restore archived items in Settings.
- Copy a whole answer, or one code block. The button turns into a check for a moment.
- Select reply text, including formatted text across lines, and “Copy to chat” as a quote.
- Automations: task list, separate form, run history, “Check in Arni”, Telegram summary or a result file copy in a folder. A missed time while the window is closed produces one catch-up run; with background mode on, the app stays in the tray.
- Sign-in with Yandex or Google in the browser. The session stays with the current Windows user.
- Account balance and limits at the top right, with top-up, expenses, prices, and sign-out. An asterisk marks a balance that includes a DeepSeek bonus.
- The agent reads and searches project files, proposes edits, and runs commands after confirmation. An agent turn requests up to 16000 output tokens. If the model cuts off a tool call's JSON, the agent retries that action once. One turn may last up to 45 minutes.
- PDF reading inside the app: text page by page with page numbers, up to 100 pages per call. Scans without a text layer are not recognized.
- Reading a public web page by URL, including in scheduled runs.
- Web search. A result is a title, address, and short snippet. The page itself is not opened.
- Several MCP servers: an address and an optional key. The connection is checked when a server is added.
- Project rules from `AGENTS.md`, plus built-in skills and project skills in `.github/skills`.
- Generation of one PNG image inside the project folder.
- Chat attachments: file picker, drag and drop, and paste of a file or image from the clipboard.
- Preview of project text, code, and images.
- Microphone dictation in Russian, English, and Kazakh. The text is inserted into the draft and is not sent by itself.
- Interface language: Russian, English, and Kazakh.
- Update check, with installation only after the install button.
- A diagnostic log without tokens or keys. It can be saved as a ZIP file.

## Сборка / Build

.NET SDK 8 или новее, пакет .NET Framework 4.8, Windows x64.

```powershell
dotnet test ArniLite.sln -c Release -m:1 -nr:false
dotnet build ArniLite.sln -c Release -m:1 -nr:false
src\ArniLite.App\bin\Release\net48\ArniLite.exe --self-check docs\g0-self-check.txt
```

`ArniLite.Core`, `ArniLite.Api` и `ArniLite.Storage` не обращаются к WPF, реестру, DPAPI и P/Invoke. Запуск процессов, DPAPI и определение системы находятся в `ArniLite.Windows`.

## GitHub Releases

Download the latest stable Windows installer directly from GitHub.
[Windows x64](https://github.com/ssadkov/arni/releases/latest/download/ArniSetup-x64.exe) ·
[Windows x86](https://github.com/ssadkov/arni/releases/latest/download/ArniSetup-x86.exe)

Attach both versioned installers (`ArniSetup-<version>-x64.exe` and
`ArniSetup-<version>-x86.exe`) to the release before publishing it. The
Release download links workflow adds the permanent filenames after a stable
release is published. The links work once the workflow completes. To retry,
rerun the workflow or dispatch it with the release tag under Actions.

