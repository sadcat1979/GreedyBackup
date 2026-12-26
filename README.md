# GreedyBackup

Резервное копирование файлов и папок под Windows 11 x64 (.NET 8): служба Windows + WPF-клиент.

## Структура решения

| Проект | Назначение |
|---|---|
| `src/GreedyBackup.Contracts` | DTO, интерфейс `IBackupServiceApi`, протокол Named Pipe (JSON-фреймы `[int32][json]`), клиент `BackupServiceClient` |
| `src/GreedyBackup.Core` | Движок: SQLite-репозитории, обход файлов, инкременты, цепочки, retention, архиватор 7-Zip, VSS-снимки, хранилища, DPAPI-секреты |
| `src/GreedyBackup.Service` | Служба Windows: планировщик, выполнение заданий, Named Pipe сервер с ACL, логирование |
| `src/GreedyBackup.Client` | WPF-клиент: MVVM (CommunityToolkit.Mvvm), ru/en, трей, редактор заданий, восстановление, журнал, настройки |
| `tests/GreedyBackup.Tests` | xUnit-тесты (126 тестов) |
| `third_party/7zip` | `7za.exe` и `License.txt` (LGPL, поставляется отдельным файлом) |
| `installer/` | Inno Setup (`GreedyBackup.iss`), скрипты регистрации службы, `build.ps1` |
| `docs/` | release notes и `THIRD_PARTY_LICENSES.md` |

## Сборка и тесты

```powershell
dotnet build GreedyBackup.sln
dotnet test tests/GreedyBackup.Tests/GreedyBackup.Tests.csproj

# Установщик (нужны .NET 8 SDK, Inno Setup 6 и third_party\7zip\7za.exe)
powershell -ExecutionPolicy Bypass -File installer\build.ps1
# → dist\GreedyBackup-Setup-1.0.0.exe
```

## Статус этапов

- [x] Этап 1. Ядро (Core): БД, репозитории, обход файлов, инкременты, цепочки, retention
- [x] Этап 2. Архиватор 7-Zip: создание/проверка архивов, пароль через stdin, разбиение `-v`, прогресс
- [x] Этап 3. VSS: AlphaVSS (основной), WMI (фолбэк), режимы Авто/Всегда/Никогда, очистка сирот, ретраи
- [x] Этап 4. Служба: планировщик, JobRunner, Named Pipe сервер с ACL, DPAPI, локальное хранилище, восстановление после сбоя
- [x] Этап 5. Хранилища: LocalFolder, SMB (WNetAddConnection2 + учётные данные), WebDAV (PUT+MOVE, PROPFIND, MKCOL), FTP/FTPS (STOR+RENAME, MKD, PASV), несколько назначений
- [x] Этап 6. WPF-клиент: редактор заданий, восстановление (выбор точки/файлов, конфликты), журнал, настройки, трей, ru/en
- [x] Этап 7. Установщик Inno Setup, скрипты регистрации службы (LocalSystem / NT SERVICE\BackupService), лицензии

## Этап 7: установка

### Установщик

`dist\GreedyBackup-Setup-1.0.0.exe` (собирается `installer\build.ps1`, Inno Setup 6.7+):

1. Копирует службу в `{app}\Service` (включая `7za.exe` и `License.txt`), клиент — в `{app}\Client`,
   скрипты обслуживания — в `{app}\scripts`, документацию — в `{app}\docs`.
2. Показывает страницу выбора учётной записи службы:
   - **LocalSystem** (по умолчанию) — полный доступ к файлам, VSS и сетевым ресурсам;
   - **NT SERVICE\BackupService** — виртуальная учётная запись с минимальными привилегиями
     `SeBackupPrivilege/SeRestorePrivilege`.
3. Регистрирует службу `GreedyBackupService`:
   - тип запуска — **Automatic (Delayed Start)**;
   - восстановление при сбое — перезапуск через **1, 5 и 15 минут** (`sc failure ... reset= 86400 actions= restart/60000/restart/300000/restart/900000`);
   - описание, права на каталог `%ProgramData%\GreedyBackup` (SYSTEM/Administrators — полный доступ,
     Users — чтение; для `BackupService` — полный доступ по SID службы);
   - создаёт локальную группу **`GreedyBackupUsers`** и добавляет в неё пользователя, запустившего установку
     (клиент получает доступ к именованному каналу через ACL; для вступления в группу может потребоваться
     повторный вход, либо запуск клиента от администратора);
   - запускает службу и проверяет появление канала `\\.\pipe\GreedyBackup`.
4. Создаёт ярлыки в меню «Пуск», (опционально) на рабочем столе и автозапуск клиента в трее (HKCU\...\Run).
5. После установки предлагает запустить клиент.

Удаление: останавливает и удаляет службу (скрипт `{app}\scripts\uninstall-service.ps1`), закрывает клиент.
**Данные в `%ProgramData%\GreedyBackup` сохраняются** (задания, журналы, БД). Для полной очистки:

```powershell
powershell -ExecutionPolicy Bypass -File "C:\Program Files\GreedyBackup\scripts\uninstall-service.ps1" -RemoveGroup -RemoveData
```

### Ручная регистрация и обновление службы

```powershell
# LocalSystem (по умолчанию), добавить текущего пользователя в GreedyBackupUsers
powershell -ExecutionPolicy Bypass -File installer\scripts\install-service.ps1 `
    -ServiceExe "C:\Program Files\GreedyBackup\Service\GreedyBackup.Service.exe" -Account LocalSystem -AddCurrentUser

# Минимальные права: NT SERVICE\BackupService + SeBackupPrivilege/SeRestorePrivilege
powershell -ExecutionPolicy Bypass -File installer\scripts\install-service.ps1 `
    -ServiceExe "C:\Program Files\GreedyBackup\Service\GreedyBackup.Service.exe" -Account BackupService -AddCurrentUser

# Удалить службу (данные сохраняются)
powershell -ExecutionPolicy Bypass -File installer\scripts\uninstall-service.ps1
```

Скрипт `install-service.ps1` идемпотентен: при обновлении останавливает и пересоздаёт службу, сохраняя данные.
Требует прав администратора.

### Служба и сетевые диски (важно)

Буквы сетевых дисков (`Z:\`, `Y:\`) существуют только в сеансе пользователя, который их подключил.
Служба работает в сеансе 0 (LocalSystem) или под учётной записью `NT SERVICE\BackupService`, поэтому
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
sc.exe qprivs GreedyBackupService      # для BackupService: SeBackupPrivilege/SeRestorePrivilege
net localgroup GreedyBackupUsers       # пользователь, запускавший установку
Get-Service GreedyBackupService        # Status = Running
```

## Этап 6: WPF-клиент и восстановление

Клиент не требует прав администратора и работает через Named Pipe (`\\.\pipe\GreedyBackup`).

| Окно / раздел | Что умеет |
|---|---|
| Главное окно | список заданий с состоянием/прогрессом/расписанием, кнопки «Новое», «Изменить», «Запустить», «Отменить», «Восстановить», «Проверить архив», «Удалить»; карточка выбранного задания (источники, хранилища, ошибка); статус службы; статус-бар |
| Редактор задания | вкладки «Основное» (имя, источники, маски, тип копии, VSS, полная копия каждые N инкрементальных), «Расписание» (ежедневно/еженедельно/при старте/по подключению диска), «Архив» (сжатие, словарь, потоки, разбиение на тома, пароль AES-256, шифрование имён, проверка, SHA-256), «Хранилища» (несколько назначений, проверка соединения), «Хранение» (число цепочек, дни) |
| Диалог хранилища | LocalFolder / SMB / WebDAV / FTP / FTPS, учётные данные, пассивный режим, отпечаток/самоподписанный сертификат, лимит скорости, таймаут, повторы; кнопка «Проверить соединение» |
| Восстановление | выбор задания и точки во времени, список файлов на момент точки (фильтр, «Выбрать все»/«Снять выбор»), целевая папка или восстановление в исходные места, политика конфликтов (перезаписать / пропустить / переименовать), прогресс и итог |
| Журнал | последние записи службы (кольцевой буфер 5000), фильтры по уровню и заданию, автообновление |
| Настройки | язык ru/en, сворачивать/закрывать в трей, проверка подключения к службе, версия, канал, папка данных |
| Трей | значок, меню «Открыть» / «Выход», уведомления о сбое задания и о сворачивании |

Восстановление на стороне службы (`RestoreEngine` + `RestoreManager`):

- цепочка Full → Incremental до выбранной точки; состояние файлов берётся из манифестов (`Added/Modified/Deleted/Renamed`), удалённые файлы не восстанавливаются;
- каждый файл извлекается из самого нового архива цепочки, где он менялся (`7za x` с паролем через stdin);
- архив берётся из первого доступного хранилища (локальное читается напрямую, сетевое — скачивается во временную папку `Work\restore_*`);
- путь назначения: исходный абсолютный путь (`RestoreToOriginalLocation`) либо `TargetDirectory\<корень источника>\...` (например `C:\Data\a.txt` → `C\Data\a.txt`, UNC → `UNC\server\share\...`);
- конфликты: `Overwrite`, `Skip`, `Rename` (`name (1).ext`);
- прогресс (этап, файл, счётчики) опрашивается клиентом через `GetRestoreProgressAsync`.

Проверка: `dotnet test --filter "FullyQualifiedName~RestoreIntegrationTests"` (7 тестов: цепочка, выборочные файлы и конфликты,
шифрованный архив, разбитый архив, восстановление в исходное место, `RestoreManager`, WebDAV-хранилище).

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

- Пароли хранилищ хранятся в SQLite под DPAPI (LocalMachine) и никогда не передаются клиенту.
- У каждого назначения свои retry, таймаут и лимит скорости (KB/s).
- Проверка архива (`VerifyArchive`) работает для любого типа хранилища: для сетевых — скачивание во временный файл.
- Несколько назначений (3-2-1): задание выгружает архив во все цели; retention удаляет старые цепочки из всех целей.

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

- `%ProgramData%\GreedyBackup\greedybackup.db` — SQLite (WAL): задания, точки, манифесты, секреты, наборы снимков
- `%ProgramData%\GreedyBackup\Logs\service-*.log` — Serilog (ротация по дням, 14 файлов)
- `%ProgramData%\GreedyBackup\Work\` — временные архивы (удаляются после выгрузки)
- `%ProgramData%\GreedyBackup\Secrets\` — резерв для секретов; пароли хранятся в БД в DPAPI (LocalMachine)

## Ограничения

- SMTP-уведомления (поле `SmtpNotificationTo` в DTO есть) пока не отправляются.
- SMB-подключение с явными учётными данными и FTPS с самоподписанным сертификатом проверены модульными тестами
  (в среде сборки нет домена/SMB-шары и TLS-сервера).
- Реальное создание VSS-снимков, установка службы в SCM и прогон установщика требуют прав администратора
  (установщик и скрипты проверены компиляцией и запуском без прав — корректно требуют повышения).
