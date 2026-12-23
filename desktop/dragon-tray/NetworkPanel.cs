using System.Drawing;
using System.Windows.Forms;

namespace DragonTray;

internal sealed class NetworkPanel : Form
{
    readonly Controller controller;
    readonly Label[] values=new Label[7];
    readonly Label stamp;
    readonly Button refresh;
    readonly System.Windows.Forms.Timer timer=new(){Interval=1000};
    readonly Palette colors=Palette.Current();
    bool busy;
    long next;
    public NetworkPanel(Controller model)
    {
        controller=model;
        Text="Dragon Connect   ·   Network";
        StartPosition=FormStartPosition.CenterScreen;
        FormBorderStyle=FormBorderStyle.FixedDialog;
        MaximizeBox=false;
        AutoScaleDimensions=new SizeF(96,96);
        AutoScaleMode=AutoScaleMode.Dpi;
        ClientSize=new Size(420,474);
        BackColor=colors.Ground;
        Label Line(string text,int x,int y,int width,int height,Color color,float size=10,bool strong=false)
        {
            var label=new Label {Text=text,ForeColor=color,Location=new Point(x,y),Size=new Size(width,height),
                Font=new Font("Segoe UI",size,strong?FontStyle.Bold:FontStyle.Regular),
                AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft};
            Controls.Add(label);
            return label;
        }
        Line("Network status",20,12,360,34,colors.Ink,16,true);
        string[] names=["Ethernet","Wi-Fi","Route to TV","Ethernet","Wi-Fi","Input connection","Audio"];
        int[] positions=[81,110,139,207,236,265,360];
        Line("THIS PC",20,54,370,26,colors.Accent,9,true);
        Line("BOOK",20,180,370,26,colors.Accent,9,true);
        Line("LG TV",20,306,90,26,colors.Accent,9,true);
        for(int i=0;i<names.Length;i++){
            int y=positions[i];
            Line(names[i],20,y,151,28,colors.Muted);
            values[i]=Line("Checking…",174,y,228,28,colors.Ink,10,true);
        }
        stamp=Line("Checking links…",20,415,253,38,colors.Muted,9);
        refresh=new Button{Text="Refresh",Location=new Point(281,416),Size=new Size(118,36),
            BackColor=colors.Accent,ForeColor=colors.OnAccent,FlatStyle=FlatStyle.Flat};
        refresh.FlatAppearance.BorderSize=0;
        Controls.Add(refresh);
        refresh.Click+=(_,_)=>RefreshLinks();
        var latency=Line("",20,332,380,28,colors.Ink);
        var bridge=Line("",174,305,228,27,colors.Ink);
        void UpdateAudio(){
            var s=controller.State;
            bridge.Text=controller.BridgeLabel;
            latency.Text=s.Network.Contains("router",StringComparison.OrdinalIgnoreCase)?s.Network:s.Network+"   ·   "+controller.RouterLabel;
            values[6].Text=s.Audio.On?s.Health.Split('·')[0].Trim():s.Audio.Detail;
        }
        timer.Tick+=(_,_)=>{UpdateAudio();if(Environment.TickCount64>=next)RefreshLinks();};
        Shown+=(_,_)=>{controller.NetworkOpen=true;controller.Refresh();UpdateAudio();timer.Start();RefreshLinks();};
        FormClosed+=(_,_)=>{controller.NetworkOpen=false;timer.Dispose();};
        KeyPreview=true;
        KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Escape)Close();};
    }

    internal void SetLinks(LinkInfo? local,LinkInfo? book)
    {
        void Set(int i,LinkInfo? sample)
        {
            values[i].Text=LinkInfo.Speed(sample?.Ethernet??-1);
            values[i].ForeColor=sample?.Ethernet is >0 and <1000000000 ? colors.Warning : colors.Ink;
            values[i+1].Text=LinkInfo.Speed(sample?.Wireless??-1);
            values[i+2].Text=sample?.Input??"Unknown";
        }
        Set(0,local); Set(3,book);
    }

    private async void RefreshLinks()
    {
        if(busy)return;
        busy=true;refresh.Enabled=false;
        stamp.Text="Checking links…";
        LinkInfo? local=null,book=null;
        try{
            local=await Task.Run(()=>LinkInfo.Local(controller.TvAddress));
            if(IsDisposed)return;
            SetLinks(local,null);
            var monitor=BookMonitor.Load();
            if(monitor!=null)book=await Task.Run(monitor.Measure);
        }
        catch(Exception ex) when(ex is not OutOfMemoryException){ /* unreachable or unconfigured */ }
        finally{
            busy=false;next=Environment.TickCount64+30000;
            if(!IsDisposed){
                SetLinks(local,book);
                stamp.Text=book==null?"Book status unavailable":$"Updated {DateTime.Now:T}";
                refresh.Enabled=true;
            }
        }
    }
}
