# MAV-001C Foundation

## Профиль сборки

| Параметр | Значение |
|---|---|
| SDK и runtime | .NET SDK 10.0.404, runtime 10.0.15 |
| Целевые платформы | Core — net10.0. Runtime, CLI и тесты — net10.0-windows. CLI и тестовый процесс — win-x64. |
| Restore | NuGet.org, exact зависимости в Directory.Packages.props и четыре пакета lock-файлов проектов |
| SQLite | Microsoft.Data.Sqlite 10.0.15 + SQLitePCLRaw.bundle_e_sqlite3 3.0.5, загруженная SQLite 3.53.4 |
| Тесты | xUnit.net 3.2.2, адаптер 3.1.5 и Microsoft.NET.Test.Sdk 18.12.0 |
| CI | Windows Server 2025 x64, actions закреплены по commit SHA |

`verify.ps1` использует `dotnet.exe` из `%LOCALAPPDATA%\MAV\dotnet\<версия SDK>`, если такой файл есть, иначе запускает `dotnet` из PATH. Версия берётся из `global.json`. Для локальной копии SDK используйте ZIP Microsoft с проверкой SHA-512 по метаданным выпуска.

[Метаданные официального выпуска .NET 10](https://dotnetcli.blob.core.windows.net/dotnet/release-metadata/10.0/releases.json) · [SQLite WAL](https://sqlite.org/wal.html)

## Лицензии NuGet

Лицензии сверены по метаданным 28 разрешённых NuGet-пакетов. В таблице показаны группы, полный перечень версий находится в `packages.lock.json` проектов.

| Пакеты | Лицензия |
|---|---|
| Microsoft.Data.Sqlite и Microsoft.Data.Sqlite.Core | MIT |
| SQLitePCLRaw bundle, config, core и provider | Apache-2.0 |
| SQLite — нативная библиотека | Public domain, согласно включённому LICENSE.txt |
| Microsoft.NET.Test.Sdk, Microsoft.Testing.*, Microsoft.TestPlatform.*, Microsoft.CodeCoverage и остальные Microsoft.* в тестовом дереве | MIT |
| xUnit.net, анализаторы и адаптер | Apache-2.0 |

[Microsoft.Data.Sqlite](https://www.nuget.org/packages/Microsoft.Data.Sqlite/10.0.15) · [SQLitePCLRaw bundle](https://www.nuget.org/packages/SQLitePCLRaw.bundle_e_sqlite3/3.0.5) · [SQLite](https://sqlite.org/copyright.html) · [xUnit.net](https://www.nuget.org/packages/xunit.v3/3.2.2)

## Локальные свидетельства от 27.11.2026

- Windows 10 Pro 22H2 x64, сборка 19045.6456. Release собран с 0 предупреждений и 0 ошибок. Оба теста Foundation прошли.
- `environment --format json` вернула код 0, процесс X64, .NET 10.0.15, SQLite 3.53.4 и частоту Stopwatch 10 000 000 Гц. Для неизвестной команды подтверждён код 2.
- Две чистые копии исходников в разных временных каталогах прошли locked restore и Release build на одном хосте. SHA-256 совпали для всех 10 собственных артефактов четырёх проектов (DLL, EXE и PDB). Для повтора создайте две копии без bin/obj и сравните артефакты по относительным путям после тех же команд сборки. Это локальное свидетельство T16 для указанных артефактов.
- NuGet audit с транзитивными зависимостями не сообщил об известных уязвимостях из использованного источника на момент проверки.

Статус GitHub Actions и клиентских конфигураций Windows из T12 — NOT TESTED. Проверка Foundation с синтетическими строками SQLite не покрывает полный L1, аварийную долговечность, временную точность или пропускную способность захвата.
