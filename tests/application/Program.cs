using System.Text.Json;
using System.Text.Json.Serialization;
using TruckRadio.Application;
using TruckRadio.Domain;

if (args.Length is not (1 or 2)) throw new ArgumentException("Pass workspace root and optional evidence directory");
var root = Path.GetFullPath(args[0]);
var evidenceDirectory = args.Length == 2 ? Path.GetFullPath(args[1]) : Path.Combine(root, "lab/stage3a");
if (!evidenceDirectory.StartsWith(Path.Combine(root, "lab") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
    throw new ArgumentException("Evidence directory must stay inside workspace lab");
var checks = new List<object>();
var traces = new List<object>();
void Check(string name, Action test)
{
    test(); checks.Add(new { name, passed = true }); Console.WriteLine("PASS " + name);
}

Check("01-no-game-no-false-session", () =>
{
    var h = new Harness(); h.Send(new SetAuto()); h.Send(new Play()); h.Send(new Frames([]));
    Harness.Assert(h.State.Connection == ConnectionState.Disconnected && h.Plays.Count == 0, "no source cannot play Auto");
});
Check("02-waiting-for-driving", () =>
{
    var h = new Harness(); h.Auto(); h.Frame(0, active: false);
    Harness.Assert(h.State.Connection == ConnectionState.WaitingForDriving && h.Plays.Count == 0, "inactive source");
});
Check("03-pause-resume-and-frozen-game-position", () =>
{
    var h = new Harness(); h.Auto(); h.Frame(0); h.Playing();
    h.Frame(10000, paused: true); var count = h.Plays.Count;
    for (var i = 0; i < 20; i++) h.Frame(10000, paused: true);
    Harness.Assert(h.State.Connection == ConnectionState.Paused && h.Plays.Count == count, "pause with live heartbeat");
    h.Frame(10000); h.Frame(10000); Harness.Assert(h.Plays.Count == count, "resume gate");
    h.Frame(10000); Harness.Assert(h.State.Connection == ConnectionState.Driving && h.State.RegionId == "b", "resume third frame");
});
Check("04-load-and-third-frame-transition", () =>
{
    var h = new Harness(); h.Auto(); h.Frame(0); h.Playing(); var count = h.Plays.Count;
    h.Frame(5000, positionEvent: PositionEvent.Load); h.Frame(10000);
    Harness.Assert(h.Plays.Count == count, "no intermediate load station");
    h.Frame(10000); Harness.Assert(h.Plays.Count == count + 1 && h.State.RegionId == "b", "third coherent frame");
});
Check("05-exit-clears-source", () =>
{
    var h = new Harness(); h.Auto(); h.Frame(0); h.Send(new Frames([]));
    Harness.Assert(h.State.Connection == ConnectionState.Disconnected, "explicit source disappearance");
});
Check("06-crash-and-stale-within-3250ms", () =>
{
    var h = new Harness(); h.Auto(); h.Frame(0); var count = h.Plays.Count;
    h.Advance(3000); Harness.Assert(h.State.Connection == ConnectionState.Driving, "strict stale boundary");
    h.Advance(250); Harness.Assert(h.State.Connection == ConnectionState.Stale && h.Plays.Count == count, "stale no play");
});
Check("07-reconnect-preserves-manual", () =>
{
    var h = new Harness(); h.Send(new SelectManual("a2")); h.Playing();
    h.Frame(0); h.Send(new Frames([])); h.Frame(10000); h.Frame(10000); h.Frame(10000);
    Harness.Assert(h.State.Mode == SelectionMode.Manual && h.State.StationId == "a2" && h.Plays.Count == 1, "manual survives reconnect and border");
});
Check("08-unknown-version-and-other-game", () =>
{
    foreach (var frame in new[] { Harness.Raw(1, 0) with { GameVersion = "1.13.0" }, Harness.Raw(1, 0) with { GameVersion = "2.0" }, Harness.Raw(1, 0) with { GameVersion = "invalid" }, Harness.Raw(1, 0) with { Game = "ats" }, Harness.Raw(1, 0) with { ProtocolVersion = 2 } })
    {
        var h = new Harness(); h.Auto(); h.Send(new Frames([frame]));
        Harness.Assert(h.State.Connection == ConnectionState.Incompatible && h.Plays.Count == 0, "version/game/protocol rejected");
    }
});
Check("09-source-conflict-explicit-selection", () =>
{
    var h = new Harness(); h.Auto();
    h.Send(new Frames([Harness.Raw(1, 0), Harness.Raw(1, 10000) with { SourceId = "second" }]));
    Harness.Assert(h.State.Connection == ConnectionState.Ambiguous && h.Plays.Count == 0, "two sources frozen");
    h.Send(new SelectSource("second"));
    for (var i = 1; i <= 3; i++) h.Send(new Frames([Harness.Raw(i, 0), Harness.Raw(i, 10000) with { SourceId = "second" }]), i * 250);
    Harness.Assert(h.State.Connection == ConnectionState.Driving && h.State.RegionId == "b", "explicit source deterministic");
});
Check("10-profile-change-resets-position-and-old-audio", () =>
{
    var h = new Harness(); h.Auto(); h.Frame(0); var old = h.State.Generation;
    h.Send(new ChangeMap(Harness.Map("ets2:profile:quper-260"))); h.Send(new AudioFeedback(old, AudioFeedbackKind.Playing));
    var count = h.Plays.Count; h.Frame(10000); h.Frame(10000);
    Harness.Assert(h.Plays.Count == count && h.State.Connection != ConnectionState.Driving, "profile gate");
    h.Frame(10000); Harness.Assert(h.Plays.Count == count + 1 && h.State.RegionId == "b", "profile third frame");
});
Check("11-teleport-duplicate-and-invalid-frame-reset-gate", () =>
{
    var h = new Harness(); h.Auto(); h.Frame(0); var count = h.Plays.Count;
    var teleport = h.Frame(5000, positionEvent: PositionEvent.Teleport);
    h.Send(new Frames([teleport])); // must not count twice
    h.Frame(10000); h.Frame(double.NaN); h.Frame(10000); h.Frame(10000);
    Harness.Assert(h.Plays.Count == count, "invalid and duplicate reset consecutive frames");
    h.Frame(10000); Harness.Assert(h.Plays.Count == count + 1 && h.State.RegionId == "b", "third after reset");
});
Check("12-zero-world-position-is-valid", () =>
{
    var h = new Harness(); h.Auto(); h.Frame(0);
    Harness.Assert(h.State.Connection == ConnectionState.Driving && h.State.StationId == "a1" && h.State.Q == 0, "origin valid");
});
Check("13-duplicates-and-frozen-heartbeat-do-not-refresh-source", () =>
{
    var h = new Harness(); h.Auto(); var f = h.Frame(0);
    for (var i = 1; i <= 13; i++) h.Send(new Frames([f with { Sequence = i + 1 }]), 250 + i * 250);
    Harness.Assert(h.State.Connection == ConnectionState.Stale && h.Plays.Count == 1, "heartbeat must advance");
});
Check("14-old-session-cannot-return-after-new-session", () =>
{
    var h = new Harness(); h.Auto(); var old = h.Frame(0);
    for (var i = 1; i <= 3; i++) h.Send(new Frames([Harness.Raw(i, 10000) with { SessionId = "new" }]), 250 + i * 250);
    Harness.Assert(h.State.RegionId == "b", "new session accepted"); var count = h.Plays.Count;
    h.Send(new Frames([old with { Sequence = 100, Heartbeat = 10000 }]), 1250);
    Harness.Assert(h.State.Connection != ConnectionState.Driving && h.Plays.Count == count, "retired session rejected");
});
Check("15-ten-minute-border-replay-and-sustained-improvement", () =>
{
    var h = new Harness(); h.Auto(); h.Frame(0); h.Playing(); var initial = h.Plays.Count;
    for (var i = 0; i < 2400; i++) h.Frame(i % 2 == 0 ? 5100 : 5250);
    Harness.Assert(h.Plays.Count == initial, "600 seconds below threshold no transitions");
    var at = h.Now + 250; h.Frame(6000);
    for (var i = 0; i < 11; i++) h.Frame(6000);
    Harness.Assert(h.Plays.Count == initial, "hold before three seconds");
    h.Frame(6000);
    Harness.Assert(h.Plays.Count == initial + 1 && h.Plays.Last().AtMilliseconds == at+3000 && h.State.RegionId == "b", "switch after three seconds");
    for (var i = 0; i < 8; i++) h.Frame(6000);
    Harness.Assert(h.Plays.Count == initial + 1, "one transition");
    traces.Add(new { scenario = "border-600s", frames = 2400, belowThresholdTransitions = 0, aboveThresholdTransitions = 1, transitionAtMilliseconds = at+3000 });
});
Check("16-healthy-current-station-holds", () =>
{
    var map = new RadioMap("ets2:profile:dlc", [new("ca", "a", "a", -2900, 100), new("cb", "b", "b", 1975, 100)],
        [new("a"), new("b")], [new("a1", "a"), new("b1", "b")]);
    var h = new Harness(map); h.Send(new SelectManual("a1")); h.Frame(100, z: 100); h.Send(new SetAuto());
    Harness.Assert(h.State.StationId == "a1" && h.Plays.Count == 1, "healthy signal holds");
});
Check("17-unknown-location-fallback-preserves-q-and-noise", () =>
{
    var h = new Harness(); h.Auto(); h.Frame(50000);
    Harness.Assert(h.State.Playback == PlaybackState.NoStation && h.Plays.Count == 0, "zero signal is not offered to Auto");
    h.Send(new SelectManual("b1"));
    Harness.Assert(h.State.RegionId == "b" && h.State.Q > 1 && h.Plays.Single().Levels!.NoiseVolume == 1, "manual distant station retains distance and full static");
    h.Frame(51000); Harness.Assert(h.Plays.Count == 1, "manual selection remains held");
    traces.Add(new { scenario = "unknown-mod-location", state = h.State, actions = h.Actions.Take(4).ToArray() });
});
Check("18-empty-geography-no-local-choice", () =>
{
    var map = new RadioMap("ets2:profile:dlc", [], [new("a")], [new("g1", "global")]);
    var h = new Harness(map); h.Auto(); h.Frame(0);
    Harness.Assert(h.State.Playback == PlaybackState.NoStation && h.Plays.Count == 0, "empty safe");
    h.Send(new SelectManual("g1")); Harness.Assert(h.Plays.Count == 1, "manual global available");
});
Check("19-empty-region-stations-and-favorite", () =>
{
    var map = new RadioMap("ets2:profile:dlc", [new("c", "town", "a", 0, 0)], [new("a")], [], favorites: new Dictionary<string, string>());
    var h = new Harness(map); h.Auto(); h.Frame(0);
    Harness.Assert(h.State.Reason == "no-playable-local-station" && h.Plays.Count == 0, "no station list safe");
});
Check("20-retry-delays-cap-quarantine-no-hot-loop", () =>
{
    var map = new RadioMap("ets2:profile:dlc", [], [new("a")], [new("a1", "a")]);
    var h = new Harness(map); h.Send(new SelectManual("a1")); h.Fail();
    h.Advance(999); Harness.Assert(h.Plays.Count == 1, "first retry not early"); h.Advance(1); h.Fail();
    h.Advance(1999); Harness.Assert(h.Plays.Count == 2, "second retry not early"); h.Advance(1); h.Fail();
    Harness.Assert(h.Plays.Count == 3 && h.State.Playback == PlaybackState.AllStreamsFailed, "three attempts total");
    for (var i = 0; i < 400; i++) h.Advance(1000);
    Harness.Assert(h.Plays.Count == 3, "no auto restart after quarantine elapsed");
    h.Send(new Play()); Harness.Assert(h.Plays.Count == 4, "explicit retry after quarantine");
    traces.Add(new { scenario = "retry-cap", attempts = h.Plays.Select(a => new { a.AtMilliseconds, a.Generation }).ToArray() });
});
Check("21-failover-stays-in-region-and-three-alternatives-limit", () =>
{
    var h = new Harness(Harness.Map(stations: 5)); h.Send(new SelectManual("a1"));
    for (var i = 0; i < 4; i++) { h.Fail(); h.Advance(1000); h.Fail(); h.Advance(2000); h.Fail(); }
    Harness.Assert(h.Plays.Count == 12 && h.Plays.Select(a => a.StationId).Distinct().SequenceEqual(new[] { "a1", "a2", "a3", "a4" }), "initial plus three alternatives only");
    Harness.Assert(h.State.Playback == PlaybackState.AllStreamsFailed && h.Plays.All(a => a.RegionId == "a"), "no region oscillation");
});
Check("22-address-aliases-share-budget-and-quarantine", () =>
{
    var map = new RadioMap("ets2:profile:dlc", [], [new("a")], [new("a1", "a"), new("a2", "a"), new("a3", "a")],
        new Dictionary<string, string> { ["a1"] = "same-stream", ["a2"] = "same-stream", ["a3"] = "other-stream" });
    var h = new Harness(map); h.Send(new SelectManual("a1")); h.Fail(); h.Advance(1000); h.Fail(); h.Advance(2000); h.Fail();
    Harness.Assert(h.State.StationId == "a3" && h.Plays.All(a => a.StationId != "a2"), "alias cannot bypass quarantine");
});
Check("23-stop-cancels-retry-and-old-success", () =>
{
    var h = new Harness(); h.Send(new SelectManual("a1")); var old = h.State.Generation; h.Fail(); h.Send(new Stop());
    h.Advance(10000); h.Send(new AudioFeedback(old, AudioFeedbackKind.Playing));
    h.Frame(10000); h.Send(new SetAuto());
    Harness.Assert(h.Plays.Count == 1 && h.State.Playback == PlaybackState.Stopped && !h.State.PlayRequested, "stop remains explicit");
});
Check("24-new-selection-cancels-old-failure-and-retry", () =>
{
    var h = new Harness(); h.Send(new SelectManual("a1")); var old = h.State.Generation; h.Fail(); h.Send(new SelectManual("b1"));
    var current = h.State.Generation; h.Advance(5000); h.Send(new AudioFeedback(old, AudioFeedbackKind.Failed)); h.Send(new AudioFeedback(old, AudioFeedbackKind.Playing));
    Harness.Assert(h.Plays.Count == 2 && h.State.StationId == "b1" && h.State.Generation == current, "last selection wins");
});
Check("25-auto-retries-freeze-on-stale-and-pause", () =>
{
    var h = new Harness(); h.Auto(); h.Frame(0); var old = h.State.Generation; h.Frame(0, paused: true);
    h.Send(new AudioFeedback(old, AudioFeedbackKind.Failed)); h.Advance(5000);
    Harness.Assert(h.Plays.Count == 1, "paused Auto recovery frozen");
    h.Frame(0); h.Frame(0); h.Frame(0); h.Send(new Tick());
    Harness.Assert(h.Plays.Count == 2, "retry after coherent resume");
    h.Advance(3250); h.Fail(); h.Advance(2000);
    Harness.Assert(h.State.Connection == ConnectionState.Stale && h.Plays.Count == 2, "stale recovery frozen");
});
Check("26-failed-generation-cannot-succeed-during-retry", () =>
{
    var h = new Harness(); h.Send(new SelectManual("a1")); var failed = h.State.Generation; h.Fail();
    h.Send(new AudioFeedback(failed, AudioFeedbackKind.Playing));
    Harness.Assert(h.State.Playback == PlaybackState.RetryWaiting, "failed generation obsolete");
});
Check("27-quarantine-boundary-and-explicit-retry", () =>
{
    var h = new Harness(new RadioMap("ets2:profile:dlc", [], [new("a")], [new("a1", "a")]));
    h.Send(new SelectManual("a1")); h.Fail(); h.Advance(1000); h.Fail(); h.Advance(2000); h.Fail();
    h.Advance(299999); h.Send(new Play()); Harness.Assert(h.Plays.Count == 3, "quarantine holds at 299999");
    h.Advance(1); h.Send(new Play()); Harness.Assert(h.Plays.Count == 4, "quarantine expires at 300000");
});
Check("28-lost-reception-cannot-revive-from-volume-feedback", () =>
{
    var h = new Harness(); h.Send(new SelectManual("a1")); h.Playing(0.2); h.Frame(20000);
    var last = h.Actions.Last(a => a.Kind == AudioActionKind.Reception);
    var levels = last.Levels!;
    Harness.Assert(last.Q > 1 && levels.Deterioration >= .90 && levels.PlayerVolume == 0 && levels.PlayerGain == 0, "lost reception stays silent regardless of previous actual volume");
});
Check("29-thousand-mixed-events-preserve-last-selection", () =>
{
    var h = new Harness(); string? expected = null; var stopped = false;
    for (var i = 0; i < 1000; i++)
    {
        switch (i % 5)
        {
            case 0: expected = i % 2 == 0 ? "a1" : "b1"; h.Send(new SelectManual(expected)); stopped = false; break;
            case 1: h.Frame(i % 2 == 0 ? 0 : 10000); break;
            case 2: h.Send(new SetVolume((i % 10) / 10.0)); break;
            case 3: h.Send(new AudioFeedback(-1, AudioFeedbackKind.Playing)); break;
            case 4: h.Send(new Stop()); stopped = true; break;
        }
        Harness.Assert(h.State.StationId == expected && h.State.PlayRequested != stopped, "last user intent at event " + i);
    }
    Harness.Assert(h.Actions.Zip(h.Actions.Skip(1)).All(p => p.First.Order < p.Second.Order), "serialized output order");
    traces.Add(new { scenario = "1000-mixed-events", events = 1000, final = h.State, audioActions = h.Actions.Count });
});
Check("30-parallel-dispatch-serializes-1000-inputs", () =>
{
    var c = new RadioCoordinator(Harness.Map());
    Parallel.For(0, 1000, i => c.Dispatch(0, new SetVolume((i % 10) / 10.0)));
    Harness.Assert(c.State.EventOrder == 1000, "no lost events under concurrency");
});
Check("31-replay-is-deterministic-and-preserves-equal-time-order", () =>
{
    var entries = new ReplayEntry[] { new(0, new SelectManual("a1")), new(0, new Stop()), new(0, new SelectManual("b1")), new(250, new Frames([Harness.Raw(1, 0)])) };
    var first = Replay.Run(new(Harness.Map()), entries); var second = Replay.Run(new(Harness.Map()), entries);
    Harness.Assert(JsonSerializer.Serialize(first) == JsonSerializer.Serialize(second) && first.Last().State.StationId == "b1", "replay exact order");
    traces.Add(new { scenario = "same-time-replay", observations = first });
});
Check("32-invalid-inputs-and-explicit-profile-only", () =>
{
    var h = new Harness(); h.Send(new Tick(), 1);
    Harness.Reject(() => h.Send(new Tick(), 0)); Harness.Reject(() => h.Send(new SetVolume(double.NaN)));
    Harness.Reject(() => h.Send(new Frames([], 1)));
    Harness.Reject(() => new RadioMap("ats", [], [], []));
    Harness.Reject(() => new RadioMap("ets2:profile:dlc", [new("c", "a", "a", double.NaN, 0)], [new("a")], []));
});

Check("33-manual-rate-limit-preserves-explicit-selection", () =>
{
    var h = new Harness();
    for (var i = 0; i < 4; i++) h.Send(new SelectManual("a1"));
    Harness.Assert(h.State.StationId == "a1" && h.Plays.Count == 3 && h.State.Playback == PlaybackState.AddressQuarantined,
        "rate limit is diagnosed, not a silent manual choice replacement");
});

Check("34-prepared-catalog-integrates-with-both-unverified-profiles", () =>
{
    // run_checks.py verifies the complete package before starting this executable.
    var directory = Path.Combine(root, "data/catalogs/ets2");
    using var pointer = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "current.json")));
    using var data = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "snapshots", pointer.RootElement.GetProperty("snapshot").GetString()!, "catalog.json")));
    foreach (var profile in new[] { "ets2:profile:dlc", "ets2:profile:quper-260" })
    {
        var projection = CatalogProjection.ReadForApproximateAuto(data.RootElement, profile, ["ets2:array:cities_fr"]);
        var keys = projection.Stations.ToDictionary(s => s.Id, s => "fixture-stream:" + s.Id);
        var h = new Harness(RadioMap.FromPreparedProjection(projection, keys)); h.Auto();
        var city = projection.Cities[0]; h.Frame(city.X, z: city.Z);
        Harness.Assert(h.State.Connection == ConnectionState.Driving && h.State.RegionId == city.RegionId && h.State.Q == 0 && h.Plays.Count == 1,
            "unverified geography does not block Auto for " + profile);
    }
});
Check("35-exhausted-Auto-keeps-geographic-selection-active", () =>
{
    var h = new Harness(); h.Auto(); h.Frame(0); h.Fail(); h.Fail();
    Harness.Assert(h.State.Playback == PlaybackState.WaitingForStations && h.Plays.Count == 2, "one attempt per address then waiting");
    h.Frame(10000);
    Harness.Assert(h.Plays.Count == 3 && h.State.StationId == "b1", "new zone bypasses old waiting without Play");
});
Check("36-pause-cancels-inflight-and-defers-next-alternative", () =>
{
    var h = new Harness(); h.Auto(); h.Frame(0);long old=h.State.Generation;
    h.Frame(0, paused: true);h.Send(new AudioFeedback(old,AudioFeedbackKind.Failed));
    Harness.Assert(h.Plays.Count == 1, "no alternate play during pause");
    h.Frame(0); h.Frame(0); h.Frame(0); h.Send(new Tick());
    Harness.Assert(h.Plays.Count == 2 && h.State.StationId == "a2", "alternative after resume gate");
});
Check("37-retry-respects-current-station-radius", () =>
{
    var map = new RadioMap("ets2:profile:dlc", [new("ca", "a", "a", 0, 0)], [new("a")],
        [new("a1", "a", true, 0.25), new("a2", "a")]);
    var h = new Harness(map); h.Auto(); h.Frame(0); h.Fail(); h.Frame(3000); h.Advance(1000);
    Harness.Assert(h.State.StationId == "a2" && h.Plays.Last().StationId == "a2", "out of radius address not retried");
});
Check("38-rate-window-expires-at-60000ms-without-quarantine", () =>
{
    var h = new Harness();
    for (var i = 0; i < 3; i++) { h.Send(new SelectManual("a1")); h.Send(new Stop()); }
    h.Send(new SelectManual("a1"), 60000);
    Harness.Assert(h.Plays.Count == 4 && h.State.Playback == PlaybackState.Buffering, "rolling attempt window expires");
});

Check("39-load-cancels-buffering-generation-before-old-success", () =>
{
    var h = new Harness(); h.Auto(); h.Frame(0); var old = h.State.Generation;
    h.Frame(5000, positionEvent: PositionEvent.Load);
    h.Send(new AudioFeedback(old, AudioFeedbackKind.Playing));
    Harness.Assert(h.State.Playback != PlaybackState.Playing && h.State.Generation != old, "pending pre-load play obsolete");
    h.Frame(10000); h.Frame(10000);
    Harness.Assert(h.State.StationId == "b1" && h.Plays.Count == 2, "no intermediate station play");
});
Check("40-source-choice-cancels-buffering-generation", () =>
{
    var h = new Harness(); h.Auto(); h.Frame(0); var old = h.State.Generation;
    h.Send(new SelectSource("second")); h.Send(new AudioFeedback(old, AudioFeedbackKind.Playing));
    Harness.Assert(h.State.Generation != old && h.State.Playback != PlaybackState.Playing, "old source pending play cancelled");
});
Check("41-success-starts-new-failure-episode-without-resetting-budget", () =>
{
    var h = new Harness(); h.Send(new SelectManual("a1")); h.Fail(); h.Advance(1000); h.Fail(); h.Advance(2000); h.Playing();
    h.Advance(61000); h.Fail();
    Harness.Assert(h.State.Playback == PlaybackState.RetryWaiting && h.State.StationId == "a1", "stable successful connection gets new bounded recovery");
    h.Advance(1000); Harness.Assert(h.Plays.Count == 4 && h.State.StationId == "a1", "new episode first retry delay");
    var rapid = new Harness(); rapid.Send(new SelectManual("a1")); rapid.Playing(); rapid.Fail();
    rapid.Advance(1000); rapid.Playing(); rapid.Fail(); rapid.Advance(1000); rapid.Playing(); rapid.Fail(); rapid.Advance(1000);
    Harness.Assert(rapid.Plays.Count(a => a.StationId == "a1") == 3, "success cannot evade rolling three attempts");
});

Check("42-unrepresentable-position-or-q-is-diagnosed-without-crash", () =>
{
    var h = new Harness(); h.Auto(); h.Frame(double.MaxValue);
    Harness.Assert(h.State.Connection != ConnectionState.Driving && h.Plays.Count == 0, "finite but overflowing position rejected");
    var map = new RadioMap("ets2:profile:dlc", [new("tiny", "town", "a", 0, 0, double.Epsilon)], [new("a")], [new("a1", "a")]);
    var extreme = new Harness(map); extreme.Auto(); extreme.Frame(1);
    Harness.Assert(extreme.State.Connection != ConnectionState.Driving && extreme.State.Reason == "unrepresentable-position-or-reception" && extreme.Plays.Count == 0,
        "overflowing q becomes diagnostic state");
});

var options = new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
options.Converters.Add(new JsonStringEnumConverter());
AutoRecoveryChecks.Run(Check);
AutoSelectionChecks.Run(Check);
ReceptionPauseChecks.Run(Check);

var output = new { passed = true, scenarios = checks.Count, stateScenarios = 12, syntheticOnly = true, liveGameTested = false,
    actualAudioTested = false, concurrentMmfTested = false, checks, traces };
var lab = evidenceDirectory; Directory.CreateDirectory(lab);
File.WriteAllText(Path.Combine(lab, "application-results.json"), JsonSerializer.Serialize(output, options) + "\n");
Console.WriteLine(JsonSerializer.Serialize(new { output.passed, output.scenarios, output.stateScenarios }));

sealed class Harness
{
    public RadioCoordinator Coordinator { get; }
    public long Now { get; private set; }
    private long sequence;
    public List<AudioAction> Actions { get; } = [];
    public List<AudioAction> Plays => Actions.Where(a => a.Kind == AudioActionKind.Play).ToList();
    public CoordinatorSnapshot State => Coordinator.State;
    public Harness(RadioMap? map = null,Func<int,int>? chooseStation=null) => Coordinator = new(map ?? Map(),chooseStation??(_=>0));
    public void Send(RadioEvent input, long? at = null)
    {
        var time = at ?? Now; Coordinator.Dispatch(time, input); Now = time; Actions.AddRange(Coordinator.DrainActions());
    }
    public void Auto() { Send(new SetAuto()); Send(new Play()); }
    public TelemetryFrame Frame(double x, double z = 0, bool active = true, bool paused = false, PositionEvent positionEvent = PositionEvent.None)
    {
        var f = Raw(++sequence, x) with { Z = z, Active = active, Paused = paused, PositionEvent = positionEvent };
        Send(new Frames([f]), Now + 250); return f;
    }
    public void Advance(long milliseconds) => Send(new Tick(), Now + milliseconds);
    public void Fail() => Send(new AudioFeedback(State.Generation, AudioFeedbackKind.Failed));
    public void Playing(double volume = 1) => Send(new AudioFeedback(State.Generation, AudioFeedbackKind.Playing, volume));
    public static TelemetryFrame Raw(long seq, double x) => new("ets2", "1.61.1.9", 1, "source", "session", seq, seq * 250, true, false, true, x, 0);
    public static RadioMap Map(string profile = "ets2:profile:dlc", int stations = 2) => new(profile,
        [new("ca", "towna", "a", 0, 0), new("cb", "townb", "b", 10000, 0)], [new("a"), new("b")],
        Enumerable.Range(1, stations).Select(i => new RadioCandidate("a" + i, "a")).Append(new("b1", "b")));
    public static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }
    public static void Reject(Action action)
    {
        try { action(); } catch (ArgumentException) { return; }
        throw new Exception("Expected input rejection");
    }
}
