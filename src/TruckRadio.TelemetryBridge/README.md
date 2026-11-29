# TruckRadio.TelemetryBridge — лабораторный шаг 3В

28.11.2026: подготовлена совместимость ETS2 1.x от 1.14 через SDK 1.01 и обязательные каналы. Новый targeted-прогон — `tests/bridge/run_checks.py --compatibility`. Проверены синтетические версии 1.14/1.60/1.61/1.62. Текущая политика и обновление прежней DLL — [GAME_COMPATIBILITY.md](../../GAME_COMPATIBILITY.md). Нижнее описание шага 3В сохраняется как история.

Минимальная Windows x64 telemetry DLL для ETS2 1.61. Сборка и проверка:
`python -X utf8 tests/bridge/run_checks.py` из корня проекта. Используется уже
подготовленный portable LLVM/MinGW и .NET SDK из lab/stage1/.tools; загрузок и установки нет.
Результат — только lab/stage3c/native, не игровой plugins directory.

- Два экспорта SDK: scs_telemetry_init / scs_telemetry_shutdown. API 1.01,
  game_id=eut2; game_version SDK 1.14+ не считается номером версии игры.
- Версия 1.61.*.* берётся из VS_FIXEDFILEINFO собственного host EXE при init.
  Отсутствие ресурса или другая версия приводят к отказу. Реальный ETS2 пока не проверен.
- Новый UUID на init, собственный PID, отдельный mapping. Рабочая сборка имеет
  префикс Telemetry; тестовая с TRUCKRADIO_LAB=1 — Lab. Загружается только тестовая DLL.
  У уже существующего имени mapping не принимается владение.
- Публикация по TELEMETRY_PROTOCOL.md, static_assert для всех offsets/размера,
  InterlockedExchange64 odd/even, копирование без обычной записи sequence.
- Все callbacks обрабатываются только на потоке init. Нет worker-потока и вызовов
  SDK из фонового потока. Ошибка регистрации освобождает ранее зарегистрированные callbacks/mapping.
- Положение головы водителя повторяет исходные float-rounding points и порядок
  поворотов Local Radio. Читаются только world/cabin/head placements и две позиции
  из конфигурации truck. Другие сведения о водителе, заказе и рейсе не сохраняются.
  Cabin config может отсутствовать у машины без отдельной кабины: ноль по контракту SDK.
  Head config обязателен. Каждый движущийся кадр требует все три канала; NULL,
  неверный тип или неконечное число снимает positionValid.
- Начальное состояние — без позиции. Активность здесь означает активность bridge;
  позиция и paused проверяются отдельно. Во время паузы SDK продолжает frame_start/end:
  heartbeat обновляется, каналы могут сохранять последнюю позицию, но Paused запрещает Auto.
- Load counter растёт при timer_restart и truck configuration (включая удаление).
  Teleport counter — при player.use.ferry/train. Произвольный консольный телепорт
  SDK этим не доказывается; дистанционная эвристика не добавлена. При достижении предела
  счётчиков публикации прекращаются: reader увидит stale, переполнения не происходит.
- Init делает ограниченное чтение версии своего EXE и один вызов SDK log с endpoint.
  В кадровых callbacks нет сети, файлового I/O, выделения heap или ожидания другой стороны.
  Shutdown публикует stopped, unregister выполняется на потоке SDK, handles закрываются.

Host.cpp имитирует SDK в собственном EXE с VERSIONINFO 1.61.1.9; отдельные EXE
1.62 и без ресурса проверяют отказы. Это тест ABI/callbacks/interop, а не эмуляция
работы настоящей игры. Discovery endpoint, нагрузка на игру и точность событий
остаются интеграционными/live-проверками. Установка DLL возможна только на этапе 6.

LegacyTelemetryReader в C# — отдельный явно выбираемый read-only диагностический
адаптер revision 12. Два одинаковых чтения не доказывают атомарность; действительная
версия ETS2 не доказана. Его координаты truck origin помечены только диагностическими
и никогда не передаются в Frames/Auto. Автоматического fallback к legacy нет.
