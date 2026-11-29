using System.IO;
using System.Text.Json;
using TruckRadio.Audio;

namespace TruckRadio.Desktop;

public sealed class AudioFailureJournal(string root)
{
    private string? path;
    private int entries;
    public string? FilePath => path;
    public string Record(AudioFailure failure)
    {
        try {
            if (path is null) {
                var folder = Path.Combine(root, "lab/stage4c-audio/logs"); Directory.CreateDirectory(folder);
                path = Path.Combine(folder, $"audio-{DateTime.UtcNow:yyyyMMddTHHmmssfff}-{Environment.ProcessId}-{Guid.NewGuid():N}.jsonl");
            }
            if (entries < 64) {
                var line = JsonSerializer.Serialize(new { at = DateTimeOffset.UtcNow, pid = Environment.ProcessId, failure });
                if (!BoundedLog.Append(Path.GetDirectoryName(path)!, path, line)) return "Журнал записать не удалось";
                entries++;
            }
            return "Журнал: " + Path.GetFileName(path);
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
            return "Журнал записать не удалось";
        }
    }
    public static string Describe(AudioFailure failure) => failure.Stage switch {
        "output-open" => "Не удалось открыть аудиоустройство",
        "decoder-init" => "Не удалось запустить аудиодвижок",
        "format-selection" => "У станции указан адрес HLS (.m3u8), а выбран MP3/AAC. Выберите формат HLS",
        "format-detection" => failure.Code switch {
            "UNSUPPORTED_OGG"=>"Поток Ogg пока не поддерживается",
            "UNSUPPORTED_FLAC"=>"Поток FLAC пока не поддерживается",
            "NOT_AUDIO_HTML"=>"Сервер вернул веб-страницу вместо радио",
            "FORMAT_TIMEOUT"=>"Не удалось определить формат за отведённое время",
            _=>"Не удалось определить поддерживаемый формат потока"
        },
        "output-write" => "Ошибка вывода звука на устройство",
        "transport" => failure.Code switch {
            "STREAM_RESPONSE_TIMEOUT" => "Сервер станции не ответил за отведённое время. Попробуйте ещё раз или выберите другую станцию",
            "STREAM_DATA_TIMEOUT" => "Сервер ответил, но не прислал звук за отведённое время",
            _ => "Не удалось получить радиопоток"
        },
        "source-policy" => "Адрес потока отклонён проверкой",
        "decoder" or "decoder-start" or "pcm-callback" => "Декодер не смог воспроизвести поток; проверьте выбранный формат",
        "startup-diagnostic" => "Звук отключён в проверке запуска",
        "catalog-load" => "Не удалось загрузить локальный каталог",
        "map-selection" => "Не удалось применить выбранную географию",
        _ => "Ошибка управления воспроизведением"
    };
}
