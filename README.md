# GreedyBackup

Резервное копирование файлов и папок под Windows 11 x64 (.NET 8): служба Windows + WPF-клиент.

## Структура решения

| Проект | Назначение |
|---|---|
| `src/GreedyBackup.Contracts` | DTO, интерфейс `IBackupServiceApi`, протокол Named Pipe (JSON-фреймы `[int32][json]`), клиент `BackupServiceClient` |
| `src/GreedyBackup.Core` | Движок: SQLite-репозитории, обход файлов, инкременты, цепочки, retention, архиватор 7-Zip, VSS-снимки, хранилища, DPAPI-секреты |
| `src/GreedyBackup.Service` | Служба Windows: планировщик, выполнение заданий, Named Pipe сервер с ACL, логирование |
| `src/GreedyBackup.Client` | WPF-клиент (этап 6) |
| `tests/GreedyBackup.Tests` | xUnit-тесты (95 тестов) |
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
- [ ] Этап 6. WPF-клиент: мастер, восстановление, журнал, настройки, трей, ru/en
- [ ] Этап 7. Установщик Inno Setup, скрипты регистрации службы, лицензии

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

- Восстановление (`StartRestore`) пока не реализовано — этап 6.
- SMB-подключение с явными учётными данными и FTPS с самоподписанным сертификатом проверены только модульными тестами (в среде нет домена/SMB-шары и TLS-сервера).
- Реальное создание VSS-снимков и запуск службы из SCM требуют прав администратора.
