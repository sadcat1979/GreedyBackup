# Сторонние компоненты и лицензии

GreedyBackup использует следующие сторонние компоненты. Полные тексты лицензий
поставляются вместе с компонентами (в пакетах NuGet, в файле `License.txt` рядом с
`7za.exe`, в файлах лицензий установщика Inno Setup).

## Внешние программы (не встраиваются в код)

| Компонент | Версия | Лицензия | Использование |
|---|---|---|---|
| 7-Zip (`7za.exe`) | 24.09+ | GNU LGPL 2.1+ (отдельные части — BSD 3-clause / BSD 2-clause; unRAR restriction) | Создание, проверка и распаковка архивов. Запускается как отдельный внешний процесс без модификаций; бинарник не линкуется с GreedyBackup. Текст лицензии — `third_party/7zip/License.txt` (устанавливается в папку службы). |
| Inno Setup | 6.7.3 | Inno Setup License | Только при сборке установщика (`GreedyBackup-Setup-*.exe`). |

## Библиотеки .NET (NuGet)

| Пакет | Версия | Лицензия | Назначение |
|---|---|---|---|
| AlphaVSS | 2.0.3 | Apache-2.0 | VSS-снимки (основной провайдер) |
| Microsoft.Data.Sqlite | 8.0.0 | MIT | База данных SQLite |
| Microsoft.Extensions.Hosting | 8.0.0 | MIT | Хост службы и DI |
| Microsoft.Extensions.Hosting.WindowsServices | 8.0.0 | MIT | Интеграция с Windows SCM |
| Serilog | 4.0.0 | Apache-2.0 | Логирование |
| Serilog.Extensions.Hosting | 8.0.0 | Apache-2.0 | Интеграция Serilog с хостом |
| Serilog.Sinks.Console | 5.0.1 | Apache-2.0 | Вывод логов в консоль (отладочный режим) |
| Serilog.Sinks.EventLog | 4.0.0 | Apache-2.0 | Журнал событий Windows |
| Serilog.Sinks.File | 6.0.0 | Apache-2.0 | Файловые логи с ротацией |
| System.IO.Pipes.AccessControl | 5.0.0 | MIT | ACL именованного канала |
| System.Management | 8.0.0 | MIT | WMI-фолбэк для VSS |
| System.Security.Cryptography.ProtectedData | 8.0.0 | MIT | DPAPI-защита секретов |
| CommunityToolkit.Mvvm | 8.2.2 | MIT | MVVM в WPF-клиенте |

## Только для тестов

| Пакет | Версия | Лицензия |
|---|---|---|
| xunit | 2.6.6 | Apache-2.0 |
| xunit.runner.visualstudio | 2.5.6 | Apache-2.0 |
| Microsoft.NET.Test.Sdk | 17.8.0 | MIT |

## Примечания

- **7-Zip**: GreedyBackup не изменяет и не встраивает код 7-Zip — он только запускает
  `7za.exe` как отдельный процесс. Это разрешено LGPL без раскрытия исходного кода
  GreedyBackup. Вместе с `7za.exe` в папку службы устанавливается неизменённый
  `License.txt`; использование 7-Zip указано в README и в описании установщика.
- **AlphaVSS** распространяется под Apache License 2.0; при использовании VSS
  библиотека `AlphaVSS.Common.dll` (и нативные `AlphaVSS.x64.dll` / `AlphaVSS.x86.dll`
  из пакета, если они присутствуют в каталоге публикации) поставляются без изменений.
- Тексты лицензий MIT и Apache-2.0 доступны в пакетах NuGet
  (`~/.nuget/packages/<пакет>/<версия>/`), а также на https://opensource.org/licenses.
- Установщик Inno Setup распространяется по лицензии Inno Setup License
  (https://jrsoftware.org/files/is/license.txt) и используется только для сборки.
