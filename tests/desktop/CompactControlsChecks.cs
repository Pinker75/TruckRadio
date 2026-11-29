using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using TruckRadio.Application;
using TruckRadio.Data;
using TruckRadio.Desktop;
using TruckRadio.Telemetry;
using SelectionMode = TruckRadio.Application.SelectionMode;

internal static partial class Program
{
    private sealed class ShortcutPlatform: IShortcutRegistration
    {
        public readonly Dictionary<int,ShortcutGesture> Active=[];
        public ShortcutGesture? Occupied;
        public bool Register(int id,ShortcutGesture gesture){if(gesture==Occupied||Active.Values.Contains(gesture))return false;Active.Add(id,gesture);return true;}
        public bool Unregister(int id)=>Active.Remove(id);
    }
    private static async Task CompactControlsChecks()
    {
        Directory.CreateDirectory(lab);
        var package=CatalogPackage.Load(Path.Combine(root,"data/catalogs/ets2"));
        var stations=package.Stations.Where(s=>s.Playable&&s.RegionId=="ets2:region:france").ToArray();
        var fake=new FakePlayer();RadioSession? session=null;int creations=0;long now=0;
        var vm=LabModel(root,p=>session=LabSession(p,_=>{creations++;return fake;},milliseconds:()=>now));
        try {
            await vm.InitializeAsync();
            vm.ArrayText="cities_fr";vm.ApplyMapCommand.Execute(null);await Until(()=>!vm.Busy);
            vm.Selected=new(stations[0],false);
            vm.NextCommand.Execute(null);await Until(()=>!vm.Busy);
            Assert(vm.Selected?.Entry.Id==stations[1].Id&&vm.Current is {Mode:SelectionMode.Manual,PlayRequested:false,Playback:PlaybackState.Stopped}&&creations==0,"Next after Stop selects next regional station without creating audio");
            vm.PreviousCommand.Execute(null);await Until(()=>!vm.Busy);
            Assert(vm.Selected?.Entry.Id==stations[0].Id&&vm.StationTitle==stations[0].Name&&vm.RegionLabel==stations[0].RegionName,"Previous reverses selection and compact labels show pending station");
            vm.PreviousCommand.Execute(null);await Until(()=>!vm.Busy);
            Assert(vm.Selected?.Entry.Id==stations[^1].Id,"regional Previous wraps to last station in catalogue order");
            vm.PlayStopCommand.Execute(null);await Until(()=>!vm.Busy);
            Assert(vm.Current!.StationId==stations[^1].Id&&vm.Current.PlayRequested&&vm.PlaybackButtonLabel=="Stop","Play starts the pending station through existing coordinator");
            fake.Feedback.Enqueue(new(vm.Current.Generation,AudioFeedbackKind.Playing));await vm.TickAsync();
            // Advance virtual time so this count tests dispatch, independently of the unchanged stream rate limiter.
            for(int i=0;i<100;i++) {now+=61000;vm.NextCommand.Execute(null);await Until(()=>!vm.Busy);}
            int expected=(stations.Length-1+100)%stations.Length;
            Assert(vm.Current!.StationId==stations[expected].Id&&fake.Actions.Count(a=>a.Kind==AudioActionKind.Play)==101,"100 distinct Next invocations create exactly 100 ordered transitions without doubles");
            for(int i=0;i<100;i++) {now+=61000;vm.PreviousCommand.Execute(null);await Until(()=>!vm.Busy);}
            Assert(vm.Current!.StationId==stations[^1].Id&&fake.Actions.Count(a=>a.Kind==AudioActionKind.Play)==201,"100 distinct Previous invocations return to original regional station");
            long old=vm.Current.Generation;vm.NextCommand.Execute(null);await Until(()=>!vm.Busy);
            fake.Feedback.Enqueue(new(old,AudioFeedbackKind.Playing));await vm.TickAsync();
            Assert(vm.Current!.StationId==stations[0].Id&&vm.Current.Generation!=old,"late playback feedback cannot undo manual navigation");
            await session!.ReplayAsync(new(0,0));await session.ReplayAsync(new(0,0));await session.ReplayAsync(new(0,0));
            vm.AutoCommand.Execute(null);await Until(()=>!vm.Busy);
            vm.NextCommand.Execute(null);await Until(()=>!vm.Busy);
            Assert(vm.Current!.Mode==SelectionMode.Manual,"explicit regional navigation switches Auto to Manual");
            vm.PlayStopCommand.Execute(null);await Until(()=>!vm.Busy);int plays=fake.Actions.Count(a=>a.Kind==AudioActionKind.Play);
            Assert(vm.Current is {PlayRequested:false,Playback:PlaybackState.Stopped}&&vm.PlaybackButtonLabel=="Play","toggle stops playback and clears Play intent");
            vm.NextCommand.Execute(null);await Until(()=>!vm.Busy);await vm.TickAsync();
            Assert(fake.Actions.Count(a=>a.Kind==AudioActionKind.Play)==plays&&!vm.Current!.PlayRequested,"navigation and later ticks after Stop cannot start audio");
            string pending=vm.StationTitle;vm.Search="no-station-with-this-name";await vm.FilterAsync(false);
            Assert(vm.Visible.Count==0&&vm.StationTitle==pending,"filtering catalogue cannot erase a pending stopped station");
            vm.NextCommand.Execute(null);await Until(()=>!vm.Busy);string nextTitle=vm.StationTitle;
            vm.PlayStopCommand.Execute(null);await Until(()=>!vm.Busy);
            Assert(vm.Current!.PlayRequested&&vm.Playing==nextTitle,"Play starts regional selection even when search hides that station");
            vm.StopCommand.Execute(null);await Until(()=>!vm.Busy);
            vm.Volume=99;await Until(()=>!vm.Busy);vm.ExecuteShortcut(ShortcutAction.VolumeUp);await Until(()=>!vm.Busy);
            Assert(vm.Volume==100,"volume shortcut clamps to 100 percent");
            vm.ExecuteShortcut(ShortcutAction.VolumeDown);await Until(()=>!vm.Busy);Assert(vm.Volume==95,"volume shortcut changes five percentage points");
            vm.Volume=2;await Until(()=>!vm.Busy);vm.ExecuteShortcut(ShortcutAction.VolumeDown);await Until(()=>!vm.Busy);
            Assert(vm.Volume==0&&!vm.Current!.PlayRequested,"volume clamps at zero and never starts stopped audio");
        }finally{await vm.CloseAsync();}

        var store=new HotkeySettingsStore(Path.Combine(lab,"shortcut-preferences"));var platform=new ShortcutPlatform();int executions=0;
        var g1=new ShortcutGesture(6,0x78);var g2=new ShortcutGesture(6,0x79);var occupied=new ShortcutGesture(6,0x7a);
        platform.Occupied=occupied;
        using(var controller=new ShortcutController(platform,store,_=>executions++)) {
            Assert(platform.Active.Count==0&&!File.Exists(store.FilePath),"shortcuts default to disabled without creating a settings file");
            var row=controller.Rows[0];Assert(controller.Apply(row,g1)&&store.Load().Bindings[row.Action]==g1,"assigning a shortcut registers and persists it");
            int id=platform.Active.Single().Key;
            for(int i=0;i<100;i++)controller.Handle(id);
            Assert(executions==100,"one hundred accepted shortcut messages dispatch exactly once each");
            Assert(!controller.Apply(controller.Rows[1],g1)&&platform.Active.Count==1,"duplicate action shortcut rejected without disturbing existing registration");
            Assert(!controller.Apply(row,occupied)&&platform.Active.Single().Value==g1&&store.Load().Bindings[row.Action]==g1,"occupied shortcut preserves previous registration and saved binding");
            var bytes=File.ReadAllBytes(store.FilePath);store.BeforePublish=()=>throw new IOException("test interruption");
            Assert(!controller.Apply(row,g2)&&platform.Active.Single().Value==g1&&File.ReadAllBytes(store.FilePath).SequenceEqual(bytes),"interrupted shortcut save releases new registration and preserves old binding");store.BeforePublish=null;
            Assert(controller.Apply(row,g2)&&platform.Active.Single().Value==g2,"successful reassignment releases old combination");
            controller.Handle(id);Assert(executions==100,"queued message for released shortcut cannot execute");
            Assert(controller.Apply(row,null)&&platform.Active.Count==0&&store.Load().Bindings.Count==0,"clearing assignment unregisters and persists disabled state");
            controller.Apply(row,g1);
        }
        Assert(platform.Active.Count==0,"controller disposal releases every owned shortcut");
        using(var restored=new ShortcutController(platform,store,_=>executions++))Assert(platform.Active.Single().Value==g1&&restored.Rows[0].Pending==g1,"shortcut restores on independent controller launch");
        Assert(platform.Active.Count==0,"restored shortcut is also released on close");
        for(int i=0;i<20;i++)using(var cycle=new ShortcutController(platform,store,_=>{})){Assert(platform.Active.Count==1,"shortcut controller lifecycle registration "+i);}
        Assert(platform.Active.Count==0,"twenty registration/close cycles leave no owned shortcuts");
        File.WriteAllText(store.FilePath,"{");Assert(store.Load().Bindings.Count==0&&store.Load().Notice.Contains("резервной"),"corrupt primary loads last known good shortcut backup");
        File.WriteAllText(store.BackupPath,"{");Assert(store.Load().Bindings.Count==0&&store.Load().Notice.Contains("отключены"),"both corrupt shortcut files disable shortcuts safely");
        Assert(ShortcutGesture.Capture(Key.A,ModifierKeys.None) is null&&ShortcutGesture.Capture(Key.A,ModifierKeys.Windows|ModifierKeys.Control) is null&&ShortcutGesture.Capture(Key.F12,ModifierKeys.Control) is null,"unmodified, Windows and F12 assignments are rejected");
        Assert(ShortcutGesture.Capture(Key.F9,ModifierKeys.Control|ModifierKeys.Shift)==g1,"key capture maps supported modifiers and virtual key consistently");
        SaveNew("controls-results.json",new{passed=true,checks,physicalAudio=false,liveGame=false,realKeyboardHoldVerified=false});
    }

    [DllImport("user32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr window,int message,IntPtr wParam,IntPtr lParam);
    private static async Task CompactControlsVisual()
    {
        Directory.CreateDirectory(lab);int creations=0;
        var endpoint=new TelemetryEndpoint(Environment.ProcessId,Guid.NewGuid(),true);using var writer=new LabPublisher(endpoint);
        var vm=LabModel(root,p=>LabSession(p,_=>{creations++;return new FakePlayer();},endpoint:endpoint),liveEndpoint:endpoint);
        var window=new MainWindow{DataContext=vm,ShowActivated=false};
        try {
            window.Show();await vm.InitializeAsync();await Task.Delay(150);window.UpdateLayout();
            Assert(window.Width<=640&&window.Height<=700&&window.AuxiliaryWindows.Count==0,"compact launch dimensions with no auxiliary windows");
            SaveWindow(window,"compact.png");window.Width=window.MinWidth;window.Height=window.MinHeight;window.UpdateLayout();SaveWindow(window,"compact-minimum.png");
            Assert(window.Content is Viewbox,"main player has no scrolling content");
            var catalogue=window.OpenPanel(PlayerPanel.Catalog);catalogue.UpdateLayout();
            var list=(ListBox)catalogue.FindName("StationsList");int realized=Enumerable.Range(0,list.Items.Count).Count(i=>list.ItemContainerGenerator.ContainerFromIndex(i)is not null);
            Assert(realized>0&&realized<100&&VirtualizingPanel.GetIsVirtualizing(list),"separate catalogue remains virtualized");SaveWindow(catalogue,"catalogue.png");catalogue.Close();
            var shortcutsWindow=window.OpenPanel(PlayerPanel.Shortcuts);shortcutsWindow.UpdateLayout();SaveWindow(shortcutsWindow,"shortcuts.png");shortcutsWindow.Close();
            var native=new WindowsShortcutRegistration(new WindowInteropHelper(window).Handle);
            ShortcutGesture? chosen=null;
            foreach(int key in new[]{0x78,0x79,0x7a,0x77,0x76}){var candidate=new ShortcutGesture(7,key);if(native.Register(0x6000,candidate)){chosen=candidate;break;}}
            Assert(chosen is not null,"one unused test combination registered with native Windows API");
            Assert(!native.Register(0x6001,chosen!),"native Windows reports an occupied shortcut conflict");
            Assert(native.Unregister(0x6000),"native test shortcut released");
            for(int i=0;i<20;i++) {Assert(native.Register(0x6000,chosen!),"native register lifecycle "+i);Assert(native.Unregister(0x6000),"native unregister lifecycle "+i);}
            var bindings=window.ShortcutBindings!;var volumeRow=bindings.Rows.Single(r=>r.Action==ShortcutAction.VolumeUp);
            Assert(bindings.Apply(volumeRow,chosen!),"window registers test shortcut through its own controller");
            int messageId=bindings.RegistrationId(ShortcutAction.VolumeUp)!.Value;
            for(int i=0;i<100;i++) {
                vm.Volume=5;await Until(()=>!vm.Busy);
                Assert(PostMessage(new WindowInteropHelper(window).Handle,0x0312,new IntPtr(messageId),IntPtr.Zero),"native shortcut message posted "+i);
                await Until(()=>vm.Volume==10&&!vm.Busy);
            }
            Assert(vm.Volume==10,"100 native shortcut messages reach window hook and change volume exactly once");
            bindings.Apply(volumeRow,null);vm.Volume=5;await Until(()=>!vm.Busy);
            PostMessage(new WindowInteropHelper(window).Handle,0x0312,new IntPtr(messageId),IntPtr.Zero);await Task.Delay(100);
            Assert(vm.Volume==5,"late native shortcut message after clearing cannot execute");
            Assert(vm.Current is {PlayRequested:false,Playback:PlaybackState.Stopped}&&creations==0,"visible tests finish without creating audio or starting playback");
            SaveNew("visual-results.json",new{passed=true,checks,physicalAudio=false,liveGame=false,realKeyboardHoldVerified=false});
        }finally{await vm.CloseAsync();window.Close();}
    }
}
