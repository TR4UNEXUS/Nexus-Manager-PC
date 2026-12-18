namespace Nexus.Desktop;

internal sealed partial class ConnectedSwitchPane
{
    async Task BrowseNetworkGames()
    {
        if(connection is not PairedSwitch paired)return;
        var added=false;
        using var session=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        using var explorer=new NetworkBrowserForm();
        Exception? failure=null;
        explorer.Shown+=async (_,_)=>{
          try {
            async Task<Nexus.Pc.NetworkPcScan?> ScanHere(string location){
                using var picker=new FolderBrowserDialog{Description="Select the same SMB or NFS folder on this PC — "+location,
                    UseDescriptionForTitle=true,ShowNewFolderButton=false};
                if(picker.ShowDialog(explorer)!=DialogResult.OK)return null;
                var folder=picker.SelectedPath;
                var store=RememberedKeys.Current;
                var file=store.Restore();
                if(file==null){
                    using var choose=new OpenFileDialog{Title="Choose prod.keys to read game details on this PC",Filter="Switch keys|*.keys|All files|*.*"};
                    if(choose.ShowDialog(explorer)!=DialogResult.OK)return null;
                    store.Save(choose.FileName);file=store.Store;
                }
                var keys=store.Open(file);
                var progress=new Progress<string>(explorer.SetStatus);
                return await Task.Run(()=>Nexus.Pc.NetworkPcScan.Read(folder,keys,progress,session.Token),session.Token);
            }
            var caps=await paired.NetworkCapabilities(session.Token);
            await NetworkExplorer.Run(paired.NetworkRequest,explorer.Choose,
                question=>Task.FromResult(MessageBox.Show(explorer,question,"Network Direct Play",
                    MessageBoxButtons.OKCancel,MessageBoxIcon.Question)==DialogResult.OK),
                text=>explorer.SetStatus(text),text=>{ShowNetworkReport(text,explorer);return Task.CompletedTask;},
                title=>{added=true;directResults.RemoveAll(row=>row.Name==title);directResults.Add((title,"Ready on HOME"));},
                session.Token,caps.Full,caps.SdLinks,caps.ConvertOnNas,caps.PcScan?ScanHere:null,paired.LinkFromPc);
          } catch(OperationCanceledException) when(session.IsCancellationRequested) {
          } catch(Exception e) { failure=e; }
          finally { if(!explorer.IsDisposed)explorer.Close(); }
        };
        explorer.FormClosing+=(_,_)=>session.Cancel();
        explorer.ShowDialog(this);
        ShowRows();
        if(failure!=null)throw failure;
        if(added){
            try { catalog=await ReadLibrary(paired);BindArtwork();ShowRows(); }
            catch(Exception e) when(e is IOException or System.Net.Sockets.SocketException){
                message.Text="Reconnect to refresh the Switch games list.";
            }
        }
    }

    void ShowNetworkReport(string text,Form owner)
    {
        using var form=ExplorerForm("Network Direct Play");
        var body=new TextBox{Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,Dock=DockStyle.Fill,Text=text.ReplaceLineEndings(Environment.NewLine)};
        var close=new Button{Text="Close",DialogResult=DialogResult.OK,Dock=DockStyle.Bottom,Height=36};
        form.Controls.Add(body);form.Controls.Add(close);form.AcceptButton=close;form.CancelButton=close;
        if(NexusTheme.Enabled){body.BackColor=NexusTheme.Surface;body.ForeColor=NexusTheme.Text;NexusTheme.ButtonStyle(close);}
        form.ShowDialog(owner);
    }

    static Form ExplorerForm(string title)
    {
        var form=new Form{Text=title,ClientSize=new Size(600,400),MinimumSize=new Size(440,300),
            StartPosition=FormStartPosition.CenterParent,ShowInTaskbar=false,MinimizeBox=false,Padding=new Padding(12)};
        if(NexusTheme.Enabled){form.BackColor=NexusTheme.Background;form.ForeColor=NexusTheme.Text;NexusTheme.TitleBar(form);}
        return form;
    }

    sealed class NetworkBrowserForm : Form
    {
        readonly Label location=new(){Dock=DockStyle.Top,AutoEllipsis=true, Height=32};
        readonly Label hint=new(){Dock=DockStyle.Top,AutoEllipsis=true, Height=30};
        readonly TextBox filter=new(){PlaceholderText="Filter by name",Width=205};
        readonly ListView list=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,HideSelection=false};
        readonly FlowLayoutPanel toolbar=new(){Dock=DockStyle.Top,AutoSize=true,WrapContents=true};
        readonly Button open=new(){Text="Open",AutoSize=true};
        readonly Dictionary<string,Button> commands=new();
        IReadOnlyList<ExplorerItem> rows=[];
        TaskCompletionSource<int?>? pending;
        readonly Color green=NexusTheme.Enabled?Color.FromArgb(118,224,163):Color.DarkGreen;
        readonly Color yellow=NexusTheme.Enabled?Color.FromArgb(255,213,102):Color.FromArgb(121,83,0);

        internal NetworkBrowserForm(){
            Text="SMB / NFS Explorer";StartPosition=FormStartPosition.CenterParent;
            ClientSize=new Size(860,540);MinimumSize=new Size(640,360);Padding=new Padding(14);
            list.Columns.Add("Name",405);list.Columns.Add("Type / compatibility",220);list.Columns.Add("Size",110);
            list.Resize+=(_,_)=>list.Columns[0].Width=Math.Max(180,list.ClientSize.Width-350);
            foreach(var (key,label) in new[]{("UP","Up"),("REFRESH","Refresh"),("SCAN","Scan this folder"),("PCSCAN","Scan on PC")}){
                var b=new Button{Text=label,AutoSize=true};commands[key]=b;
                b.Click+=(_,_)=>ChooseIndex(rows.ToList().FindIndex(x=>x.Key==key));toolbar.Controls.Add(b);
            }
            toolbar.Controls.Add(filter);toolbar.Controls.Add(open);
            open.Click+=(_,_)=>ChooseSelected();list.ItemActivate+=(_,_)=>ChooseSelected();filter.TextChanged+=(_,_)=>Render();
            var legend=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,WrapContents=true};
            legend.Controls.Add(new Label{Text=NetworkExplorer.ReadyLegend,ForeColor=green,AutoSize=true,Margin=new Padding(3,8,12,3)});
            legend.Controls.Add(new Label{Text=NetworkExplorer.CompressedLegend,ForeColor=yellow,AutoSize=true,Margin=new Padding(3,8,3,3)});
            Controls.Add(list);Controls.Add(legend);Controls.Add(toolbar);Controls.Add(hint);Controls.Add(location);
            if(NexusTheme.Enabled){
                BackColor=NexusTheme.Background;ForeColor=NexusTheme.Text;list.BackColor=NexusTheme.Surface;list.ForeColor=NexusTheme.Text;
                NexusTheme.TitleBar(this);foreach(var b in commands.Values.Append(open))NexusTheme.ButtonStyle(b);
            }
            KeyPreview=true;KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Escape){e.Handled=true;Close();}};
            FormClosed+=(_,_)=>pending?.TrySetResult(null);
        }
        internal void SetStatus(string text){if(!IsDisposed)hint.Text=text;}
        internal Task<int?> Choose(string title,string prompt,IReadOnlyList<ExplorerItem> items){
            if(IsDisposed)return Task.FromResult<int?>(null);
            location.Text=title;hint.Text=prompt;rows=items;filter.Clear();
            pending=new(TaskCreationOptions.RunContinuationsAsynchronously);
            foreach(var (key,b) in commands)b.Visible=items.Any(r=>r.Key==key);
            toolbar.Enabled=list.Enabled=true;Render();list.Focus();return pending.Task;
        }
        void Render(){
            list.BeginUpdate();list.Items.Clear();
            for(int i=0;i<rows.Count;i++){
                var r=rows[i];if(r.Command || !r.Label.Contains(filter.Text,StringComparison.CurrentCultureIgnoreCase))continue;
                var item=new ListViewItem(r.Label){Tag=i};
                item.SubItems.Add(r.Description);item.SubItems.Add(r.Size);
                if(r.Ready)item.ForeColor=green;else if(r.Compressed)item.ForeColor=yellow;
                list.Items.Add(item);
            }
            list.EndUpdate();
            if(list.Items.Count>0)list.Items[0].Selected=true;
        }
        void ChooseSelected(){if(list.SelectedItems.Count>0 && list.SelectedItems[0].Tag is int i)ChooseIndex(i);}
        void ChooseIndex(int i){
            if(i<0 || pending is null)return;
            toolbar.Enabled=list.Enabled=false;var result=pending;pending=null;result.TrySetResult(i);
        }
    }
}
