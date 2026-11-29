using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TruckRadio.Application;
using TruckRadio.Audio;
using TruckRadio.Data;
using TruckRadio.Desktop;

internal static partial class Program
{
    private static Task AppearanceSettingsChecks()
    {
        Directory.CreateDirectory(lab);
        Assert(((SolidColorBrush)System.Windows.Application.Current.Resources["CanvasBrush"]).Color==(Color)ColorConverter.ConvertFromString("#151B23"),"dark palette is available before the first window opens");
        double Luminance(Color color) {double Convert(byte v){double channel=v/255.0;return channel<=.04045?channel/12.92:Math.Pow((channel+.055)/1.055,2.4);}return .2126*Convert(color.R)+.7152*Convert(color.G)+.0722*Convert(color.B);}
        foreach(var (foreground,background) in new[]{("TextBrush","CanvasBrush"),("MutedBrush","CanvasBrush"),("MutedBrush","SurfaceBrush"),("AccentTextBrush","AccentBrush"),("DangerBrush","CanvasBrush")}) {
            double x=Luminance(((SolidColorBrush)System.Windows.Application.Current.Resources[foreground]).Color),y=Luminance(((SolidColorBrush)System.Windows.Application.Current.Resources[background]).Color);
            Assert((Math.Max(x,y)+.05)/(Math.Min(x,y)+.05)>=4.5,"dark text contrast >=4.5:1: "+foreground+" on "+background);
        }
        SaveNew("appearance-settings.json",new{passed=true,checks,physicalAudio=false,liveGame=false});return Task.CompletedTask;
    }
    private static async Task AppearanceWindowChecks(Uri origin)
    {
        Directory.CreateDirectory(lab);var directory=Path.Combine(lab,"legacy-appearance");Directory.CreateDirectory(directory);
        var legacy=Path.Combine(directory,"appearance.json");File.WriteAllText(legacy,"{\"schemaVersion\":1,\"theme\":\"Light\"}");var original=File.ReadAllBytes(legacy);
        var sink=new SilentSink();MixedAudioPlayer? player=null;RadioSession? session=null;
        var vm=LabModel(root,p=>session=LabSession(p,_=>player=new MixedAudioPlayer(Path.Combine(root,"lab/stage1/.tools/vlc-audio-min-v2"),Path.Combine(root,"lab/stage1/evidence/audio-min-manifest.json"),_=>new(new Uri(origin,"/tone/low"),AudioFormat.Mp3),origin,sink)),new DesktopSettingsStore(directory));
        var window=new MainWindow{DataContext=vm,ShowActivated=false};
        try {
            window.Show();await vm.InitializeAsync();await Task.Delay(100);window.UpdateLayout();
            Assert(window.FindName("ThemeToggle") is null,"main player has no theme switch");
            Assert(vm.Ready&&vm.Current is {PlayRequested:false,Playback:PlaybackState.Stopped}&&player is null,"new player starts stopped without opening audio");
            Assert(window.Content is Viewbox&&window.FindName("CatalogPanel") is null,"main player has no scroll or expanding panels");
            var catalog=window.OpenPanel(PlayerPanel.Catalog);var shortcuts=window.OpenPanel(PlayerPanel.Shortcuts);var preferences=window.OpenPanel(PlayerPanel.Settings);
            double width=window.ActualWidth,height=window.ActualHeight;
            Assert(window.AuxiliaryWindows.Count==3&&new[]{catalog,shortcuts,preferences}.All(w=>ReferenceEquals(w.DataContext,vm)),"three owned modeless windows share one player view model");
            foreach(var panel in new[]{catalog,shortcuts,preferences})Assert(ReferenceEquals(window.OpenPanel(panel.Panel),panel),"repeat opening reuses window: "+panel.Panel);
            Assert(window.ActualWidth==width&&window.ActualHeight==height,"opening auxiliary windows does not resize the player");
            var row=CatalogPackage.Load(Path.Combine(root,"data/catalogs/ets2")).Stations.First(s=>s.Playable&&s.RegionId=="ets2:region:france");vm.Selected=new(row,false);
            var expected=(Color)ColorConverter.ConvertFromString("#151B23");
            Assert(new Window[]{window,catalog,shortcuts,preferences}.All(w=>((SolidColorBrush)w.Background).Color==expected),"all windows use the same fixed dark palette");
            Assert(preferences.FindName("SettingsTheme") is null,"settings have no appearance selector");
            var gamePanel=(CheckBox)preferences.FindName("GamePanelToggle");
            Assert(gamePanel.IsChecked==true,"game panel is enabled by default");
            gamePanel.SetCurrentValue(CheckBox.IsCheckedProperty,false);
            gamePanel.GetBindingExpression(CheckBox.IsCheckedProperty)!.UpdateSource();
            Assert(!vm.ShowGamePanel&&!new DesktopSettingsStore(directory).LoadGamePanel(),"game panel checkbox saves the disabled preference immediately");
            gamePanel.SetCurrentValue(CheckBox.IsCheckedProperty,true);
            gamePanel.GetBindingExpression(CheckBox.IsCheckedProperty)!.UpdateSource();
            Assert(vm.ShowGamePanel&&new DesktopSettingsStore(directory).LoadGamePanel(),"game panel checkbox can re-enable the HUD");
            Assert(File.ReadAllBytes(legacy).SequenceEqual(original),"saved legacy Light preference is ignored without rewriting it");
            SaveWindow(window,"player-Dark.png");SaveWindow(catalog,"catalog-Dark.png");SaveWindow(shortcuts,"shortcuts-Dark.png");SaveWindow(preferences,"settings-Dark.png");preferences.Close();
            window.Activate();var slider=(Slider)window.FindName("VolumeSlider");slider.Focus();await Task.Delay(50);
            var sliderRing=(Border)slider.Template.FindName("SliderFocus",slider);
            Assert(slider.IsKeyboardFocused&&((SolidColorBrush)sliderRing.BorderBrush).Color==((SolidColorBrush)System.Windows.Application.Current.Resources["AccentBrush"]).Color,"slider keyboard focus has visible theme accent ring");
            var combo=(ComboBox)catalog.FindName("FilterBox");catalog.Activate();combo.Focus();await Task.Delay(50);
            var comboRing=(Border)combo.Template.FindName("ComboFrame",combo);
            Assert(combo.IsKeyboardFocusWithin&&((SolidColorBrush)comboRing.BorderBrush).Color==((SolidColorBrush)System.Windows.Application.Current.Resources["AccentBrush"]).Color,"catalogue filter keyboard focus has visible accent border");
            var bindings=window.ShortcutBindings!;var shortcutRow=bindings.Rows.Single(r=>r.Action==ShortcutAction.VolumeUp);
            bool assigned=false;foreach(int key in new[]{0x78,0x79,0x7a,0x77,0x76})if(bindings.Apply(shortcutRow,new(7,key))){assigned=true;break;}
            Assert(assigned,"temporary shortcut assigned for separate-editor focus guard check");
            shortcuts.Activate();shortcuts.UpdateLayout();
            IEnumerable<DependencyObject> Descendants(DependencyObject parent){for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++){var child=VisualTreeHelper.GetChild(parent,i);yield return child;foreach(var descendant in Descendants(child))yield return descendant;}}
            var capture=Descendants(shortcuts).OfType<TextBox>().First(t=>t.DataContext is ShortcutRow);capture.BringIntoView();capture.Focus();await Task.Delay(50);
            Assert(shortcuts.IsKeyboardFocusWithin,"shortcut editor receives keyboard focus in its separate window");
            int shortcutId=bindings.RegistrationId(ShortcutAction.VolumeUp)!.Value;double beforeEdit=vm.Volume;
            PostMessage(new System.Windows.Interop.WindowInteropHelper(window).Handle,0x0312,new IntPtr(shortcutId),IntPtr.Zero);await Task.Delay(100);
            Assert(vm.Volume==beforeEdit,"shortcut command is suppressed while editing in separate settings window");
            SystemCommands.CloseWindowCommand.Execute(null,shortcuts);await Until(()=>!shortcuts.IsVisible);
            await Until(()=>!vm.Busy);PostMessage(new System.Windows.Interop.WindowInteropHelper(window).Handle,0x0312,new IntPtr(shortcutId),IntPtr.Zero);
            await Until(()=>vm.Volume==beforeEdit+5&&!vm.Busy);
            Assert(vm.Volume==beforeEdit+5,"closing editor restores shortcut dispatch without rebuilding registrations");bindings.Apply(shortcutRow,null);
            shortcuts=window.OpenPanel(PlayerPanel.Shortcuts);
            window.Width=window.MinWidth;window.Height=window.MinHeight;window.UpdateLayout();SaveWindow(window,"player-minimum.png");
            Assert(((Viewbox)window.FindName("PlayerViewport")).StretchDirection==StretchDirection.DownOnly,"smaller player keeps controls in a scaling viewport without scrolling");
            window.Width=560;window.Height=640;
            vm.PlayCommand.Execute(null);await Until(()=>!vm.Busy);
            await Until(()=>vm.Current?.Playback==PlaybackState.Playing&&player?.Capture is {Frames:>12000},15000);
            long generation=vm.Current!.Generation;string? station=vm.Current.StationId;double volume=vm.Volume;long before=sink.Frames;
            for(int i=0;i<10;i++) {
                var settings=window.OpenPanel(PlayerPanel.Settings);
                if(i==0) {
                    var toggle=(CheckBox)settings.FindName("GamePanelToggle");
                    toggle.SetCurrentValue(CheckBox.IsCheckedProperty,false);
                    toggle.GetBindingExpression(CheckBox.IsCheckedProperty)!.UpdateSource();
                    Assert(!vm.ShowGamePanel,"turning off the HUD during playback updates the preference");
                }
                await Task.Delay(100);settings.Close();
                Assert(vm.Current is {PlayRequested:true,Playback:PlaybackState.Playing}&&vm.Current.Generation==generation&&vm.Current.StationId==station&&vm.Volume==volume,"opening dark settings preserves generation, station, volume and Play intent "+i);
            }
            Assert(sink.Frames>before&&player!.Status.StartedSessions==1,"real decoded PCM continues while dark settings open and close without a new decoder session");
            foreach(var panel in new[]{catalog,shortcuts,window.OpenPanel(PlayerPanel.Settings)}) {
                SystemCommands.CloseWindowCommand.Execute(null,panel);await Until(()=>!panel.IsVisible);Assert(vm.Ready&&vm.Current!.Generation==generation&&vm.Current.PlayRequested&&sink.Disposals==0,"closing auxiliary window does not stop/dispose audio: "+panel.Panel);
                var reopened=window.OpenPanel(panel.Panel);Assert(!ReferenceEquals(panel,reopened),"closed auxiliary window can be recreated: "+panel.Panel);
            }
            Assert(window.AuxiliaryWindows.Count==3&&session!.Map.ProfileId=="ets2:profile:dlc","auxiliary lifecycle preserves player session and selected map");
            vm.StopCommand.Execute(null);await Until(()=>!vm.Busy);before=sink.Frames;
            var stoppedSettings=window.OpenPanel(PlayerPanel.Settings);await Task.Delay(100);stoppedSettings.Close();
            Assert(!vm.Current!.PlayRequested&&sink.Frames==before,"opening settings after Stop cannot restart PCM");
            SystemCommands.CloseWindowCommand.Execute(null,window);await Until(()=>!window.IsVisible&&!vm.Ready);
            Assert(window.AuxiliaryWindows.Count==0&&sink.Disposals==1,"closing player closes every auxiliary window and disposes audio once");
        }finally{await vm.CloseAsync();if(window.IsVisible)window.Close();}
        int factories=0;var restoredVm=LabModel(root,p=>LabSession(p,_=>{factories++;return new FakePlayer();}),new DesktopSettingsStore(directory));
        var restored=new MainWindow{DataContext=restoredVm,ShowActivated=false};
        try {
            restored.Show();await restoredVm.InitializeAsync();
            Assert(((SolidColorBrush)restored.Background).Color==(Color)ColorConverter.ConvertFromString("#151B23")&&restored.FindName("ThemeToggle") is null&&factories==0&&!restoredVm.Current!.PlayRequested,"new window ignores legacy Light and starts dark, stopped, without audio");
        }finally{await restoredVm.CloseAsync();restored.Close();}
        SaveNew("appearance-window-results.json",new{passed=true,checks,physicalAudio=false,liveGame=false,decodedPcmContinued=true});
    }
}
