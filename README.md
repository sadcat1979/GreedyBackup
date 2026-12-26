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
| `third_party/7zip` | `7za.exe` (LGPL, поставляется отдельным файлом) |

## Сборка и тесты

```powershell
dotnet build GreedyBackup.sln
dotnet test tests/GreedyBackup.Tests/GreedyBackup.Tests.csproj
```

## Статус этапов

- [x] Этап 1. Ядро (Core): БД, репозитории, обход файлов, инкременты, цепочки, retention
- [x] Этап 2. Архиватор 7-Zip: создание/проверка архивов, пароль через stdin, разбиение `-v`, прогресс
- [x] Этап 3. VSS: AlphaVSS (основной), WMI (фолбэк), режимы Авто/Всегда/Никогда, очистка сирот, ретраи
- [x] Этап 4. Служба: планировщик, JobRunner, Named Pipe сервер с ACL, DPAPI, локальное хранилище, восстановление после сбоя
- [x] Этап 5. Хранилища: LocalFolder, SMB (WNetAddConnection2 + учётные данные), WebDAV (PUT+MOVE, PROPFIND, MKCOL), FTP/FTPS (STOR+RENAME, MKD, PASV), несколько назначений
- [x] Этап 6. WPF-клиент: редактор заданий, восстановление (выбор точки/файлов, конфликты), журнал, настройки, трей, ru/en
- [ ] Этап 7. Установщик Inno Setup, скрипты регистрации службы, лицензии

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

## Ограничения текущего этапа

- Установщик, регистрация службы в SCM (Automatic Delayed Start, восстановление 1/5/15 мин, группа `GreedyBackupUsers`) и
  выбор учётной записи службы — этап 7.
- SMTP-уведомления (поле `SmtpNotificationTo` в DTO есть) пока не отправляются.
- SMB-подключение с явными учётными данными и FTPS с самоподписанным сертификатом проверены только модульными тестами
  (в среде нет домена/SMB-шары и TLS-сервера).
- Реальное создание VSS-снимков и запуск службы из SCM требуют прав администратора.
