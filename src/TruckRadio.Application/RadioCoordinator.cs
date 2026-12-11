using TruckRadio.Domain;

namespace TruckRadio.Application;

/// <summary>One serialized event processor. Outbox only; never calls an audio engine or the game.</summary>
public sealed class RadioCoordinator
{
    private readonly object gate = new();
    private readonly Queue<AudioAction> outbox = new();
    private readonly TelemetryTracker telemetry = new();
    private readonly RecoveryBudget budget = new();
    private readonly Func<int,int> chooseStation;
    private readonly HashSet<string> failedKeys = new(StringComparer.Ordinal);
    private readonly HashSet<string> failedRetuneKeys = new(StringComparer.Ordinal);
    private RadioMap map;
    private Dictionary<string,RadioCandidate> stationIndex;
    private HashSet<string> favoriteStationIds=[];
    private CoverageResult? coverage;
    private long now, eventOrder, actionOrder, generation;
    private string? stationId, regionId, recoveryRegion;
    private const double FavoriteThreshold = .60;
    private const int FavoriteDwellMs = 5000;
    private (string StationId, long Since, int Dwell)? strongerStation;
    private double volume = 1, actualVolume = 1, randomSample = 0.5;
    private double? q;
    private bool requested, outstanding, needsAlternative;
    private int currentAttempts, alternatives;
    private (long At, long Generation)? retry;
    private long? autoRetryAt;
    private int autoBackoff;
    private bool autoPending,autoRepeatPass,autoPassActive;
    private readonly Dictionary<string,int> autoTieOrder=new(StringComparer.Ordinal);
    private SelectionMode mode = SelectionMode.Manual;
    private PlaybackState playback = PlaybackState.Stopped;
    private string reason = "not-started";

    public RadioCoordinator(RadioMap map,Func<int,int>? chooseStation=null)
    {
        this.map=map??throw new ArgumentNullException(nameof(map));
        stationIndex=map.Stations.ToDictionary(s=>s.Id,StringComparer.Ordinal);
        this.chooseStation=chooseStation??Random.Shared.Next;
    }

    public CoordinatorSnapshot Dispatch(long atMilliseconds, RadioEvent input)
    {
        ArgumentNullException.ThrowIfNull(input);
        lock (gate)
        {
            if (atMilliseconds < now || atMilliseconds > long.MaxValue - 300_000)
                throw new ArgumentOutOfRangeException(nameof(atMilliseconds));
            if (outbox.Count > 8000) throw new InvalidOperationException("Drain audio outbox before sending more events");
            if (input is SetVolume v) Unit(v.Value, nameof(v.Value));
            if (input is Frames f) { Unit(f.RandomSample, nameof(f.RandomSample)); if (f.RandomSample == 1) throw new ArgumentOutOfRangeException(nameof(f.RandomSample)); }
            if (input is AudioFeedback a && a.ActualVolume is double p) Unit(p, nameof(a.ActualVolume));
            if (input is SourceUnavailable unavailableInput && unavailableInput.State is not (ConnectionState.Disconnected or ConnectionState.WaitingForDriving or
                ConnectionState.Stale or ConnectionState.Incompatible or ConnectionState.Ambiguous))
                throw new ArgumentException("Invalid unavailable-source state", nameof(input));
            now = atMilliseconds; eventOrder++;
            telemetry.Tick(now);
            FreezeUnsettledAuto();
            switch (input)
            {
                case Frames frames:
                    randomSample = frames.RandomSample;
                    if (telemetry.Observe(frames.Items, now))
                    {
                        var position = telemetry.Current!;
                        try
                        {
                            coverage = CoverageCalculator.Evaluate(new(position.X, position.Z), map.Cities, map.Regions, map.Stations, currentStationId: requested ? stationId : null);
                            if(failedRetuneKeys.Count>0) {
                                var availableKeys=coverage.AvailableStations.Select(s=>map.StreamKeys[s.Id]).ToHashSet(StringComparer.Ordinal);
                                failedRetuneKeys.IntersectWith(availableKeys);
                            }
                        }
                        catch (ArgumentException)
                        {
                            telemetry.RejectPosition(); coverage = null; FreezeUnsettledAuto();
                            reason = "unrepresentable-position-or-reception";
                            break;
                        }
                        if (mode == SelectionMode.Manual && requested && playback == PlaybackState.Playing &&
                            stationId is not null && Station().Network is {} network &&
                            coverage.AvailableStations.FirstOrDefault(s => s.Network == network) is {} nextFeed &&
                            nextFeed.Id != stationId && budget.NextAvailableAt(map.StreamKeys[nextFeed.Id], now) <= now)
                            StartSelection(nextFeed);
                        EvaluateAuto();
                        UpdateReception();
                    }
                    else if (telemetry.State != ConnectionState.Driving)
                    {
                        FreezeUnsettledAuto();
                        reason = "source-" + telemetry.State;
                        UpdateReception();
                    }
                    break;
                case Tick:
                    if(mode==SelectionMode.Auto&&requested&&telemetry.State==ConnectionState.Driving&&coverage is not null) {
                        if(autoRetryAt is long due&&now>=due) {
                            autoRetryAt=null;
                            if(autoRepeatPass){failedKeys.Clear();autoTieOrder.Clear();autoRepeatPass=false;}
                            AutoNext();
                        } else if(autoPending&&autoRetryAt is null)AutoNext();
                        break;
                    }
                    if (retry is { } pending && pending.At <= now && pending.Generation == generation && requested &&
                        (mode == SelectionMode.Manual || telemetry.State == ConnectionState.Driving))
                    {
                        retry = null;
                        if (needsAlternative || (mode == SelectionMode.Auto && !CurrentStationEligible())) NextAlternative();
                        else Attempt();
                    }
                    break;
                case SetAuto:
                    if(mode==SelectionMode.Auto)break;
                    mode = SelectionMode.Auto;
                    failedRetuneKeys.Clear();
                    ClearAutoRecovery();
                    if(playback is PlaybackState.AllStreamsFailed or PlaybackState.AddressQuarantined or PlaybackState.WaitingForStations)playback=PlaybackState.NoStation;
                    if (retry is not null) { Invalidate(); playback = PlaybackState.NoStation; }
                    EvaluateAuto(force:playback is PlaybackState.AllStreamsFailed or PlaybackState.AddressQuarantined or PlaybackState.NoStation or PlaybackState.WaitingForStations);
                    break;
                case SetManual:
                    bool waitingAuto=mode==SelectionMode.Auto&&playback!=PlaybackState.Playing;
                    ClearAutoRecovery();
                    mode = SelectionMode.Manual;
                    if (retry is not null || outstanding||waitingAuto) {
                        requested = false; Invalidate(); Emit(AudioActionKind.Stop);
                        playback = PlaybackState.Stopped;
                    }
                    reason = "manual-mode";
                    break;
                case SelectManual manual:
                    var station = map.Stations.FirstOrDefault(s => s.Id == manual.StationId && s.Playable);
                    if (station is null) { reason = "unknown-or-unplayable-station"; break; }
                    mode = SelectionMode.Manual; requested = true;
                    ClearAutoRecovery();
                    StartSelection(station);
                    break;
                case Play:
                    failedRetuneKeys.Clear();
                    requested = true; 
                    if(mode==SelectionMode.Auto) {ClearAutoRecovery();if(playback!=PlaybackState.Playing)playback=PlaybackState.NoStation;}
                    if (mode == SelectionMode.Manual && stationId is not null) StartSelection(Station());
                    else EvaluateAuto(force: true);
                    break;
                case Stop:
                    requested = false;
                    failedRetuneKeys.Clear();
                    ClearAutoRecovery();
                    Invalidate();
                    Emit(AudioActionKind.Stop);
                    playback = PlaybackState.Stopped; reason = "explicit-stop";
                    break;
                case SelectSource source:
                    telemetry.SelectSource(source.SourceId);
                    failedRetuneKeys.Clear();
                    coverage = null; strongerStation = null;
                    FreezeUnsettledAuto();
                    reason = "source-selected";
                    break;
                case SourceUnavailable fault:
                    telemetry.ReportUnavailable(fault.State); coverage = null;
                    FreezeUnsettledAuto(); reason = "source-" + fault.State;
                    break;
                case ChangeMap changed:
                    ArgumentNullException.ThrowIfNull(changed.Map);
                    ClearAutoRecovery();
                    failedRetuneKeys.Clear();
                    Invalidate(); Emit(AudioActionKind.Stop);
                    map = changed.Map;favoriteStationIds=new(map.Favorites.Values,StringComparer.Ordinal); stationId = regionId = null; q = null;
                    stationIndex=map.Stations.ToDictionary(s=>s.Id,StringComparer.Ordinal);
                    coverage = null;  telemetry.ResetPositionGate();
                    playback = requested ? PlaybackState.NoStation : PlaybackState.Stopped;
                    reason = "profile-changed";
                    break;
                case SetVolume value:
                    volume = value.Value;
                    if (requested) { Emit(AudioActionKind.Volume); UpdateReception(); }
                    break;
                case SetFavorites favorites:
                    if (favorites.Values.Any(f => !map.Stations.Any(s => s.Playable && s.Id == f.Value && s.RegionId == f.Key)))
                        throw new ArgumentException("Invalid regional favorite");
                    var favoriteIds=favorites.StationIds??favorites.Values.Values.ToHashSet(StringComparer.Ordinal);
                    if(favoriteIds.Any(id=>!map.Stations.Any(s=>s.Playable&&s.Id==id)))throw new ArgumentException("Invalid favorite station");
                    favoriteStationIds=new(favoriteIds,StringComparer.Ordinal);
                    map = map.WithFavorites(favorites.Values);
                    break;
                case AudioFeedback feedback:
                    HandleFeedback(feedback);
                    break;
                default: throw new ArgumentException("Unknown event type", nameof(input));
            }
            return Snapshot();
        }
    }

    public CoordinatorSnapshot State { get { lock (gate) return Snapshot(); } }
    public IReadOnlyList<AudioAction> DrainActions()
    {
        lock (gate) { var result = outbox.ToArray(); outbox.Clear(); return Array.AsReadOnly(result); }
    }

    private void EvaluateAuto(bool force = false)
    {
        if (mode != SelectionMode.Auto || !requested || telemetry.State != ConnectionState.Driving || coverage is null) return;
        var best=AutoCandidates().FirstOrDefault();
        if(best is null) {
            if(map.SilenceOutsideCoverage) { WaitForCoverage(); return; }
            strongerStation=null;
            if(!autoPassActive)ClearAutoRecovery();
            // Do not leave a pending play able to run against obsolete geography.
            if (retry is not null || outstanding) Invalidate();
            if (stationId is null || playback != PlaybackState.Playing) playback = PlaybackState.NoStation;
            reason = "no-playable-local-station";
            return;
        }
        if(!force&&playback==PlaybackState.WaitingForStations&&AutoCandidates().Any(s=>!failedKeys.Contains(map.StreamKeys[s.Id])&&budget.NextAvailableAt(map.StreamKeys[s.Id],now)<=now)) {
            // Movement or an expired address budget can expose an untried candidate before the deadline.
            autoRetryAt=null;autoRepeatPass=false;AutoNext();return;
        }
        if (!force && playback == PlaybackState.Playing && stationId is not null && Station().Network is {} network
            && AutoCandidates().FirstOrDefault(s => s.Network == network) is {} winner
            && winner.Id != stationId && budget.NextAvailableAt(map.StreamKeys[winner.Id], now) <= now) {
            StartSelection(winner, confirmedRetune: true);
            return;
        }
        bool keepWorkingStation=!force&&playback==PlaybackState.Playing&&CurrentStationEligible();
        if(!force&&playback!=PlaybackState.NoStation&&CurrentStationEligible()) {
            double current=Signal(stationId);
            bool holdingFavorite = IsFavorite(Station());
            var alternatives = AutoCandidates().Where(s => s.Id != stationId &&
                !failedKeys.Contains(map.StreamKeys[s.Id]) && !failedRetuneKeys.Contains(map.StreamKeys[s.Id]) &&
                budget.NextAvailableAt(map.StreamKeys[s.Id], now) <= now).ToArray();
            var returning = holdingFavorite ? null : alternatives.FirstOrDefault(PreferredFavorite);
            var challenger = returning ?? alternatives.FirstOrDefault(s => holdingFavorite || !IsFavorite(s));
            int dwell = holdingFavorite || returning is not null ? FavoriteDwellMs : 3000;
            if (challenger is null || returning is null &&
                (current >= (holdingFavorite ? FavoriteThreshold : .80) - 1e-12 ||
                 Signal(challenger.Id) - current < (holdingFavorite ? .15 : .10) - 1e-12)) {
                strongerStation = null;
                return;
            }
            best = challenger;
            if (playback == PlaybackState.Playing) {
                if (strongerStation is not {} pending || pending.StationId != best.Id || pending.Dwell != dwell) {
                    strongerStation = (best.Id, now, dwell);
                    return;
                }
                if (now - pending.Since < dwell) return;
            } else if (dwell == FavoriteDwellMs) {
                return;
            }
        }
        strongerStation=null;
        if(!force&&autoPassActive&&stationId is not null&&playback!=PlaybackState.Playing) {
            // Re-rank a moving recovery without forgetting addresses already tried in this pass.
            // An exhausted pass must not have its deadline moved on every telemetry frame.
            if(autoRetryAt is not null&&!AutoCandidates().Any(s=>!failedKeys.Contains(map.StreamKeys[s.Id])&&budget.NextAvailableAt(map.StreamKeys[s.Id],now)<=now)) {
                playback=PlaybackState.WaitingForStations;return;
            }
            Invalidate();autoRetryAt=null;autoRepeatPass=false;
            recoveryRegion=best.RegionId;AutoNext();return;
        }
        StartSelection(best,keepWorkingStation);
    }

    private void StartSelection(RadioCandidate station,bool confirmedRetune=false)
    {
        Invalidate();
        failedKeys.Clear(); alternatives = 0; currentAttempts = 0;  needsAlternative = false;
        stationId = station.Id; regionId = recoveryRegion = station.RegionId;
        q = null;
        if(mode==SelectionMode.Auto) {
            ClearAutoRecovery();
            AutoNext(confirmedRetune?station.Id:null, preferFavorites: true);
            return;
        }
        Attempt();
    }

    private void Attempt()
    {
        if (!requested || stationId is null) return;
        var key = map.StreamKeys[stationId];
        if (!budget.TryAttempt(key, now))
        {
            if (mode == SelectionMode.Manual && currentAttempts == 0)
            {
                playback = PlaybackState.AddressQuarantined; reason = "selected-address-rate-limited-or-quarantined";
                return;
            }
            failedKeys.Add(key); NextAlternative(); return;
        }
        Invalidate(); currentAttempts++;
        outstanding = true; playback = PlaybackState.Buffering; reason = "play-attempt";
        SetReceptionValues(out var levels);
        Emit(AudioActionKind.Play, levels);
    }

    private void HandleFeedback(AudioFeedback feedback)
    {
        if (feedback.Generation != generation || !requested || stationId is null) return;
        if (feedback.Kind == AudioFeedbackKind.Volume)
        {
            if (playback == PlaybackState.Playing && feedback.ActualVolume is double value) actualVolume = value;
            return;
        }
        if (!outstanding && playback != PlaybackState.Playing) return;
        if (feedback.Kind == AudioFeedbackKind.Playing)
        {
            // Once a failure scheduled a retry, delayed success from that generation is obsolete.
            if (!outstanding) return;
            outstanding = false; playback = PlaybackState.Playing; reason = "audio-playing";
            // A successful connection ends one failure episode; rolling address limits persist.
            currentAttempts = 1; alternatives = 0; failedKeys.Clear();
            if(mode==SelectionMode.Auto){ClearAutoRecovery();}
            if (feedback.ActualVolume is double value) actualVolume = value;
            return;
        }
        if (feedback.Kind != AudioFeedbackKind.Failed) return;
        Invalidate();
        if(mode==SelectionMode.Auto) {
            budget.Failed(map.StreamKeys[stationId],now);
            failedKeys.Add(map.StreamKeys[stationId]);
            failedRetuneKeys.Add(map.StreamKeys[stationId]);
            AutoNext();return;
        }
        if (currentAttempts >= 3)
        {
            var key = map.StreamKeys[stationId]; budget.Quarantine(key, now); failedKeys.Add(key);
            NextAlternative();
        }
        else
        {
            retry = (checked(now + (currentAttempts == 1 ? 1000 : 2000)), generation);
            playback = PlaybackState.RetryWaiting; reason = "bounded-retry";
        }
    }

    private void NextAlternative()
    {
        Invalidate();
        if (mode == SelectionMode.Auto && telemetry.State != ConnectionState.Driving)
        {
            needsAlternative = true;
            retry = (now, generation); playback = PlaybackState.RetryWaiting; reason = "recovery-waits-for-fresh-source";
            return;
        }
        var eligible = mode == SelectionMode.Auto ? coverage?.AvailableStations ?? [] : map.Stations;
        var next = eligible.FirstOrDefault(s => s.Playable && s.RegionId == recoveryRegion &&
            !failedKeys.Contains(map.StreamKeys[s.Id]) && budget.Available(map.StreamKeys[s.Id], now));
        if (alternatives >= 3 || next is null)
        {
             playback = PlaybackState.AllStreamsFailed; reason = "stations-unavailable-manual-retry";
            return;
        }
        needsAlternative = false; alternatives++; currentAttempts = 0; stationId = next.Id; regionId = recoveryRegion;
        Attempt();
    }

    private bool CurrentStationEligible() => coverage?.AvailableStations.Any(s => s.Id == stationId) == true;
    private RadioCandidate Station() => map.Stations.Single(s => s.Id == stationId);

    private void Invalidate()
    {
        strongerStation=null;
        if (stationId is not null) Emit(AudioActionKind.Cancel);
        generation++; retry = null; outstanding = false;
    }

    private void FreezeUnsettledAuto()
    {
        if(telemetry.State!=ConnectionState.Driving)strongerStation=null;
        if (mode != SelectionMode.Auto || telemetry.State == ConnectionState.Driving || !outstanding) return;
        Invalidate();
        autoPending=true;playback = PlaybackState.RetryWaiting;
        reason = "pending-play-cancelled-until-fresh-source";
    }

    private void ClearAutoRecovery()
    {
        strongerStation=null;
        autoRetryAt=null;autoPending=autoRepeatPass=autoPassActive=false;autoBackoff=0;autoTieOrder.Clear();
    }

    private void WaitForCoverage()
    {
        ClearAutoRecovery();
        if(stationId is not null || outstanding || retry is not null) Invalidate();
        stationId=regionId=null;
        q=null;
        playback=PlaybackState.NoStation;
        reason="no-playable-local-station";
    }
    private double Signal(string? id)=>id is not null&&stationIndex.TryGetValue(id,out var station)&&coverage?.ForStation(station) is {} reception
        ?ReceptionCalculator.Signal(reception.Q):0;
    private bool IsFavorite(RadioCandidate station)=>favoriteStationIds.Contains(station.Id)||
        map.Favorites.TryGetValue(station.RegionId,out var favorite)&&favorite==station.Id;
    private bool PreferredFavorite(RadioCandidate station) => IsFavorite(station) && Signal(station.Id) >= FavoriteThreshold - 1e-12;
    private RadioCandidate[] AutoCandidates()=>coverage?.AvailableStations
        .Where(s=>s.Playable&&s.RegionId!="global")
        .OrderByDescending(s=>Signal(s.Id)).ThenByDescending(IsFavorite)
        .GroupBy(s=>map.StreamKeys[s.Id],StringComparer.Ordinal).Select(g=>g.First()).ToArray()??[];
    private void AutoNext(string? confirmedStationId=null, bool preferFavorites=false)
    {
        if(!requested||mode!=SelectionMode.Auto)return;
        autoPassActive=true;
        if(telemetry.State!=ConnectionState.Driving||coverage is null) {
            autoPending=true;playback=PlaybackState.RetryWaiting;reason="recovery-waits-for-fresh-source";return;
        }
        autoPending=false;
        var candidates=AutoCandidates();
        if(map.SilenceOutsideCoverage&&candidates.Length==0) { WaitForCoverage(); return; }
        var untried=candidates.Where(s=>!failedKeys.Contains(map.StreamKeys[s.Id])).ToArray();
        if(untried.Length>0) {
            var eligible=untried.Where(s=>budget.NextAvailableAt(map.StreamKeys[s.Id],now)<=now).ToArray();
            if(eligible.Length>0) {
                if (preferFavorites && confirmedStationId is null) {
                    var preferred = eligible.Where(PreferredFavorite).ToArray();
                    if (preferred.Length > 0) eligible = preferred;
                }
                double strength=Signal(eligible[0].Id);
                var strongest=confirmedStationId is null
                    ?eligible.Where(s=>Signal(s.Id)==strength).ToArray()
                    :eligible.Where(s=>s.Id==confirmedStationId).ToArray();
                var favorites=strongest.Where(IsFavorite).ToArray();
                var tier=favorites.Length>0?favorites:strongest;
                // Assign a random order once, then consume it without replacement for this pass.
                var unordered=tier.Where(s=>!autoTieOrder.ContainsKey(map.StreamKeys[s.Id])).ToList();
                while(unordered.Count>0) {
                    int selected=unordered.Count==1?0:chooseStation(unordered.Count);
                    if(selected<0||selected>=unordered.Count)throw new InvalidOperationException("Station chooser returned an invalid index");
                    autoTieOrder.Add(map.StreamKeys[unordered[selected].Id],autoTieOrder.Count);
                    unordered.RemoveAt(selected);
                }
                var next=tier.MinBy(s=>autoTieOrder[map.StreamKeys[s.Id]])!;
                if(!budget.TryAttempt(map.StreamKeys[next.Id],now))throw new InvalidOperationException("Available address rejected by recovery budget");
                // An attempt cancelled by movement/pause also consumed this address's turn.
                failedKeys.Add(map.StreamKeys[next.Id]);
                Invalidate();
                stationId=next.Id;regionId=next.RegionId;outstanding=true;
                playback=PlaybackState.Buffering;reason="auto-play-attempt";
                SetReceptionValues(out var levels);Emit(AudioActionKind.Play,levels);return;
            }
        }
        Invalidate();
        autoRepeatPass=untried.Length==0;
        if(autoRepeatPass) {
            long delay=autoBackoff==0?60_000:120_000;
            autoBackoff=1;
            long allowed=candidates.Length==0?now:candidates.Min(s=>budget.NextAvailableAt(map.StreamKeys[s.Id],now));
            autoRetryAt=Math.Max(checked(now+delay),allowed);
        } else {
            // A protected address is still untried. Resume this pass when its budget permits it.
            autoRetryAt=untried.Min(s=>budget.NextAvailableAt(map.StreamKeys[s.Id],now));
        }
        playback=PlaybackState.WaitingForStations;reason="auto-waits-for-stations-or-new-region";
    }

    private void UpdateReception()
    {
        if (!requested || stationId is null || telemetry.ReceptionPosition is null ||
            telemetry.State is not (ConnectionState.Driving or ConnectionState.Paused)) return;
        SetReceptionValues(out var levels);
        if (levels is not null) Emit(AudioActionKind.Reception, levels);
    }

    private void SetReceptionValues(out ReceptionLevels? levels)
    {
        levels = null;
        if (regionId == "global") q = 0;
        else if (telemetry.ReceptionPosition is { } frame && regionId is not null)
        {
            var reception = CoverageCalculator.Evaluate(new(frame.X, frame.Z),
                map.Cities.Where(c => c.RegionId == regionId).ToArray(),
                map.Regions.Select(r=>r.Id==regionId?r with{AllowNearestFallback=true}:r).ToArray(),map.Stations)
                .ForStation(Station());
            q = reception?.Q;
        }
        if (q is double value) levels = ReceptionCalculator.Evaluate(value, volume, actualVolume, randomSample);
    }

    private void Emit(AudioActionKind kind, ReceptionLevels? levels = null)
        => outbox.Enqueue(new(++actionOrder, now, generation, kind, stationId, regionId, q, levels, volume));
    private CoordinatorSnapshot Snapshot() => new(eventOrder, telemetry.State, mode, requested, playback, stationId, regionId, generation, reason, q,
        autoRetryAt is long at?Math.Max(0,at-now):null);
    private static void Unit(double value, string name)
    {
        if (!double.IsFinite(value) || value < 0 || value > 1) throw new ArgumentOutOfRangeException(name);
    }
}
