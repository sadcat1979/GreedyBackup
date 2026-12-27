# GreedyBackup

Резервное копирование файлов и папок под Windows 11 x64 (.NET 8): служба Windows + WPF-клиент.

## Структура решения

| Проект | Назначение |
|---|---|
| `src/GreedyBackup.Contracts` | DTO, интерфейс `IBackupServiceApi`, протокол Named Pipe (JSON-фреймы `[int32][json]`), клиент `BackupServiceClient` |
| `src/GreedyBackup.Core` | Движок: SQLite-репозитории, обход файлов, инкременты, цепочки, retention, архиватор 7-Zip, VSS-снимки, хранилища, DPAPI-секреты |
| `src/GreedyBackup.Service` | Служба Windows: планировщик, выполнение заданий, Named Pipe сервер с ACL, логирование |
| `src/GreedyBackup.Client` | WPF-клиент: MVVM (CommunityToolkit.Mvvm), ru/en, трей, редактор заданий, восстановление, журнал, настройки |
| `src/GreedyBackup.ServiceManagement` | Управление службой из клиента: статус SCM, установка/запуск/остановка/удаление с UAC, выдача доступа пользователю |
| `tests/GreedyBackup.Tests` | xUnit-тесты (183 теста) |
| `third_party/7zip` | `7za.exe` и `License.txt` (LGPL, поставляется отдельным файлом) |
| `installer/` | Inno Setup (`GreedyBackup.iss`), скрипты управления службой, `build.ps1` |
| `docs/` | release notes и `THIRD_PARTY_LICENSES.md` |

## Сборка и тесты

```powershell
dotnet build GreedyBackup.sln
dotnet test tests/GreedyBackup.Tests/GreedyBackup.Tests.csproj

# Установщик (нужны .NET 8 SDK, Inno Setup 6 и third_party\7zip\7za.exe)
powershell -ExecutionPolicy Bypass -File installer\build.ps1
# → dist\GreedyBackup-Setup-1.1.5.exe
# → dist\GreedyBackup-1.1.5-win-x64.zip (переносной набор: client, service, scripts, docs, README)
```

## Статус этапов

- [x] Этап 1. Ядро (Core): БД, репозитории, обход файлов, инкременты, цепочки, retention
- [x] Этап 2. Архиватор 7-Zip: создание/проверка архивов, пароль через stdin, разбиение `-v`, прогресс
- [x] Этап 3. VSS: AlphaVSS (основной), WMI (фолбэк), режимы Авто/Всегда/Никогда, очистка сирот, ретраи
- [x] Этап 4. Служба: планировщик, JobRunner, Named Pipe сервер с ACL, DPAPI, локальное хранилище, восстановление после сбоя
- [x] Этап 5. Хранилища: LocalFolder, SMB (WNetAddConnection2 + учётные данные), WebDAV (PUT+MOVE, PROPFIND, MKCOL), FTP/FTPS (STOR+RENAME, MKD, PASV), несколько назначений
- [x] Этап 6. WPF-клиент: редактор заданий, восстановление (выбор точки/файлов, конфликты), журнал, настройки, трей, ru/en
- [x] Этап 7. Установщик Inno Setup, скрипты регистрации службы (LocalSystem / NT SERVICE\GreedyBackupService), лицензии
- [x] Этап 8. Управление службой из клиента: установка/запуск/остановка/удаление, UAC и выдача доступа; установщик только раскладывает файлы

## Этап 8: управление службой из клиента

Установщик **не регистрирует, не запускает и не останавливает службу** и не предлагает выбрать её учётную запись.
Он только раскладывает файлы клиента, службы и скриптов обслуживания. Вся жизнь службы управляется из клиента:

1. При запуске клиент опрашивает SCM. Если служба `GreedyBackupService` отсутствует, он предлагает установить её
   (диалог «Служба не установлена. Установить её сейчас?»).
2. Установка, запуск, остановка, удаление и выдача доступа выполняются через запрос UAC: клиент запускает
   соответствующий PowerShell-скрипт из `scripts` с повышением прав. Результат скрипт возвращает через временный JSON-файл.
3. При установке создаются группа `GreedyBackupUsers`, служба с отложенным автозапуском и восстановлением 1/5/15 минут,
   права на `%ProgramData%\GreedyBackup`; исходный пользователь клиента добавляется в группу (это важно при вводе
   учётных данных администратора в UAC). Для `NT SERVICE\GreedyBackupService` скрипт заранее выдаёт в локальной
   политике безопасности привилегии `SeBackupPrivilege/SeRestorePrivilege` учётной записи службы (через
   `LsaAddAccountRights`), и только затем задаёт их как обязательные (`sc privs`) и запускает службу — без этого
   SCM возвращал ошибку 1297. После установки служба сразу запускается.
4. В разделе **«Настройки → Служба»** доступны:
   - состояние службы Windows (не установлена / остановлена / запускается / работает / …);
   - выбор учётной записи перед установкой: `LocalSystem` (рекомендуется), `NT SERVICE\GreedyBackupService`
     с минимальными привилегиями `SeBackupPrivilege/SeRestorePrivilege` или **«Учётная запись Windows»** —
     после подтверждения UAC появится окно ввода логина и пароля (Windows PowerShell `Get-Credential`);
     выбранной учётной записи выдаются `SeServiceLogonRight`, `SeBackupPrivilege` и `SeRestorePrivilege`,
     а пароль передаётся службе напрямую через `New-Service -Credential` и не попадает в командную строку;
   - кнопки «Установить службу», «Запустить», «Остановить», «Удалить службу»;
   - состояние доступа текущего пользователя и кнопка «Разрешить доступ»;
   - результат последней операции; выданный доступ применяется автоматически, без повторного входа в Windows.
5. Если служба установлена, но остановлена или недоступна, клиент не ждёт таймаута именованного канала: он сразу
   показывает понятную причину и кнопку «Управление службой» в баннере. Задания становятся доступны после запуска службы.
6. Удаление службы из клиента останавливает и удаляет её, **сохраняя** задания, журналы, резервные копии и группу
   `GreedyBackupUsers`. Для полной очистки используйте `uninstall-service.ps1 -RemoveGroup -RemoveData`.

Доступ к именованному каналу: служба добавляет в ACL явные ACE для SID каждого участника локальной группы
`GreedyBackupUsers` (не только ACE для SID самой группы) и раз в секунду проверяет состав группы. Если состав
изменился, ожидающий экземпляр канала пересоздаётся со свежим ACL. Поэтому доступ, выданный из клиента, действует
сразу — без перезапуска службы, клиента и без повторного входа в Windows. Это работает и для `LocalSystem`, и для
`NT SERVICE\GreedyBackupService`; участники, не входящие в группу и не администраторы, по-прежнему получают отказ.

## Этап 7: установка

### Установщик

`dist\GreedyBackup-Setup-1.1.5.exe` (собирается `installer\build.ps1`, Inno Setup 6.7+):

1. Копирует службу в `{app}\Service` (включая `7za.exe` и `License.txt`), клиент — в `{app}\Client`,
   скрипты обслуживания (`install-service.ps1`, `uninstall-service.ps1`, `service-control.ps1`,
   `grant-service-access.ps1`, общий `service-common.ps1`) — в `{app}\scripts`, документацию — в `{app}\docs`.
2. Создаёт ярлыки в меню «Пуск», (опционально) на рабочем столе и автозапуск клиента в трее (HKCU\...\Run).
3. После установки предлагает запустить клиент. Служба при установке не регистрируется и не запускается:
   при первом запуске клиент сам обнаружит её отсутствие и предложит установить.

Переносной набор `dist\GreedyBackup-1.1.5-win-x64.zip` содержит ту же раскладку (`client`, `service`, `scripts`,
`docs`, `README.md`), что и установленная программа, и позволяет запустить клиент без инсталлятора — служба
устанавливается из него так же, через UAC.

Удаление программы: закрывает клиент и останавливает/удаляет службу, если она была установлена из клиента
(скрипт `{app}\scripts\uninstall-service.ps1`).
**Данные в `%ProgramData%\GreedyBackup` сохраняются** (задания, журналы, БД). Для полной очистки:

```powershell
powershell -ExecutionPolicy Bypass -File "C:\Program Files\GreedyBackup\scripts\uninstall-service.ps1" -RemoveGroup -RemoveData
```

### Ручное управление службой (PowerShell)

```powershell
# LocalSystem (по умолчанию), выдать доступ пользователю клиента
powershell -ExecutionPolicy Bypass -File installer\scripts\install-service.ps1 `
    -ServiceExe "C:\Program Files\GreedyBackup\Service\GreedyBackup.Service.exe" -Account LocalSystem `
    -ClientUser "$env:USERDOMAIN\$env:USERNAME"

# Минимальные права: NT SERVICE\GreedyBackupService + SeBackupPrivilege/SeRestorePrivilege
powershell -ExecutionPolicy Bypass -File installer\scripts\install-service.ps1 `
    -ServiceExe "C:\Program Files\GreedyBackup\Service\GreedyBackup.Service.exe" -Account BackupService `
    -ClientUser "$env:USERDOMAIN\$env:USERNAME"

# Обычная учётная запись Windows: появится окно ввода логина и пароля (Get-Credential)
powershell -ExecutionPolicy Bypass -File installer\scripts\install-service.ps1 `
    -ServiceExe "C:\Program Files\GreedyBackup\Service\GreedyBackup.Service.exe" -Account WindowsUser `
    -ClientUser "$env:USERDOMAIN\$env:USERNAME"

# Запуск и остановка
powershell -ExecutionPolicy Bypass -File installer\scripts\service-control.ps1 -Action Start
powershell -ExecutionPolicy Bypass -File installer\scripts\service-control.ps1 -Action Stop

# Выдать доступ текущему пользователю (создаёт группу GreedyBackupUsers при необходимости)
powershell -ExecutionPolicy Bypass -File installer\scripts\grant-service-access.ps1 -UserName "$env:USERDOMAIN\$env:USERNAME"

# Удалить службу (данные сохраняются)
powershell -ExecutionPolicy Bypass -File installer\scripts\uninstall-service.ps1
```

Скрипт `install-service.ps1` идемпотентен: при обновлении останавливает и пересоздаёт службу, сохраняя данные.
Все операции со службой требуют прав администратора; из клиента повышение прав выполняется через UAC. Скрипты
поддерживают параметр `-ResultFile` (JSON `{ success, message }`) — через него клиент получает результат.
Файлы скриптов должны храниться в UTF-8 с BOM: их запускает Windows PowerShell 5.1.

### Служба и сетевые диски (важно)

Буквы сетевых дисков (`Z:\`, `Y:\`) существуют только в сеансе пользователя, который их подключил.
Служба работает в сеансе 0 (LocalSystem) или под учётной записью `NT SERVICE\GreedyBackupService`, поэтому
**не видит пользовательские подключённые диски**. В заданиях указывайте UNC-пути (`\\server\share\folder`)
и, при необходимости, учётные данные хранилища — служба подключает SMB-ресурс сама через `WNetAddConnection2`.
VSS-снимки для сетевых путей не создаются (снимки доступны только для локальных NTFS-томов; для UNC-источников
используется прямое чтение с предупреждением в журнале).

### Лицензии

- Сторонние компоненты и лицензии — `docs/THIRD_PARTY_LICENSES.md`.
- 7-Zip: `7za.exe` запускается как отдельный процесс (LGPL 2.1+), `third_party/7zip/License.txt`
  устанавливается в папку службы рядом с `7za.exe`.

### Проверка установки

```powershell
sc.exe qc GreedyBackupService          # тип запуска DELAYED_AUTO_START, учётная запись службы
sc.exe qfailure GreedyBackupService    # restart/60000, restart/300000, restart/900000
sc.exe qprivs GreedyBackupService      # для NT SERVICE\GreedyBackupService: SeBackupPrivilege/SeRestorePrivilege
net localgroup GreedyBackupUsers       # пользователь, запускавший клиент
Get-Service GreedyBackupService        # Status = Running
```

## Этап 6: WPF-клиент и восстановление

Клиент не требует прав администратора и работает через Named Pipe (`\\.\pipe\GreedyBackup`).

| Окно / раздел | Что умеет |
|---|---|
| Главное окно | список заданий с состоянием/прогрессом/расписанием, кнопки «Новое», «Изменить», «Запустить», «Отменить», «Восстановить», «Проверить архив», «Удалить»; карточка выбранного задания (источники, хранилища, ошибка); статус службы; статус-бар |
| Редактор задания | вкладки «Основное» (имя, источники, маски, тип копии, VSS; для инкрементальной — полная копия каждые N инкрементальных), «Расписание» (ежедневно/еженедельно, время; для еженедельного — дни недели), «Архив» (сжатие, словарь, потоки, разбиение на тома, пароль AES-256, шифрование имён, проверка, SHA-256), «Хранилища» (выбор из заранее созданного списка), «Хранение» (число цепочек, дни, режим И/ИЛИ) |
| Диалог хранилища | LocalFolder / SMB / WebDAV / FTP / FTPS, учётные данные, пассивный режим, отпечаток/самоподписанный сертификат, лимит скорости, таймаут, повторы; кнопка «Проверить соединение» |
| Восстановление | выбор задания и точки во времени, список файлов на момент точки (фильтр, «Выбрать все»/«Снять выбор»), целевая папка или восстановление в исходные места, политика конфликтов (перезаписать / пропустить / переименовать), прогресс и итог |
| Хранилища | отдельный раздел: список общих назначений (LocalFolder / SMB / WebDAV / FTP / FTPS), добавление, изменение, проверка соединения, удаление; пароли хранятся в службе и переиспользуются заданиями |
| Журнал | последние записи службы (кольцевой буфер 5000), фильтры по уровню и заданию, автообновление, очистка записей в окне (файлы журнала на диске сохраняются) |
| Настройки | язык ru/en, сворачивать/закрывать в трей, проверка подключения к службе, версия, канал, папка данных; управление службой: статус, установка/запуск/остановка/удаление, выбор учётной записи, выдача доступа |
| Трей | значок, меню «Открыть» / «Выход», уведомления о сбое задания и о сворачивании |

Восстановление на стороне службы (`RestoreEngine` + `RestoreManager`):

- цепочка Full → Incremental до выбранной точки; состояние файлов берётся из манифестов (`Added/Modified/Deleted/Renamed`), удалённые файлы не восстанавливаются;
- каждый файл извлекается из самого нового архива цепочки, где он менялся (`7za x` с паролем через stdin);
- архив берётся из первого доступного хранилища (локальное читается напрямую, сетевое — скачивается во временную папку `Work\restore_*`);
- путь назначения: исходный абсолютный путь (`RestoreToOriginalLocation`) либо `TargetDirectory\<корень источника>\...` (например `C:\Data\a.txt` → `C\Data\a.txt`, UNC → `UNC\server\share\...`);
- источники с разных дисков сохраняются в один архив: для них 7-Zip получает `-spf` и абсолютные пути, а раскладка (`ArchiveLayout`) записывается в точку восстановления; старые точки по умолчанию относительные и продолжают восстанавливаться;
- при активном VSS-снимке файлы читаются через смонтированную букву диска, а не по сырому `\\?\GLOBALROOT\...` (7-Zip такой путь не открывает); для абсолютных архивов в точке дополнительно сохраняется карта исходных корней в буквы снимка (`ArchiveRoots`), поэтому восстановление находит файлы по исходным путям;
- конфликты: `Overwrite`, `Skip`, `Rename` (`name (1).ext`);
- прогресс (этап, файл, счётчики) опрашивается клиентом через `GetRestoreProgressAsync`.

Проверка: `dotnet test --filter "FullyQualifiedName~RestoreIntegrationTests"` (8 тестов: цепочка, выборочные файлы и конфликты,
шифрованный архив, разбитый архив, восстановление в исходное место, `RestoreManager`, WebDAV-хранилище,
источники на разных дисках).

Запуск клиента после сборки:

```powershell
.\src\GreedyBackup.Service\bin\Debug\net8.0-windows\GreedyBackup.Service.exe   # служба в консольном режиме
.\src\GreedyBackup.Client\bin\Debug\net8.0-windows\GreedyBackup.Client.exe    # клиент
```

> Для отладки без установки: если служба запущена вручную (не из SCM) с переменной окружения
> `GREEDYBACKUP_NO_PIPE_ACL=1`, канал открывается без ACL — это позволяет подключиться из учётной записи,
> которой ещё нет в группе `GreedyBackupUsers`. Для установленной службы ACL всегда включён.

## Этап 5: хранилища

| Тип | Реализация | Особенности |
|---|---|---|
| `LocalFolder` | `FileSystemStorageProvider` | временный `.gbtmp`, атомарное переименование, retry, throttle |
| `Smb` | `FileSystemStorageProvider` / `SmbStorageProvider` | UNC-путь; при заданных учётных данных — `WNetAddConnection2` (домен/логин/пароль из DPAPI) |
| `WebDav` | `WebDavStorageProvider` | PUT во временное имя → MOVE, PROPFIND (рекурсивный), MKCOL для каталогов, Basic/NTLM, отпечаток сертификата или self-signed |
| `Ftp` / `Ftps` | `FtpStorageProvider` | STOR → RENAME, MKD для каталогов, NLST+SIZE, пассивный режим, явный/неявный TLS, проверка отпечатка сертификата |

- Пароли хранилищ хранятся в SQLite под DPAPI (LocalMachine) и никогда не передаются клиенту; пароль принадлежит общему хранилищу, а не отдельному заданию.
- У каждого назначения свои retry, таймаут и лимит скорости (KB/s).
- Проверка архива (`VerifyArchive`) работает для любого типа хранилища: для сетевых — скачивание во временный файл.
- Хранилища создаются заранее в отдельном разделе и выбираются в задании (можно несколько — для 3-2-1). Задание хранит копию настроек выбранного хранилища; изменение общего хранилища обновляет эту копию во всех заданиях, а удалить используемое хранилище нельзя до исключения его из заданий. Хранилища из заданий старых версий автоматически переносятся в общий список при запуске службы.
- Retention поддерживает два режима сочетания ограничений: **И** — цепочка удаляется при нарушении хотя бы одного из двух ненулевых ограничений (число цепочек или возраст); **ИЛИ** — только когда нарушены оба. Если задано одно ограничение, оно применяется как обычно.

Проверка: тесты `LocalFolderStorageTests`, `WebDavStorageTests` (фейковый WebDAV-сервер), `FtpStorageTests` (фейковый FTP-сервер),
`StorageFactoryTests`, сквозные `JobRunnerIntegrationTests` (Local+WebDAV, FTP).

## Этап 4: служба — как проверить

1. Запустить службу в консольном режиме (без регистрации в SCM):

   ```powershell
   .\src\GreedyBackup.Service\bin\Debug\net8.0-windows\GreedyBackup.Service.exe
   ```

   Ожидаемо: в `%ProgramData%\GreedyBackup\` появляются `greedybackup.db`, `Logs\service-*.log`,
   `Work\`, `Secrets\`; в журнале — строки `7-Zip binary: ...`, `GreedyBackup service starting (pipe: GreedyBackup)`.

2. Проверить ACL канала: обычный пользователь (не в группе `GreedyBackupUsers`) получает
   `UnauthorizedAccessException` при подключении к `\\.\pipe\GreedyBackup`.

3. Сквозной сценарий (скан → 7-Zip → проверка → выгрузка → манифест → retention) покрыт
   тестами `JobRunnerIntegrationTests`; RPC-протокол — `PipeServerIntegrationTests`.

### Архитектура выполнения задания

```
SchedulerWorker (Daily/Weekly/AtStartup/OnDriveConnected, catch-up, recovery)
   └─ JobExecutor (очередь, лимит параллельности, отмена)
        └─ JobRunner
             ├─ SnapshotManager  → VSS-снимок (AlphaVSS → WMI → прямое чтение)
             │    └─ SnapshotVolumeMounter: снимок монтируется на букву диска (7-Zip не читает \\?\GLOBALROOT)
             ├─ FileEnumerator   → список файлов (длинные пути, маски, Unicode)
             ├─ MetadataChangeDetector → Added/Modified/Deleted/Renamed (mtime+size, опционально SHA-256)
             ├─ NextBackupPlanner → Full или Incremental
             ├─ SevenZipArchiver  → архив (+ -v тома), пароль через stdin, прогресс
             ├─ 7za t             → проверка архива
             ├─ StorageProvider   → выгрузка в целевые хранилища (временное имя + переименование)
             ├─ BackupPointRepository → манифест и точка восстановления
             └─ RetentionEngine   → удаление старых цепочек и их архивов
```

### Хранилище данных

- `%ProgramData%\GreedyBackup\greedybackup.db` — SQLite (WAL): задания, общие хранилища, точки, манифесты, секреты, наборы снимков
- `%ProgramData%\GreedyBackup\Logs\service-*.log` — Serilog (ротация по дням, 14 файлов)
- `%ProgramData%\GreedyBackup\Work\` — временные архивы (удаляются после выгрузки)
- `%ProgramData%\GreedyBackup\Secrets\` — резерв для секретов; пароли хранятся в БД в DPAPI (LocalMachine)

## Ограничения

- SMTP-уведомления (поле `SmtpNotificationTo` в DTO есть) пока не отправляются.
- SMB-подключение с явными учётными данными и FTPS с самоподписанным сертификатом проверены модульными тестами
  (в среде сборки нет домена/SMB-шары и TLS-сервера).
- Реальное создание VSS-снимков, регистрация/запуск службы в SCM и полный цикл UAC требуют прав администратора.
  В среде сборки без прав администратора проверены: сборка клиента, 183 теста, синтаксис скриптов под Windows
  PowerShell 5.1, отказ скриптов с кодом 1 и JSON-результатом, отсутствие регистрации/запуска службы в установщике,
  а также сквозной тест именованного канала: пользователь без SID группы в маркере входа подключается по явному ACE своего SID
  после изменения состава группы и обновления ACL службой.
- Диалог ввода логина/пароля (`Get-Credential`) и фактическая установка службы под обычной учётной записью Windows
  требуют интерактивного рабочего стола и прав администратора; в среде сборки проверены аргументы запуска PowerShell
  (`-STA`, без `-NonInteractive`), наличие вызова `Get-Credential` до создания службы и сборка установщика.
