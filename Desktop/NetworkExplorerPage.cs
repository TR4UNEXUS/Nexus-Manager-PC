using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

using Avalonia.Platform.Storage;
namespace Nexus.Desktop;

internal sealed partial class MainWindow
{
    async Task BrowseNetworkGames()
    {
        if(link is not PairedSwitch paired)return;
        var added=false;
        using var session=CancellationTokenSource.CreateLinkedTokenSource(Token);
        var explorer=new NetworkBrowserWindow();Exception? failure=null;
        explorer.Opened+=async (_,_)=>{
          try{
            async Task<Nexus.Pc.NetworkPcScan?> ScanHere(string location){
                var chosen=await explorer.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions{
                    Title="Select the same SMB or NFS folder on this computer — "+location,AllowMultiple=false});
                if(chosen.Count==0)return null;
                var folder=chosen[0].TryGetLocalPath()??throw new IOException("Mount the share on this computer and choose its folder.");
                var keys=RememberedKeys.Current.Open(KeyFile);
                var progress=new Progress<string>(explorer.SetStatus);
                return await Task.Run(()=>Nexus.Pc.NetworkPcScan.Read(folder,keys,progress,session.Token),session.Token);
            }
            var caps=await paired.NetworkCapabilities(session.Token);
            await NetworkExplorer.Run(paired.NetworkRequest,explorer.Choose,
                text=>explorer.Report("Network Direct Play",text,true),explorer.SetStatus,
                text=>explorer.Report("Network Direct Play",text,false),title=>{added=true;var result=title+" - Ready on HOME";if(!directResults.Contains(result))directResults.Add(result);},session.Token,caps.Full,caps.SdLinks,caps.ConvertOnNas,caps.PcScan?ScanHere:null,paired.LinkFromPc);
          }catch(OperationCanceledException) when(session.IsCancellationRequested){
          }catch(Exception e){failure=e;}
          finally{if(explorer.IsVisible)explorer.Close();}
        };
        explorer.Closed+=(_,_)=>session.Cancel();
        await explorer.ShowDialog(this);await ShowRemote();
        if(failure!=null)throw failure;
        if(added){
            try{await ReadRemote(paired);}
            catch(Exception e) when(e is IOException or System.Net.Sockets.SocketException){
                status.Text="Reconnect to refresh the Switch games list.";
            }
        }
    }

    sealed class NetworkBrowserWindow : Window
    {
        readonly TextBlock location=new(){FontSize=19,TextWrapping=TextWrapping.Wrap};
        readonly TextBlock hint=new(){TextWrapping=TextWrapping.Wrap};
        readonly TextBox filter=new(){PlaceholderText="Filter by name",Width=205};
        readonly ListBox list=new();
        readonly WrapPanel toolbar=new();
        readonly Dictionary<string,Button> commands=new();
        readonly IBrush green=Brushes.LightGreen,yellow=Brushes.Khaki;
        IReadOnlyList<ExplorerItem> rows=[];
        TaskCompletionSource<int?>? pending;
        internal NetworkBrowserWindow(){
            Title="SMB / NFS Explorer";Width=860;Height=540;MinWidth=610;MinHeight=360;
            WindowStartupLocation=WindowStartupLocation.CenterOwner;
            var grid=new Grid{RowDefinitions=new RowDefinitions("Auto,Auto,Auto,*,Auto,Auto"),RowSpacing=8,Margin=new Thickness(16)};
            void Place(Control c,int row){Grid.SetRow(c,row);grid.Children.Add(c);}
            Place(location,0);Place(hint,1);Place(toolbar,2);Place(list,3);
            // Fixed dark legend and rows keep both colour labels readable in either OS theme.
            list.Background=Brush.Parse("#172034");list.Foreground=Brushes.White;
            Border Legend(string text,IBrush ink)=>new(){Background=Brush.Parse("#172034"),Padding=new Thickness(6,3),
                Child=new TextBlock{Text=text,Foreground=ink,TextWrapping=TextWrapping.Wrap}};
            Place(Legend(NetworkExplorer.ReadyLegend,green),4);Place(Legend(NetworkExplorer.CompressedLegend,yellow),5);
            foreach(var (key,label) in new[]{("UP","Up"),("REFRESH","Refresh"),("SCAN","Scan this folder"),("PCSCAN","Scan on PC")}){
                var b=new Button{Content=label,Margin=new Thickness(0,0,6,0)};commands[key]=b;
                b.Click+=(_,_)=>ChooseIndex(rows.ToList().FindIndex(r=>r.Key==key));toolbar.Children.Add(b);
            }
            toolbar.Children.Add(filter);
            var open=new Button{Content="Open",Margin=new Thickness(6,0,0,0),IsDefault=true};toolbar.Children.Add(open);
            open.Click+=(_,_)=>Selected();list.DoubleTapped+=(_,_)=>Selected();filter.TextChanged+=(_,_)=>Render();
            Closed+=(_,_)=>pending?.TrySetResult(null);Content=grid;
        }
        internal void SetStatus(string text){hint.Text=text;}
        internal Task<int?> Choose(string title,string prompt,IReadOnlyList<ExplorerItem> items){
            if(!IsVisible)return Task.FromResult<int?>(null);
            location.Text=title;hint.Text=prompt;rows=items;filter.Text="";
            foreach(var (key,b) in commands)b.IsVisible=items.Any(r=>r.Key==key);
            toolbar.IsEnabled=list.IsEnabled=true;pending=new(TaskCreationOptions.RunContinuationsAsynchronously);
            Render();list.Focus();return pending.Task;
        }
        void Render(){
            var items=new List<ListBoxItem>();
            for(int i=0;i<rows.Count;i++){
                var r=rows[i];if(r.Command || !r.Label.Contains(filter.Text??"",StringComparison.CurrentCultureIgnoreCase))continue;
                var ink=r.Ready?green:r.Compressed?yellow:Brushes.White;
                var line=new Grid{ColumnDefinitions=new ColumnDefinitions("*,160,95"),ColumnSpacing=12};
                void Cell(string value,int col){var cell=new TextBlock{Text=value,Foreground=ink,TextTrimming=TextTrimming.CharacterEllipsis};
                    Grid.SetColumn(cell,col);line.Children.Add(cell);}
                Cell(r.Label,0);Cell(r.Description,1);Cell(r.Size,2);
                var item=new ListBoxItem{Content=line,Tag=i,HorizontalContentAlignment=HorizontalAlignment.Stretch};
                ToolTip.SetTip(item,r.Label);items.Add(item);
            }
            list.ItemsSource=items;if(items.Count>0)list.SelectedIndex=0;
        }
        void Selected(){if(list.SelectedItem is ListBoxItem {Tag:int i})ChooseIndex(i);}
        void ChooseIndex(int index){
            if(index<0 || pending is null)return;
            toolbar.IsEnabled=list.IsEnabled=false;var result=pending;pending=null;result.TrySetResult(index);
        }
        internal async Task<bool> Report(string title,string text,bool confirmation){
            var window=new Window{Title=title,Width=560,Height=340,WindowStartupLocation=WindowStartupLocation.CenterOwner};
            var grid=new Grid{RowDefinitions=new RowDefinitions("*,Auto"),RowSpacing=8,Margin=new Thickness(16)};
            grid.Children.Add(new ScrollViewer{Content=new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap}});
            var buttons=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8,HorizontalAlignment=HorizontalAlignment.Right};
            if(confirmation){var back=new Button{Content="Cancel",IsCancel=true};back.Click+=(_,_)=>window.Close(false);buttons.Children.Add(back);}
            var ok=new Button{Content=confirmation?"Continue":"Close",IsDefault=true};ok.Click+=(_,_)=>window.Close(true);
            buttons.Children.Add(ok);Grid.SetRow(buttons,1);grid.Children.Add(buttons);window.Content=grid;
            return await window.ShowDialog<bool>(this);
        }
    }
}
