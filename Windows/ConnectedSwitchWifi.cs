using Nexus.Pc;

namespace Nexus.Desktop;

internal sealed partial class ConnectedSwitchPane
{
    WifiTrust? trust=WifiTrust.Load();
    readonly CancellationTokenSource lifetime=new();
    readonly Button forget;
    bool searching,pauseAutomatic;
    DateTime nextDiscovery;
    protected override void Dispose(bool disposing){
        if(disposing){lifetime.Cancel();rows.SmallImageList=null;artImages?.Dispose();artImages=null;}
        base.Dispose(disposing);
    }
    async Task FindOrPair(){
        var cancel=lifetime.Token;
        var devices=await PairedSwitch.Discover(trust?.Address,cancel);
        if(devices.Count==0)throw new IOException(trust==null?"No Switch answered. Use the same Wi-Fi network. On Switch, open Connect a PC and choose Pair a PC over Wi-Fi.":"Open Manager on your paired Switch and keep both devices on the same network.");
        if(trust!=null){
            var known=devices.Find(d=>d.Fingerprint==trust.Fingerprint);
            if(known==null)throw new IOException("The paired Switch was not found. Check that Manager is open on that Switch.");
            await OpenPaired(known,trust,cancel);return;
        }
        message.Text="Switch found. Enter the pairing code shown on your Switch.";
        using var dialog=new PairSwitchDialog(devices, Font);
        if(dialog.ShowDialog(this)!=DialogResult.OK){Reset();return;}
        message.Text="Pairing with your Switch…";
        var selected=dialog.SelectedSwitch;
        var saved=new WifiTrust(selected.Fingerprint,PairedSwitch.RandomKey(32),selected.Address);
        var link=new PairedSwitch(selected,saved.Token);
        if(await link.Pair(dialog.PairingCode,cancel)!="OK")throw new IOException("Pairing did not finish. Check the Switch ID and start a fresh code on the Switch.");
        saved.Save();trust=saved;await OpenPaired(selected,saved,cancel);
    }
    async Task<bool> OpenPaired(WifiSwitch device,WifiTrust saved,CancellationToken cancel){
        var link=new PairedSwitch(device,saved.Token);
        var reply=await link.Hello(cancel);
        if(reply=="DENIED")throw new IOException("This Switch no longer recognises this PC. Choose Forget Switch and pair it again.");
        if(reply!="OK"){message.Text=reply=="PAUSED"?"The connection was paused on Switch.":"Switch found. Waiting for its library to open…";return false;}
        message.Text="Reading the Switch library…";
        var snapshot=await ReadLibrary(link);
        if(cancel.IsCancellationRequested||trust!=saved||pauseAutomatic||transport.SelectedIndex!=0||catalog!=null)return false;
        if(!saved.Address.Equals(device.Address)){trust=saved with {Address=device.Address};trust.Save();}
        catalog=snapshot;connection=link;view=LibraryView.Games;BindArtwork();ShowRows();return true;
    }
    internal async Task CheckAutomatic(){
        if(IsDisposed||searching||Busy||pauseAutomatic||transport.SelectedIndex!=0||trust==null||DateTime.UtcNow<nextDiscovery)return;
        if(catalog!=null&&connection is not PairedSwitch)return;
        nextDiscovery=DateTime.UtcNow.AddSeconds(connection==null?3:12);searching=true;
        var current=trust;var cancel=lifetime.Token;
        try{
            if(connection is PairedSwitch active){
                if(await active.Hello(cancel)!="OK"&&!Busy&&ReferenceEquals(active,connection))Reset();
                return;
            }
            var devices=await PairedSwitch.Discover(current.Address,cancel);
            var known=devices.FirstOrDefault(d=>d.Fingerprint==current.Fingerprint);
            if(known!=null&&!Busy&&!pauseAutomatic&&catalog==null&&!cancel.IsCancellationRequested&&current==trust)await OpenPaired(known,current,cancel);
        }catch(InvalidDataException ex){
            if(!cancel.IsCancellationRequested&&!Busy && current==trust && catalog==null){
                message.Text=ex.Message;
                nextDiscovery=DateTime.UtcNow.AddSeconds(15);
            }
        }catch(Exception ex)when(ex is IOException or System.Net.Sockets.SocketException or OperationCanceledException or System.Security.Authentication.AuthenticationException or UnauthorizedAccessException or System.Net.NetworkInformation.NetworkInformationException){
            if(!cancel.IsCancellationRequested&&!Busy){if(connection is PairedSwitch)Reset();message.Text=ex.Message;}
        }finally{searching=false;}
    }
    Task ForgetSwitch(){
        if(MessageBox.Show(this,"Remove this Switch from this PC? To pair again, choose Forget paired PC on your Switch first.","Forget Switch",MessageBoxButtons.OKCancel)==DialogResult.OK){
            WifiTrust.Forget();trust=null;pauseAutomatic=true;Reset();
        }return Task.CompletedTask;
    }
}
