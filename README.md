# FrameRAM

<div align="center">

**Умное управление оперативной памятью для Windows 10/11**

Игровой memory assistant на C# / WPF: мониторинг RAM, автопилот, подготовка системы к запуску игр и управление фоновыми процессами.

[**Скачать последнюю версию**](https://github.com/reikidod/FrameRAM/releases/latest) · [Исходный код](https://github.com/reikidod/FrameRAM) · [Обратная связь](https://github.com/reikidod/FrameRAM/issues)

![Build](https://img.shields.io/github/actions/workflow/status/reikidod/FrameRAM/release.yml?branch=main&style=flat-square&label=build)
![Latest release](https://img.shields.io/github/v/release/reikidod/FrameRAM?style=flat-square&label=release)
![License](https://img.shields.io/github/license/reikidod/FrameRAM?style=flat-square)

</div>

> FrameRAM не «разгоняет» память и не завершает пользовательские процессы ради красивой цифры. Приложение управляет рабочими наборами и standby-кэшем Windows с защитой игр, активных окон и системных компонентов.

## Интерфейс

![Обзор](docs/screenshots/overview.png)

| Игровой режим | Процессы |
| --- | --- |
| ![Игровой режим](docs/screenshots/games.png) | ![Процессы](docs/screenshots/processes.png) |
| **Настройки** | |
| ![Настройки](docs/screenshots/settings.png) |


## Что умеет

- **Автопилот.** Раз в N секунд (по умолчанию 15) проверяет доступную память. Если она опустилась ниже порога
  (по умолчанию 1,5 ГБ, в игре — не ниже 1,5 ГБ), разгружает фоновые процессы и при необходимости очищает системный кэш (standby).
  Повторно не дёргает систему чаще, чем раз в интервал проверки, а один и тот же процесс — не чаще, чем раз в `max(60, 3 × интервал)` секунд
  и только если его рабочий набор заметно вырос обратно (anti-thrashing).
- **Автоскан игр.** Находит установленные игры по данным Steam, Epic Games, GOG, Riot, Xbox / Game Pass, EA app,
  Ubisoft Connect, Battle.net, реестра Windows (Uninstall), ярлыков меню «Пуск» и типичных папок на дисках.
  Результат кэшируется в `%LOCALAPPDATA%\RamTune\games-cache.json`, ручное добавление `.exe` тоже поддерживается.
- **Игровой буст.** Распознаёт запущенную игру (найденные установленные игры, ручной список, встроенный каталог,
  эвристика по путям `steamapps\common`, `Epic Games`, `GOG Games`, `Riot Games`, `XboxGames` и т. д.),
  при старте игры разгружает фон и очищает standby-кэш. Пока вы в игре, автопилот следит за запасом памяти.
- **Ручные действия.** «Освободить память» (фон от 32 МБ + кэш), «Буст сейчас» (фон от 64 МБ + кэш),
  точечная разгрузка отдельного процесса из списка.
- **Защита от лишнего.** Никогда не разгружает: саму FrameRAM и процессы-родители, критичные системные процессы,
  процессы из `%WINDIR%`, игры, активное окно, процессы из списка исключений, процессы меньше 24 МБ
  и те, к которым нет доступа.
- **Понятный интерфейс.** Четыре страницы (Обзор, Игровой буст, Процессы, Настройки), живой журнал событий,
  уведомления, тёмная тема, собственный заголовок окна.
- **Трей.** Закрытие прячет окно в трей (настраивается), меню значка: открыть, освободить память, буст, автопилот, выход.
- **Автозапуск с Windows.** Через Планировщик заданий (задача «FrameRAM Autopilot») с наивысшими правами:
  при входе в систему FrameRAM стартует сразу в трей, без окна и без запроса UAC.
- **Один экземпляр.** Повторный запуск не создаёт второй экземпляр, а показывает окно уже работающего.

## Честно о памяти

FrameRAM не создаёт новую память и не «ускоряет» компьютер магией:

- разгрузка процесса — это `EmptyWorkingSet`: неиспользуемые страницы рабочего набора вытесняются из физической
  памяти (в список ожидания / файл подкачки). Если программе снова понадобятся данные, Windows вернёт их обратно;
- очистка кэша — `NtSetSystemInformation(SystemMemoryListInformation, ...)`: FrameRAM использует
  `MemoryPurgeLowPriorityStandbyList` (5) в фоновом автопилоте и полный `MemoryPurgeStandbyList` (4) при старте игры,
  ручном действии или при критической нехватке памяти. Windows затем снова наполняет standby-кэш по мере работы — это нормально;
- процессы **не завершаются**: FrameRAM не убивает программы и не закрывает ваши вкладки;
- счётчик «Освобождено» — сумма уменьшения рабочих наборов разгруженных процессов. Реальное изменение
  доступной памяти может отличаться: на него влияют кэш, подкачка и активность самой системы.

На 16 ГБ это помогает, когда память «съедают» браузер, лаунчеры и фоновые приложения перед игрой.
Если самой игре нужно больше памяти, чем есть в системе, оптимизация не поможет — FrameRAM лишь освободит лишнее.

## Тихие автообновления

При запуске FrameRAM в фоне проверяет последний стабильный релиз GitHub Releases. Если доступна новая версия, приложение загружает только официальный asset `FrameRAM.exe`, сверяет SHA-256 с digest, опубликованным GitHub, и запускает скрытый установщик на основе отдельной копии приложения. После завершения основного процесса исполняемый файл заменяется атомарно; если запуск новой версии не удаётся, резервная копия возвращает предыдущий EXE. Окно CMD и отдельный интерфейс установщика не появляются. При сетевой ошибке текущая версия продолжает работать, а проверка повторяется при следующем запуске.

## Запуск

1. Запустите `dist\FrameRAM.exe` (потребуются права администратора — так задумано: без них нельзя разгружать
   чужие процессы и чистить standby-кэш).
2. При первом запуске автопилот уже включён. Настройки по умолчанию: порог 1,5 ГБ, проверка каждые 15 секунд,
   автобуст при запуске игры, очистка кэша, сворачивание в трей.
3. Нажмите «Найти игры» на странице «Игровой буст», чтобы FrameRAM просканировал установленные игры.
4. Хотите, чтобы FrameRAM работал всегда — включите «Запускать вместе с Windows» на странице «Настройки».

Настройки хранятся в `%LOCALAPPDATA%\RamTune\settings.json` и сохраняются автоматически при изменении.
Кэш найденных игр хранится рядом в `games-cache.json`. Там же при сбоях может появиться `error.log`.
Кнопка «Открыть» на странице настроек открывает эту папку.

## Как выбираются процессы для разгрузки

| Режим | Минимальный размер процесса | Кэш (standby) |
| --- | --- | --- |
| Автопилот (обычный режим) | 150 МБ (`BackgroundMinMb`) | low-priority standby, если включена очистка кэша |
| Автопилот в игре | 64 МБ (`GameBackgroundMinMb`) | low-priority standby; полный purge при критической нехватке |
| Автобуст при старте игры | 64 МБ | полный standby purge, если включена очистка кэша |
| Кнопка «Освободить память» | 32 МБ | полный standby purge, если включена очистка кэша |
| Кнопка «Буст сейчас» | 64 МБ | полный standby purge, если включена очистка кэша |
| Кнопка «Разгрузить» у процесса | от 24 МБ | нет |

Автобуст при старте игры срабатывает, только если включены и «Автоматическая разгрузка», и «Автобуст при запуске игры».
Во время игры порог свободной памяти не опускается ниже 1,5 ГБ, даже если в настройках задан меньший.

## Автоскан установленных игр

Сканер ищет игры только по локальным источникам Windows и не отправляет данные в сеть:

| Источник | Что читается |
| --- | --- |
| Steam | `libraryfolders.vcf`, `steamapps/common`, `appmanifest_*.acf` |
| Epic Games | `*.item` манифесты из `EpicGamesLauncher/Data/Manifests` |
| GOG | ключи реестра `GOG.com/Games` (установленный путь и exe) |
| Riot Games | `RiotClientInstalls.json` и папки продуктов |
| Xbox / Game Pass | корни `XboxGames` / `.GamingRoot` |
| EA app | локальные манифесты установки EA Desktop |
| Ubisoft Connect | записи установок Ubisoft Launcher |
| Battle.net | конфигурация лаунчера и папки игр |
| Реестр Windows | `Uninstall` (HKLM/HKCU, 32/64-bit), путь установки и DisplayIcon |
| Меню «Пуск» | ярлыки `.lnk` / `.url`, ведущие на игровые exe |
| Папки на дисках | типичные каталоги (`Games`, `SteamLibrary`, `XboxGames` и т. п.) с фильтрацией лаунчеров/сервисов |

Служебные лаунчеры, апдейтеры, redistributables и отсутствующие exe отфильтровываются.
Если игра не нашлась автоматически, её можно добавить вручную кнопкой «Добавить игру».

## Сравнение с WinMemoryCleaner

FrameRAM ориентирован на игровой автопилот, а не на ручную «чистку всего подряд». Сравнение по областям памяти,
которые использует [WinMemoryCleaner](https://github.com/IgorMundstein/WinMemoryCleaner):

| Область | WinMemoryCleaner | FrameRAM | Почему |
| --- | --- | --- | --- |
| Working Set | да (`EmptyWorkingSet` / `MemoryEmptyWorkingSets`) | да (`EmptyWorkingSet` для фоновых процессов) | Безопасно для обычных пользовательских процессов, не завершает их. |
| Standby list | да (полная очистка) | да (полная очистка при игре/ручном действии/критической нехватке) | Полезно перед игрой, но может выгнать полезный файловый кэш. |
| Low-priority standby list | да | да (фоновый автопилот) | Более щадящий режим для периодической проверки. |
| Modified page list | да | нет | Может спровоцировать лишние записи на диск; не нужно для игровой цели. |
| System file cache | да (`SetSystemFileCacheSize`) | нет | Глобально влияет на файловый кэш системы. |
| Registry cache | да | нет | Системная область с неочевидной пользой для игр. |
| Combined page list | да | нет | Агрессивная очистка; риск выше пользы. |
| Modified file cache / flush buffers | да | нет | `FlushFileBuffers` затрагивает дисковый I/O и не относится к освобождению RAM для игры. |

Дополнительно FrameRAM использует per-process cooldown (и повторную разгрузку только после заметного роста рабочего набора), защиту активного окна/игры/системных процессов, cooldown очистки standby в автопилоте и отдельный игровой порог.

## На чём основана логика

Логика FrameRAM опирается на документацию Windows API и классические работы по управлению памятью:

- Microsoft Learn: [EmptyWorkingSet](https://learn.microsoft.com/windows/win32/api/psapi/nf-psapi-emptyworkingset),
  [SetProcessWorkingSetSizeEx](https://learn.microsoft.com/windows/win32/api/memoryapi/nf-memoryapi-setprocessworkingsetsizeex),
  [GetPerformanceInfo / PERFORMANCE_INFORMATION](https://learn.microsoft.com/windows/win32/api/psapi/nf-psapi-getperformanceinfo).
- WinMemoryCleaner (Igor Mundstein) — практический open-source ориентир по областям памяти Windows и Win32/NT API:
  <https://github.com/IgorMundstein/WinMemoryCleaner>.
- Peter J. Denning. *The Working Set Model for Program Behavior*. Communications of the ACM, 1968.
  DOI: [10.1145/363095.363141](https://doi.org/10.1145/363095.363141).
- Peter J. Denning. *Virtual Memory*. ACM Computing Surveys, 1970.
  DOI: [10.1145/356571.356573](https://doi.org/10.1145/356571.356573).
- L. A. Belady. *A Study of Replacement Algorithms for a Virtual-Storage Computer*. IBM Systems Journal, 1966.
  DOI: [10.1147/sj.52.0078](https://doi.org/10.1147/sj.52.0078).
- Carl A. Waldspurger. *Memory Resource Management in VMware ESX Server*. ACM SIGOPS Operating Systems Review / OSDI-era work, 2002.
  DOI: [10.1145/844128.844146](https://doi.org/10.1145/844128.844146).
- Geunsik Lim, Donghyun Kang, Young Ik Eom. *SWAM: Revisiting Swap and OOMK for Improving Application Responsiveness on Mobile Devices*. MobiCom, 2023.
  DOI: [10.1145/3570361.3592518](https://doi.org/10.1145/3570361.3592518).

Практический вывод для FrameRAM: рабочий набор и standby-кэш можно освобождать точечно, но агрессивная глобальная очистка
не заменяет нехватку физической RAM и может ухудшить отзывчивость из-за повторных загрузок страниц.

## Диагностические режимы

Используются для проверки без влияния на работающую игру и окно приложения:

```powershell
# Нарисовать все 4 страницы в PNG, не показывая окно и ничего не разгружая (режим только для чтения)
dist\FrameRAM.exe --render C:\Temp\ramtune-render

# Самопроверка движка: защита процессов, автозапуск, точечная разгрузка тестового процесса
dist\FrameRAM.exe --selftest C:\Temp\ramtune-selftest.log [путь-к-тестовому.exe] [--purge]

# Автоскан установленных игр (read-only, без сохранения настроек/кэша)
dist\FrameRAM.exe --scangames C:\Temp\ramtune-scangames.log

# Запуск сразу свёрнутым в трей (так стартует задача автозапуска)
dist\FrameRAM.exe --minimized
```

`--render` не запускает автопилот, не трогает задачу автозапуска и не сохраняет настройки/кэш игр.
`--selftest` без `--purge` пропускает очистку standby-кэша, если обнаружена запущенная игра.
`--scangames` показывает найденные игры, источник и существование exe.

## Сборка

Нужен .NET SDK 10 (проект использует `net10.0-windows`, WPF + WinForms только для значка в трее, без NuGet-зависимостей).

```powershell
# Обычная сборка
dotnet build src\RamTune\RamTune.csproj -c Release

# Публикация готового single-file exe в dist\
dotnet publish src\RamTune\RamTune.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o dist
```

Или через скрипт:

```powershell
.\build.ps1                 # Debug-сборка
.\build.ps1 -Configuration Release -Publish   # собрать и опубликовать dist\FrameRAM.exe
.\build.ps1 -Publish -Render C:\Temp\render   # опубликовать и сразу отрендерить страницы в PNG
```

Иконка приложения лежит в `src\RamTune\Assets\app.ico`; пересоздать её можно скриптом:

```powershell
powershell -ExecutionPolicy Bypass -File tools\make-icon.ps1
```

## Структура проекта

```
src\RamTune\
  App.xaml(.cs)              точка входа, single-instance, --minimized, --render, --selftest, --scangames
  app.manifest               requireAdministrator, PerMonitorV2 DPI
  Interop\NativeMethods.cs   P/Invoke: память, процессы, standby list, Toolhelp32, окна
  Models\                    настройки, каталог игр, модели отчётов и форматирование
  Services\
    MemoryEngine.cs          автопилот, игровой буст, ручные операции, точечная разгрузка, cooldown
    ProcessClassifier.cs     категории процессов, определение игр, правила защиты
    SystemInfoService.cs     снимок памяти, перечисление процессов, EmptyWorkingSet, purge standby
    InstalledGamesScanner.cs автоскан установленных игр (Steam/Epic/GOG/Riot/Xbox/EA/Ubisoft/Battle.net/...)
    GamesCacheService.cs     кэш найденных игр (%LOCALAPPDATA%\RamTune\games-cache.json)
    AutoStartService.cs      задача Планировщика «FrameRAM Autopilot»
    SettingsService.cs       %LOCALAPPDATA%\RamTune\settings.json
    TrayIconService.cs       значок и тёмное меню в трее
  ViewModels\                MVVM: MainViewModel, ProcessRowViewModel, команды
  Views\                     MainWindow + 4 страницы (Обзор, Игровой буст, Процессы, Настройки)
  Controls\RingGauge.cs      круговой индикатор заполнения ОЗУ
  Themes\                    тёмные стили и векторные иконки
  UI\                        палитра, конвертеры, загрузка иконок процессов
tools\make-icon.ps1          генерация app.ico
docs\screenshots\            скриншоты интерфейса
dist\FrameRAM.exe             готовый self-contained exe (win-x64)
```
