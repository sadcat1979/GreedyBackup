## GreedyBackup v0.4.0 — этап 4: служба Windows

Предварительный релиз: готовы этапы 1–4 (ядро, архиватор 7-Zip, VSS-снимки, служба).
GUI-клиент, сетевые хранилища и установщик — в следующих версиях.

### Что входит

- **Служба Windows `GreedyBackupService`** (self-contained, .NET 8, win-x64):
  - планировщик Daily / Weekly / AtStartup / OnDriveConnected;
  - восстановление заданий, прерванных перезапуском или сбоем службы;
  - очистка сиротских наборов VSS-снимков при старте.
- **Named Pipe RPC** `\\.\pipe\GreedyBackup` с ACL (LocalSystem, Administrators, группа `GreedyBackupUsers`),
  JSON-фреймы, лимит сообщения 16 МиБ.
- **Конвейер задания**: VSS-снимок (AlphaVSS → WMI → прямое чтение) → скан файлов → детект изменений
  (Added/Modified/Deleted/Renamed) → Full/Incremental → 7-Zip → проверка `7za t` → выгрузка → манифест → retention.
- **Секреты**: пароли архива и хранилищ в SQLite под DPAPI (LocalMachine).
- **Хранилище LocalFolder**: retry, throttle, временное имя `.gbtmp`, атомарное переименование.
- **7-Zip 26.06 (`7za.exe`)** поставляется рядом с исполняемым файлом (LGPL, не встроен в сборку).
- **Тесты**: 95/95 (xUnit), включая сквозные прогоны с настоящим `7za.exe` и RPC через реальный Named Pipe.

### Состав архива

`GreedyBackup-0.4.0-win-x64-service.zip` — опубликованная служба (self-contained, запуск без установленного .NET):

```
GreedyBackup.Service.exe   — служба (консольный запуск или установка в SCM)
7za.exe                    — 7-Zip console (LGPL)
*.dll, runtimeconfig.json  — зависимости
```

### Как запустить (консольный режим, без прав администратора)

```powershell
Expand-Archive GreedyBackup-0.4.0-win-x64-service.zip -DestinationPath C:\GreedyBackup
C:\GreedyBackup\GreedyBackup.Service.exe
```

Данные и логи: `%ProgramData%\GreedyBackup\` (`greedybackup.db`, `Logs\service-*.log`, `Work`, `Secrets`).

### Ограничения

- Восстановление (`StartRestore`) — этап 6.
- SMB / WebDAV / FTP / FTPS — этап 5 (сейчас только `LocalFolder`).
- Реальное создание VSS-снимков и установка в SCM требуют прав администратора.
- Группа `GreedyBackupUsers` создаётся установщиком (этап 7); до этого к каналу допущены только администраторы.
