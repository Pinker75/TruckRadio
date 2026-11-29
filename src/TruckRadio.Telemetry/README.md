# Читатель общей памяти — шаг 3Б

Windows x64 C#/.NET 10 библиотека без внешних NuGet-пакетов, UI, сети и установки в игру.
Двоичный формат и барьеры памяти описаны в [TELEMETRY_PROTOCOL.md](../../TELEMETRY_PROTOCOL.md).
Reader не создаёт mappings. Искусственный C# writer находится в tests/telemetry;
C++ bridge и искусственный SDK host шага 3В — в TruckRadio.TelemetryBridge и tests/bridge.

LegacyTelemetryReader добавлен в 3В: только явно заданный существующий mapping,
read-only, revision 12, размер 32768. Возвращает лишь диагностический LegacySnapshot;
AutomaticSelectionAllowed, GameVersionVerified и AtomicSnapshotVerified всегда false.
ToApplicationEvent выдаёт SourceUnavailable, никогда Frames. Исторические поля версии
содержат API schema; координаты truck origin не подменяют head position нового протокола.
Два совпадающих чтения не доказывают отсутствие гонки. Автоматического fallback нет.

- TelemetryEndpoint задаёт точные PID/session и пространство имён. Автоматического поиска
  процессов или mappings нет. Для новой сессии нужен новый endpoint/reader.
- MappedTelemetryReader.Read открывает существующий mapping и view только на чтение,
  делает до трёх попыток согласованного копирования, валидирует payload и монотонность.
  Handles закрываются до возврата. Read сериализован внутренним lock, буферы наружу не выдаются.
- MappedTelemetrySource.Poll переводит результат в Frames/SourceUnavailable координатора 3А.
  Вызовы Poll и Dispatch должны идти последовательно в цикле host. Дубликаты не обновляют
  свежесть. Несовместимые/частичные кадры не становятся координатами и отменяют pending Auto-play.
- UUID в памяти имеет RFC-порядок байтов, остальные числа little-endian. Формат не использует
  маршаллинг .NET-структуры или исторический legacy layout.
- AccessDenied и IOException превращаются в диагностические статусы. Настройки доступа
  для исправления ошибки reader не меняет. Отказ входного доступа через ACL отдельно
  не моделировался; запрет writable view на read-only handle проверен.

Нулевые координаты допустимы. Load/teleport сохраняются счётчиками и выдаются как событие
на первом прочитанном кадре после изменения; Auto затем проходит существующий барьер
трёх свежих кадров. Гистерезис/q/радиусы, Manual, retries и карантин остаются в Domain/Application.

```powershell
python -X utf8 tests/telemetry/run_checks.py
```

Runner использует имеющийся portable SDK и отключённые NuGet-источники. Writer запускается
отдельным скрытым дочерним процессом с lab-именем общей памяти; в конце закрывается,
а для сценария crash завершается только этот собственный дочерний процесс.
Все файлы и кеши — внутри TruckRadio. Доказательства и точные числа — lab/stage3b/REPORT.md.
Прежние JSON-результаты stage2*/stage3a и каталог не перезаписываются.

Библиотека не подтверждает наличие работающего bridge в ETS2. Legacy reader, C++ producer,
межъязыковые fixtures и реальный игровой пилот ещё не проверены. Это часть этапа 3,
а не готовая установка плагина или приложение с настоящим звуком.
