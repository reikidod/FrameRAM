<div align="center">

<img src="docs/assets/frameram-banner.svg" alt="FrameRAM" width="100%">

### Лёгкий помощник для контроля оперативной памяти Windows

[![Последний релиз](https://img.shields.io/github/v/release/reikidod/FrameRAM?style=for-the-badge&color=4f8cff&label=release)](https://github.com/reikidod/FrameRAM/releases/latest)
[![Сборка](https://img.shields.io/github/actions/workflow/status/reikidod/FrameRAM/release.yml?branch=main&style=for-the-badge&label=build)](https://github.com/reikidod/FrameRAM/actions/workflows/release.yml)
[![Лицензия](https://img.shields.io/github/license/reikidod/FrameRAM?style=for-the-badge)](LICENSE)

[Скачать](https://github.com/reikidod/FrameRAM/releases/latest) · [Инструкция](docs/USER_GUIDE.md) · [Сообщить об ошибке](https://github.com/reikidod/FrameRAM/issues/new/choose) · [Предложить идею](https://github.com/reikidod/FrameRAM/issues/new/choose)

</div>

---

## О проекте

**FrameRAM** — Windows-приложение на C# / WPF, которое показывает использование оперативной памяти, помогает освободить часть ресурсов фоновых приложений и подготовить систему к запуску игр.

Проект рассчитан на пользователей, которым нужен понятный инструмент без набора непонятных системных переключателей. Основные действия доступны из главного окна и системного трея.

> FrameRAM не увеличивает физический объём RAM и не гарантирует прирост FPS. Эффект зависит от конфигурации компьютера, запущенных программ и текущей нагрузки.

## Возможности

<table>
<tr>
<td width="50%" valign="top">

### Мониторинг памяти
Показывает использование, доступный объём и системный кэш оперативной памяти.

### Автоматическая помощь
Следит за запасом памяти и запускает выбранные действия при достижении заданного порога.

### Подготовка к играм
Находит установленные игры и помогает подготовить память при запуске.

</td>
<td width="50%" valign="top">

### Контроль приложений
Показывает, какие программы используют память, с защитой важных системных компонентов.

### Системный трей
Быстрые действия и состояние программы доступны рядом с часами Windows.

### Обновления
Проверка новых версий через GitHub Releases с проверкой SHA-256 перед установкой.

</td>
</tr>
</table>

## Скриншоты

<div align="center">

**Главная панель**

<img src="docs/screenshots/overview.png" alt="Главная панель FrameRAM" width="88%">

**Разделы программы**

<img src="docs/screenshots/games.png" alt="Подготовка к играм" width="43%">
<img src="docs/screenshots/processes.png" alt="Запущенные приложения" width="43%">

<img src="docs/screenshots/settings.png" alt="Настройки FrameRAM" width="88%">

</div>

## Быстрый старт

1. Откройте [страницу последнего релиза](https://github.com/reikidod/FrameRAM/releases/latest).
2. Скачайте **FrameRAM.exe** из раздела Assets.
3. Запустите файл. Если Windows запросит подтверждение прав администратора, разрешите запуск: они нужны некоторым операциям управления памятью.
4. На главной странице включите автоматический режим или выполните действие вручную.
5. Для подготовки к играм откройте соответствующий раздел и нажмите **«Найти игры»**.

Установка не требуется — приложение распространяется одним EXE-файлом. Пользовательские настройки сохраняются локально.

Подробная инструкция: **[docs/USER_GUIDE.md](docs/USER_GUIDE.md)**.

## Безопасность и ограничения

- Обычная оптимизация не завершает пользовательские приложения принудительно.
- Системные процессы, активная игра и важные компоненты Windows защищены.
- Очистка системного кэша может привести к повторной загрузке данных приложениями.
- Экстремальный режим — отдельная функция, которая может попросить выбранные приложения закрыться. Перед использованием сохраните документы и работу.
- Программа не заменяет установку дополнительной оперативной памяти, если её физически не хватает.

## Технологии

| Компонент | Использование |
| --- | --- |
| C# / .NET 10 | Основная логика приложения |
| WPF / XAML | Интерфейс Windows |
| Windows API | Получение сведений и управление памятью |
| GitHub Actions | Сборка и публикация релизов |
| GitHub Releases | Распространение приложения и обновления |

## Сборка из исходного кода

Требования: Windows x64 и .NET 10 SDK.

```powershell
dotnet restore src\RamTune\RamTune.csproj
dotnet build src\RamTune\RamTune.csproj -c Release
```

Сборка автономного EXE:

```powershell
dotnet publish src\RamTune\RamTune.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

Релизы для Windows x64 автоматически собираются GitHub Actions при обновлении исходного кода в `main`. Версия задаётся в `src/RamTune/RamTune.csproj`.

## Структура репозитория

- `src/RamTune/` — исходный код WPF-приложения.
- `docs/` — пользовательская документация и изображения.
- `tools/` — вспомогательные скрипты проекта.
- `.github/workflows/` — автоматическая сборка и публикация релизов.
- `build.ps1` — локальный сценарий сборки.

Подробнее: **[docs/PROJECT_STRUCTURE.md](docs/PROJECT_STRUCTURE.md)**.

## Участие в проекте

Нашли ошибку или хотите предложить улучшение? Создайте [issue](https://github.com/reikidod/FrameRAM/issues/new/choose). Перед отправкой проверьте, нет ли уже похожего обращения.

Правила и рекомендации для разработчиков находятся в [CONTRIBUTING.md](CONTRIBUTING.md). Сообщения о проблемах безопасности отправляйте по инструкции в [SECURITY.md](SECURITY.md).

## Лицензия

Проект распространяется на условиях лицензии, указанной в [LICENSE](LICENSE).
