using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TruckRadio.Desktop;

public enum PlayerPanel { Catalog, Shortcuts, Settings }
public partial class AuxiliaryWindow:PlayerWindow
{
    private readonly ShortcutController? shortcuts;
    public PlayerPanel Panel {get;}
    internal AuxiliaryWindow(PlayerPanel panel,RadioViewModel model,ShortcutController? shortcuts)
    {
        InitializeComponent();Panel=panel;DataContext=model;this.shortcuts=shortcuts;
        void RefreshTitle() => Title=UiText.Current.Translate(panel switch{PlayerPanel.Catalog=>"Станции",PlayerPanel.Shortcuts=>"Горячие клавиши",PlayerPanel.Settings=>"Настройки",_=>throw new ArgumentOutOfRangeException(nameof(panel))});
        System.ComponentModel.PropertyChangedEventHandler languageChanged=(_,e)=> {if(e.PropertyName==nameof(UiText.Revision))RefreshTitle();};
        RefreshTitle();UiText.Current.PropertyChanged+=languageChanged;
        Closed+=(_,_)=>UiText.Current.PropertyChanged-=languageChanged;
        switch(panel){case PlayerPanel.Catalog:CatalogRoot.Visibility=Visibility.Visible;break;
            case PlayerPanel.Shortcuts:ShortcutsRoot.Visibility=Visibility.Visible;Width=620;Height=540;ShortcutsList.ItemsSource=shortcuts?.Rows;break;
            case PlayerPanel.Settings:SettingsRoot.Visibility=Visibility.Visible;Width=520;Height=690;MinWidth=420;MinHeight=360;break;}
    }
    private void ChooseGameFolder(object sender,RoutedEventArgs e)
    {
        var dialog=new Microsoft.Win32.OpenFolderDialog {Title=UiText.Current.Translate("Выберите папку Euro Truck Simulator 2"),Multiselect=false};
        if(dialog.ShowDialog(this)==true&&DataContext is RadioViewModel model)model.ConnectionSettings.GameFolder=dialog.FolderName;
    }
    private void ChooseGameLog(object sender,RoutedEventArgs e)
    {
        var dialog=new Microsoft.Win32.OpenFileDialog {Title=UiText.Current.Translate("Выберите журнал ETS2"),Filter=UiText.Current.Translate("Журнал ETS2 (game.log.txt)|game.log.txt"),CheckFileExists=true,Multiselect=false};
        if(dialog.ShowDialog(this)==true&&DataContext is RadioViewModel model)model.ConnectionSettings.LogPath=dialog.FileName;
    }
    private async void SaveGameConnection(object sender,RoutedEventArgs e){if(DataContext is RadioViewModel model)await model.ConnectionSettings.SaveAsync();}
    private async void InstallTelemetry(object sender,RoutedEventArgs e){if(DataContext is RadioViewModel model)await model.ConnectionSettings.InstallAsync();}
    private void OpenShortcutSettings(object sender,RoutedEventArgs e){if(Owner is MainWindow main)main.OpenPanel(PlayerPanel.Shortcuts);}
    private void CaptureShortcut(object sender,KeyEventArgs e)
    {
        if(e.Key is Key.Tab or Key.Escape)return;
        e.Handled=true;if(e.IsRepeat)return;
        if(sender is TextBox{DataContext:ShortcutRow row}) {
            var gesture=ShortcutGesture.Capture(e.Key==Key.System?e.SystemKey:e.Key,Keyboard.Modifiers);
            if(gesture is not null){row.Pending=gesture;row.Status="Нажмите «Назначить», чтобы применить.";}
            else row.Status="Нужны Ctrl, Alt или Shift и обычная клавиша. Win и F12 не используются.";
        }
    }
    private void AssignShortcut(object sender,RoutedEventArgs e){if(sender is Button{DataContext:ShortcutRow row}&&row.Pending is {} gesture)shortcuts?.Apply(row,gesture);}
    private void ClearShortcut(object sender,RoutedEventArgs e){if(sender is Button{DataContext:ShortcutRow row})shortcuts?.Apply(row,null);}
}
