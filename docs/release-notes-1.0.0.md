## GreedyBackup v1.0.0 — этап 7: установщик и финальный релиз

Первый полный релиз: готовы все этапы (1–7). Резервное копирование файлов и папок под Windows 11 x64:
служба Windows + WPF-клиент, архивы 7-Zip, VSS-снимки, локальные и сетевые хранилища, восстановление.

### Что нового в этом релизе

- **Установщик Inno Setup** (`GreedyBackup-Setup-1.0.0.exe`):
  - копирует службу (с `7za.exe` и `License.txt`) и клиент в `Program Files\GreedyBackup`;
  - страница выбора учётной записи службы: **LocalSystem** (по умолчанию) или
    **NT SERVICE\BackupService** с привилегиями `SeBackupPrivilege/SeRestorePrivilege`;
  - регистрирует службу `GreedyBackupService` с типом запуска **Automatic (Delayed Start)**,
    восстановлением **1/5/15 минут**, описанием;
  - создаёт локальную группу **`GreedyBackupUsers`**, добавляет в неё пользователя, запустившего
    установку (доступ к именованному каналу через ACL), настраивает права на `%ProgramData%\GreedyBackup`;
  - запускает службу и проверяет доступность канала `\\.\pipe\GreedyBackup`;
  - ярлыки в меню «Пуск» и (опционально) на рабочем столе, автозапуск клиента в трее (HKCU Run);
  - деинсталляция останавливает и удаляет службу, закрывает клиент; **данные сохраняются**
    (для полной очистки — `uninstall-service.ps1 -RemoveGroup -RemoveData`).
- **Скрипты регистрации службы** (`installer\scripts\install-service.ps1`, `uninstall-service.ps1`):
  идемпотентное создание/пересоздание службы при обновлении, выбор учётной записи, права на каталог
  данных, проверка запуска и канала, понятные ошибки (в т.ч. при отсутствии прав администратора).
- **Сборка установщика** (`installer\build.ps1`): публикация службы и клиента (Release, win-x64,
  self-contained), копирование 7-Zip, компиляция Inno Setup 6, результат — `dist\GreedyBackup-Setup-<версия>.exe`.
- **Лицензии**: `docs\THIRD_PARTY_LICENSES.md` (все NuGet-пакеты, 7-Zip, Inno Setup), полный текст
  лицензии 7-Zip `third_party\7zip\License.txt` устанавливается рядом с `7za.exe`.
- **README**: разделы «Установка», ручная регистрация и обновление, почему служба не видит сетевые диски
  (используйте UNC-пути и учётные данные хранилища), проверка установки.

### Состав релиза

- `GreedyBackup-Setup-1.0.0.exe` — установщик (Windows 10 2004+ / Windows 11 x64, права администратора).
- `GreedyBackup-1.0.0-win-x64.zip` — переносной набор (служба + клиент + `7za.exe` + лицензии + README)
  для ручной установки/отладки.

### Проверка после установки

```powershell
sc.exe qc GreedyBackupService          # DELAYED_AUTO_START, учётная запись службы
sc.exe qfailure GreedyBackupService    # restart/60000, restart/300000, restart/900000
sc.exe qprivs GreedyBackupService      # для BackupService: SeBackupPrivilege/SeRestorePrivilege
net localgroup GreedyBackupUsers
Get-Service GreedyBackupService        # Running
```

### Тесты

126/126 (xUnit). Установщик и скрипты проверены компиляцией Inno Setup 6.7.3 и запуском скриптов без прав
администратора (корректно требуют повышение и возвращают код 1); полный цикл установки/удаления требует
прав администратора и в среде сборки не выполнялся.

### Ограничения

- SMTP-уведомления пока не отправляются.
- SMB с явными учётными данными и FTPS с самоподписанным сертификатом проверены модульными тестами.
- Реальное создание VSS-снимков и установка службы в SCM требуют прав администратора.
