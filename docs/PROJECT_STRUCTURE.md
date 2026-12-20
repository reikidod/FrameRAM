# Структура проекта FrameRAM

## Основные каталоги

| Путь | Назначение |
| --- | --- |
| `src/RamTune/` | Основной проект C# / WPF |
| `src/RamTune/Views/` | XAML-окна и страницы интерфейса |
| `src/RamTune/ViewModels/` | Состояние интерфейса и команды |
| `src/RamTune/Services/` | Мониторинг памяти, игры, трей, обновления и системные операции |
| `src/RamTune/Models/` | Модели настроек и данных |
| `src/RamTune/Themes/` | Стили и ресурсы интерфейса |
| `docs/` | Пользовательская и проектная документация |
| `tools/` | Вспомогательные скрипты |
| `.github/workflows/` | CI и автоматическая публикация релизов |

## Сборка

Для разработки требуется Windows x64 и .NET 10 SDK.

```powershell
dotnet restore src\RamTune\RamTune.csproj
dotnet build src\RamTune\RamTune.csproj -c Release
```

Для автономного EXE:

```powershell
dotnet publish src\RamTune\RamTune.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

## Релизы

GitHub Actions запускает Windows-сборку при изменении исходников в `main`. Версия берётся из свойства `Version` в `src/RamTune/RamTune.csproj`. Workflow проверяет EXE, рассчитывает SHA-256 и прикладывает исполняемый файл и контрольную сумму к GitHub Release.
