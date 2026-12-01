# Происхождение компонентов TruckRadio

**Русский** · [English](docs/en/third-party-notices.md)

Новые части TruckRadio, включая новый код, тесты, инструменты, документацию и данные, распространяются под Mozilla Public License 2.0, если для конкретного материала не указаны другие условия. Полный текст находится в корневом `LICENSE`. Условия и уведомления сторонних компонентов сохраняются.

Пути в таблице относятся к исходному комплекту. В переносимом пакете тексты лицензий и runtime notices находятся в `licenses`, условия модуля телеметрии — в папке «Подключение телеметрии ETS2», а MPL-каталога — также в `data/catalogs/ets2`. Соответствующие исходники предоставляются отдельным комплектом выпуска.

| Компонент | Версия или источник | Условия и материалы |
| --- | --- | --- |
| ETS2 Local Radio, Koenvh1 и участники | Коммит `58596d4dcc2eca65694ece5cd22300f18f3d8cda` | MPL-2.0. Исходный текст в `data/catalogs/ets2/upstream-LICENSE.md`, происхождение в `data/catalogs/ets2/NOTICES.md` |
| Каталог и производные расчёты | Преобразования данных и адаптация частей Local Radio | Уведомления в Domain, Audio и каталогах. Изменённые MPL-части должны поставляться с доступными соответствующими исходниками |
| Звуковые эффекты Local Radio | `whitestatic.mp3`, `radio_switch.mp3` из того же коммита | Происхождение в `data/audio/local-radio/README.md`. MP3 и инструмент подготовки PCM сохраняются вместе с уведомлениями |
| Код расчёта головы в bridge | Адаптация SCS client Hans / Local Radio | MIT notice в `src/TruckRadio.TelemetryBridge/upstream-LICENSE.txt` |
| SCS Telemetry SDK | Заголовки SDK 1.16 | Разрешительный текст SCS Software в `src/TruckRadio.TelemetryBridge/scs-sdk-LICENSE.txt` |
| LibVLCSharp | 3.10.2, source commit `3082c09ca955131c705fc4767fde03e9c4a14999` | LGPL-2.1-or-later, текст в `lab/stage1/evidence/licenses/LibVLCSharp-3.10.2-LICENSE` |
| LibVLC и выбранные модули | 3.0.24 | Уведомления и результаты проверки лицензий модулей в `lab/stage1/evidence/audio-min-license-summary.md`, точные DLL и хеши в `audio-min-manifest.json` рядом |
| Исходные зависимости native-компонентов | Release-рецепты VLC 3.0.24, включая условные ветви | Исходники и SHA-256 поставляются в `third-party-sources`, уведомления — в `licenses/native-dependencies` |
| Инструментарий и runtime bridge | llvm-mingw 20261104 UCRT x86_64 | Копии уведомлений LLVM/MinGW находятся в `licenses/bridge`, происхождение и SHA-256 — в `SOURCES.json` рядом |
| .NET runtime и WindowsDesktop | 10.0.15 | Точные MIT и third-party notices из используемых runtime NuGet-пакетов находятся в `licenses/runtime`, источники и хеши в `SOURCES.json` рядом |
| FFmpeg | Инструмент подготовки звукового кэша | Его текст лицензии относится к инструменту. Состав встроенных зависимостей VLC проверяется самостоятельно |

Первичный ETS2 Local Radio доступен в исходном репозитории. [Исходный проект](https://github.com/Koenvh1/ets2-local-radio)

Обязательства по изменённым MPL-файлам описаны в документации Mozilla. [MPL FAQ](https://www.mozilla.org/en-US/MPL/2.0/FAQ/)

Пересборка single-file TruckRadio с изменённой LibVLCSharp проверена на .NET 10, инструкция находится в `docs/binding-rebuild.md`. Тестовый `tools/release/binding-rebuild/ReplacementProbe.cs` распространяется под LGPL-2.1-or-later. Для native-компонентов подготовлен расширенный набор исходных зависимостей release-рецептов VLC, описанный в `docs/native-sources.md`. Полная пересборка VLC из него пока не выполнялась. Применимые условия доступности исходников и перелинковки определяются лицензией. [LGPL 2.1](https://www.gnu.org/licenses/old-licenses/lgpl-2.1.en.html)

Карты и моды ETS2 используются для сопоставления географии. Права на распространение архивов модов из этого не следуют. Публичный комплект должен включать отобранные исходники и данные с сохранённым происхождением.
