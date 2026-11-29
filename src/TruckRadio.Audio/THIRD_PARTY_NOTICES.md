# Происхождение компонентов 4А

Дополнение 4Б: ReceptionMixer.cs переносит расписание/огибающие из Local Radio
main.js, commit 58596d4dcc2eca65694ece5cd22300f18f3d8cda (Koenvh1 and contributors).
Производный файл сохранён под MPL-2.0, полный текст — LICENSE.MPL-2.0.md.
Процедурный PRNG white-noise generator не использует чужих аудиозаписей;
исходные whitestatic/switch MP3 не включены и не перекодировались.
Лицензия всего проекта этим дополнением не меняется.

ControlledHttp/ControlledInput перенесены из собственных прототипов lab/stage1/Probe,
с доработкой lifecycle/diagnostics. Application/Domain не скопированы и не изменены;
используются как project references с прежними notices.

LibVLCSharp 3.10.2: неизменённая локальная сборка
lab/stage1/.tools/libvlcsharp/lib/net10.0/LibVLCSharp.dll.
Полный сохранённый LGPL-2.1 notice: references/licenses/LibVLCSharp.txt,
package metadata: lab/stage1/evidence/licenses/LibVLCSharp-3.10.2.nuspec.

LibVLC 3.0.24: существующий сокращённый x64 комплект
lab/stage1/.tools/vlc-audio-min-v2. Точные 15 paths/hashes и материалы:
lab/stage1/evidence/audio-min-manifest.json,
audio-min-license-summary.md и licenses/vlc-3.0.24-COPYING.LIB.
Новый сервис проверяет эти hashes и набор до загрузки; источники/условия сохранены
этапом 1, новые native files в комплект не добавлены.

Тестовые тоны/медиа — прежние искусственные fixtures lab/stage1/media/generated,
их происхождение и hashes: lab/stage1/evidence/media-manifest.json.
Музыка/эфиры пользователя не записываются. В тестах собственный PCM capture,
без воспроизведения на устройстве и без обращения к публичным радиостанциям.

Это личная лаборатория, не clearance на распространение. Полный dependency/SBOM,
static contrib notices/source offer, native advisories и переносимость остаются
критериями этапа 7. Лицензия всего нового проекта этим файлом не назначается.
