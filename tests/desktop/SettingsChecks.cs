using System.IO;
using System.Text.Json;
using TruckRadio.Application;
using TruckRadio.Audio;
using TruckRadio.Data;
using TruckRadio.Desktop;

internal static partial class Program
{
    private static async Task SettingsChecks()
    {
        var package=CatalogPackage.Load(Path.Combine(root,"data/catalogs/ets2"));
        var row=package.Stations.First(s=>s.Playable);
        var store=new DesktopSettingsStore(Path.Combine(lab,"settings-tests","atomic"));
        var defaults=store.Load();
        Assert(defaults.Value.Volume==.05&&defaults.Value.Mode==SelectionMode.Manual&&!File.Exists(store.FilePath),"missing settings use safe defaults without creating a file");
        var first=new DesktopSettings(1,.27,SelectionMode.Manual,new() {[row.RegionId]=row.Id});
        var second=first with {Volume=.34,Mode=SelectionMode.Auto};
        store.Save(first);store.Save(second);
        Assert(store.Load().Value is {Volume:.34,Mode:SelectionMode.Auto}&&File.Exists(store.BackupPath),"versioned settings commit and backup exist");
        var good=File.ReadAllBytes(store.FilePath);var backup=File.ReadAllBytes(store.BackupPath);
        store.BeforePublish=()=>throw new IOException("Controlled interrupted publication");
        bool interrupted=false;try {store.Save(first with {Volume=.61});}catch(IOException){interrupted=true;}
        store.BeforePublish=null;
        Assert(interrupted&&File.ReadAllBytes(store.FilePath).SequenceEqual(good)&&File.ReadAllBytes(store.BackupPath).SequenceEqual(backup),"interrupted save preserves both committed files");
        Assert(!Directory.EnumerateFiles(Path.GetDirectoryName(store.FilePath)!,"*.tmp").Any(),"owned temporary files are cleaned after interrupted save");
        File.WriteAllText(store.FilePath,"{incomplete");var restored=store.Load();
        Assert(restored.Value.Volume==.27&&restored.Notice.Contains("резервной")&&store.Load().Notice=="","corrupt primary restores and repairs from last known good backup");
        store.Save(second);File.WriteAllText(store.FilePath,"corrupt-again");
        Assert(store.Load().Value.Volume==.27,"repair and subsequent save never rotate corrupt primary into backup");
        var orphan=store.FilePath+".interrupted.tmp";File.WriteAllText(orphan,"partial");
        Assert(store.Load().Value.Volume==.27&&File.Exists(orphan),"orphaned interrupted temp is ignored without deleting unrelated files");
        File.WriteAllText(store.FilePath,"bad");File.WriteAllText(store.BackupPath,"bad");
        Assert(store.Load().Value is {Volume:.05,Mode:SelectionMode.Manual}&&store.Load().Notice.Length>0,"two corrupt settings files fall back visibly to safe defaults");
        var invalid=new[] {
            "{\"schemaVersion\":2,\"volume\":0.5,\"mode\":\"Auto\",\"favorites\":{}}",
            "{\"schemaVersion\":1,\"volume\":-1,\"mode\":\"Manual\",\"favorites\":{}}",
            "{\"schemaVersion\":1,\"volume\":1.1,\"mode\":\"Manual\",\"favorites\":{}}",
            "{\"schemaVersion\":1,\"volume\":0.5,\"mode\":99,\"favorites\":{}}",
            "{\"schemaVersion\":1,\"volume\":0.5,\"mode\":\"Auto\",\"mode\":\"Manual\",\"favorites\":{}}",
            "{\"schemaVersion\":1,\"volume\":0.5,\"mode\":\"Auto\",\"favorites\":{},\"url\":\"not-allowed\"}",
            "{\"schemaVersion\":1,\"volume\":0.5,\"mode\":\"Auto\"}",new string('x',65537)
        };
        for(int i=0;i<invalid.Length;i++) {
            var badStore=new DesktopSettingsStore(Path.Combine(lab,"settings-tests","invalid-"+i));
            Directory.CreateDirectory(Path.GetDirectoryName(badStore.FilePath)!);File.WriteAllText(badStore.FilePath,invalid[i]);
            Assert(badStore.Load().Value is {Volume:.05,Mode:SelectionMode.Manual},"invalid settings rejected safely case "+i);
        }
        var vmStore=new DesktopSettingsStore(Path.Combine(lab,"settings-tests","restart"));int creations=0;
        RadioViewModel Create()=>LabModel(root,p=>LabSession(p,_=> {creations++;return new FakePlayer();}),vmStore);
        var vm=Create();await vm.InitializeAsync();vm.Volume=27;await Until(()=>!vm.Busy);
        Assert(vm.ShowGamePanel,"HUD is on for existing settings without a game panel preference");
        vm.ShowGamePanel=false;
        vm.Selected=vm.Visible.First(s=>s.Entry.Id==row.Id);vm.FavoriteCommand.Execute(null);await Until(()=>!vm.Busy);
        vm.ApplyMapCommand.Execute(null);await Until(()=>!vm.Busy);vm.AutoCommand.Execute(null);await Until(()=>!vm.Busy);
        await vm.CloseAsync();
        var again=Create();await again.InitializeAsync();await again.TickAsync();
        Assert(!again.ShowGamePanel,"restart restores disabled game panel");again.ShowGamePanel=true;
        Assert(again.Ready&&again.Volume==27&&again.Current is {Mode:SelectionMode.Auto,Playback:PlaybackState.Stopped,PlayRequested:false},"restart restores volume and Auto while keeping playback stopped");
        Assert(creations==0&&!again.ReplayRunning&&!again.AutoCommand.CanExecute(null),"restoring Auto starts no device or replay and leaves geography explicit");
        again.Filter="Избранное";await again.FilterAsync();
        Assert(again.Visible.Count==1&&again.Visible[0].Entry.Id==row.Id,"restart restores regional favorite by stable station id");
        again.ManualCommand.Execute(null);await Until(()=>!again.Busy);await again.CloseAsync();
        var manual=Create();await manual.InitializeAsync();Assert(manual.Current?.Mode==SelectionMode.Manual,"Manual mode persists on the next restart");
        Assert(manual.ShowGamePanel,"restart restores re-enabled game panel");await manual.CloseAsync();
        var data=File.ReadAllText(vmStore.FilePath);
        Assert(!data.Contains("http")&&!data.Contains("stationId\":")&&!data.Contains("position")&&!data.Contains("playRequested"),"settings contain preferences without URLs playback state or trip coordinates");
        var missing=new DesktopSettingsStore(Path.Combine(lab,"settings-tests","removed-station"));
        missing.Save(first with {Favorites=new() {[row.RegionId]="station:00000000-0000-0000-0000-000000000000"}});
        var cleaned=LabModel(root,p=>LabSession(p,_=>new FakePlayer()),missing);await cleaned.InitializeAsync();
        cleaned.Filter="Избранное";await cleaned.FilterAsync();
        Assert(cleaned.Ready&&cleaned.Visible.Count==0&&cleaned.SettingsStatus.Contains("пропущены"),"removed catalog favorites are skipped visibly without blocking startup");await cleaned.CloseAsync();
        var blocked=Path.Combine(lab,"settings-tests","blocked-directory");File.WriteAllText(blocked,"test-owned blocker");
        var blockedVm=LabModel(root,p=>LabSession(p,_=>new FakePlayer()),new DesktopSettingsStore(blocked));
        await blockedVm.InitializeAsync();blockedVm.Volume=12;await Until(()=>!blockedVm.Busy);
        Assert(blockedVm.Ready&&blockedVm.SettingsStatus.Contains("Не удалось сохранить")&&blockedVm.Error.Length==0,"save IO failure is visible and does not disable playback controls");
        blockedVm.StopCommand.Execute(null);await Until(()=>!blockedVm.Busy);await blockedVm.CloseAsync();
    }
    private static async Task SettingsProcessCheck(bool read)
    {
        var store=new DesktopSettingsStore(Path.Combine(lab,"process-settings"));int created=0;
        var vm=LabModel(root,p=>LabSession(p,_=> {created++;throw new InvalidOperationException("A restart must not open audio");}),store);
        await vm.InitializeAsync();
        if(!read) {
            vm.Volume=27;await Until(()=>!vm.Busy);vm.Selected=vm.Visible[0];
            vm.FavoriteCommand.Execute(null);await Until(()=>!vm.Busy);
            vm.ApplyMapCommand.Execute(null);await Until(()=>!vm.Busy);vm.AutoCommand.Execute(null);await Until(()=>!vm.Busy);
        } else {
            await vm.TickAsync();vm.Filter="Избранное";await vm.FilterAsync();
            Assert(vm.Volume==27&&vm.Current is {Mode:SelectionMode.Auto,Playback:PlaybackState.Stopped,PlayRequested:false}&&vm.Visible.Count==1,"separate process restores persisted preferences in Stop");
            Assert(created==0&&!vm.ReplayRunning,"separate restarted process opens no audio device or synthetic route");
        }
        await vm.CloseAsync();SaveNew("settings-process-"+(read?"read":"write")+".json",new {passed=true,pid=Environment.ProcessId,created,checks});
    }
}
