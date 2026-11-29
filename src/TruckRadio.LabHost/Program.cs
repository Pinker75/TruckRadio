using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using TruckRadio.Application;
using TruckRadio.Domain;

// Internal worker for tools/lab-host/truckradio_lab.py. The wrapper validates the frozen
// package before passing this in-memory catalogue. Direct stdin is NOT a package verifier.
var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
options.Converters.Add(new JsonStringEnumConverter());
try
{
    using var input = JsonDocument.Parse(Console.In.ReadToEnd());
    var root = input.RootElement;
    var catalog = root.GetProperty("catalog");
    var profile = root.GetProperty("profileId").GetString()!;
    var arrays = root.GetProperty("arrayIds").EnumerateArray().Select(e => e.GetString()!).ToArray();
    ApproximateMapProjection projection;
    try { projection = CatalogProjection.ReadForApproximateAuto(catalog, profile, arrays); }
    catch (ArgumentException) { throw new HostError("ProfileSelectionInvalid", "Профиль или выбранные массивы городов несовместимы с каталогом."); }
    var streamRows = catalog.GetProperty("streams").EnumerateArray().ToDictionary(e => e.GetProperty("id").GetString()!);
    var keys = new Dictionary<string, string>(StringComparer.Ordinal);
    foreach (var station in catalog.GetProperty("stations").EnumerateArray())
    {
        var id = station.GetProperty("id").GetString()!;
        var candidate = station.GetProperty("streamIds").EnumerateArray().Select(e => streamRows[e.GetString()!])
            .FirstOrDefault(e => e.GetProperty("status").GetString() == "candidate");
        // For this no-network lab use only the first candidate per station, with shared-address
        // retry identity. Actual multiple-address transport is outside stage 3.
        keys[id] = candidate.ValueKind == JsonValueKind.Undefined ? "unplayable:" + id :
            "address:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(candidate.GetProperty("normalizedUrl").GetString()!)));
    }
    var favorites = new Dictionary<string,string>(StringComparer.Ordinal);
    foreach (var entry in root.GetProperty("favorites").EnumerateObject())
    {
        var id = entry.Value.GetString();
        if (id is null || !projection.Stations.Any(s => s.Id == id && s.RegionId == entry.Name && s.Playable))
            throw new HostError("FavoritesInvalid", "Избранное содержит неизвестную станцию или неверный регион.");
        favorites.Add(entry.Name,id);
    }
    RadioMap map;
    try { map = RadioMap.FromPreparedProjection(projection, keys, favorites); }
    catch (ArgumentException) { throw new HostError("ProfileSelectionInvalid", "Выбранная география содержит конфликтующие или некорректные данные."); }
    var coordinator = new RadioCoordinator(map);
    var parsed = new List<(long At,RadioEvent Event)>();
    long previous = 0, sequence = 0;
    foreach (var command in root.GetProperty("commands").EnumerateArray())
    {
        var at = command.GetProperty("atMs").GetInt64();
        if (at < previous || at > long.MaxValue-300000) throw new HostError("CommandInvalid", "Время команд должно быть неотрицательным и не убывать.");
        previous = at;
        var kind = command.GetProperty("kind").GetString();
        RadioEvent value = kind switch {
            "auto" => new SetAuto(), "play" => new Play(), "stop" => new Stop(), "tick" => new Tick(),
            "manual" => new SelectManual(command.GetProperty("stationId").GetString()!),
            "frame" => Frame(command,++sequence),
            // The loop supplies the actual current generation; this is fake audio only.
            "audio-failed" => new AudioFeedback(-1,AudioFeedbackKind.Failed),
            "audio-playing" => new AudioFeedback(-1,AudioFeedbackKind.Playing),
            "favorites" => new ShowFavorites(),
            _ => throw new HostError("CommandInvalid", "Неизвестная лабораторная команда.")
        };
        parsed.Add((at,value));
    }
    var trace = new List<object>();
    object Snapshot(long at,IReadOnlyList<AudioAction> actions) {
        var state=coordinator.State;
        var diagnostics = new List<object> {
            new { code="GeographyUnverified", message="Координаты карты не проверены. Приблизительный Auto использует ближайшие известные радиозоны." }
        };
        if (favorites.Count==0) diagnostics.Add(new {code="FavoritesEmpty",message="Избранное пусто. Выберите станцию из каталога; Auto доступен без избранного."});
        if (state.Playback==PlaybackState.AllStreamsFailed) diagnostics.Add(new {code="AllStreamsFailed",message="Не удалось запустить станцию в пределах лимита попыток. Автоповтор остановлен; выберите станцию или явно повторите запуск."});
        if (state.Reason=="unknown-or-unplayable-station") diagnostics.Add(new {code="StationUnavailable",message="Станция отсутствует или не имеет допустимого адреса."});
        return new {atMs=at,state,diagnostics,actions};
    }
    trace.Add(Snapshot(0,[]));
    foreach (var (at,value) in parsed) {
        if (value is not ShowFavorites) {
            var inputEvent=value is AudioFeedback feedback ? feedback with { Generation=coordinator.State.Generation } : value;
            coordinator.Dispatch(at,inputEvent);
        }
        else coordinator.Dispatch(at,new Tick());
        trace.Add(Snapshot(at,coordinator.DrainActions()));
    }
    Console.WriteLine(JsonSerializer.Serialize(new {started=true,laboratory=true,actualAudio=false,liveGame=false,
        snapshot=root.GetProperty("snapshot").GetString(), profileId=profile, arrayIds=arrays,
        geographyVerification="unverified", approximateAutoAllowed=true,cityCount=map.Cities.Count,
        stationCount=map.Stations.Count, favoritesCount=favorites.Count,trace},options));
}
catch(Exception error) when (error is HostError or JsonException or ArgumentException or InvalidOperationException or KeyNotFoundException or OverflowException or FormatException)
{
    var failure=error as HostError ?? new HostError("CommandInvalid","Некорректные лабораторные входные данные.");
    Console.WriteLine(JsonSerializer.Serialize(new {started=false,laboratory=true,diagnostics=new[]{new{code=failure.Code,message=failure.Message}}},options));
    Environment.ExitCode=2;
}

static Frames Frame(JsonElement command,long sequence) {
    var x=command.GetProperty("x").GetDouble();var z=command.GetProperty("z").GetDouble();
    if (!double.IsFinite(x)||!double.IsFinite(z)||!double.IsFinite(x*x+z*z)) throw new HostError("CommandInvalid","Координаты должны быть конечными игровыми метрами.");
    var paused=command.TryGetProperty("paused",out var p)&&p.GetBoolean();
    var reset=command.TryGetProperty("positionEvent",out var e) ? e.GetString() switch {
        "Load"=>PositionEvent.Load,"Teleport"=>PositionEvent.Teleport,"None"=>PositionEvent.None,
        _=>throw new HostError("CommandInvalid","Неизвестное событие позиции.") } : PositionEvent.None;
    return new([new("ets2","1.61.1.9",1,"laboratory-replay","laboratory-session",sequence,sequence*250,true,paused,true,x,z,reset)]);
}
sealed record ShowFavorites:RadioEvent;
sealed class HostError(string code,string message):Exception(message) {public string Code {get;}=code;}
