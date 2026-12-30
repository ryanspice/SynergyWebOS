using System.Drawing;
using System.Windows.Forms;

namespace DragonTray;

internal sealed class ControllerPanel : Form
{
    static readonly string[] Axes=["Left ↔","Left ↕","Right ↔","Right ↕"];
    readonly string path;
    readonly Func<int,int[]?> read;
    readonly PadProfile[] pads;
    readonly Palette colors=Palette.Current();
    readonly Label[] status=new Label[ControllerProfile.Slots];
    readonly ComboBox[] routes=new ComboBox[ControllerProfile.Slots];
    readonly Button[] fixes=new Button[ControllerProfile.Slots];
    readonly NumericUpDown[,] zones=new NumericUpDown[ControllerProfile.Slots,4];
    readonly List<int[]>?[] samples=new List<int[]>?[ControllerProfile.Slots];
    readonly Label note;
    readonly System.Windows.Forms.Timer timer=new(){Interval=50};
    bool loading;
    int tick;

    public ControllerPanel(string? path=null,Func<int,int[]?>? read=null)
    {
        this.path=path??ControllerProfile.FilePath;
        this.read=read??ControllerProfile.Read;
        var saved=ControllerProfile.Load(this.path);
        pads=saved??ControllerProfile.Defaults();
        Text="Dragon Connect   ·   Controllers";
        StartPosition=FormStartPosition.CenterScreen;
        FormBorderStyle=FormBorderStyle.FixedDialog;
        MaximizeBox=false;
        AutoScaleDimensions=new SizeF(96,96);
        AutoScaleMode=AutoScaleMode.Dpi;
        ClientSize=new Size(600,548);
        BackColor=colors.Ground;
        Label Line(string text,int x,int y,int width,int height,Color color,float size=10,bool strong=false)
        {
            var label=new Label {Text=text,ForeColor=color,Location=new Point(x,y),Size=new Size(width,height),
                Font=new Font("Segoe UI",size,strong?FontStyle.Bold:FontStyle.Regular),
                AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft};
            Controls.Add(label);
            return label;
        }
        Line("Controllers",20,12,360,34,colors.Ink,16,true);
        Line("Changes apply to the TV straight away. Dead zones are % of stick travel.",20,46,560,24,colors.Muted,9);
        loading=true;
        for(int i=0;i<ControllerProfile.Slots;i++)
        {
            int slot=i,y=80+i*102;
            Line($"CONTROLLER {i+1}",20,y,130,26,colors.Accent,9,true);
            status[i]=Line("",150,y,190,26,colors.Ink);
            var route=routes[i]=new ComboBox {DropDownStyle=ComboBoxStyle.DropDownList,Location=new Point(350,y),
                Size=new Size(230,28),Font=new Font("Segoe UI",9.5f),BackColor=colors.Card,ForeColor=colors.Ink,
                FlatStyle=FlatStyle.Flat,AccessibleName=$"Controller {i+1} destination"};
            route.Items.AddRange(["Send to TV when it has focus","Never send to TV"]);
            route.SelectedIndex=pads[i].ToTv?0:1;
            route.SelectedIndexChanged+=(_,_)=>Store(slot);
            Controls.Add(route);
            for(int a=0;a<4;a++)
            {
                Line(Axes[a],20+a*108,y+30,100,22,colors.Muted,9);
                var zone=zones[i,a]=new NumericUpDown {Maximum=ControllerProfile.MaxZone,Value=pads[i].Zones[a],
                    Location=new Point(22+a*108,y+54),Size=new Size(78,28),Font=new Font("Segoe UI",10),
                    BackColor=colors.Card,ForeColor=colors.Ink,BorderStyle=BorderStyle.FixedSingle,
                    AccessibleName=$"Controller {i+1} {Axes[a]} dead zone"};
                zone.ValueChanged+=(_,_)=>Store(slot);
                Controls.Add(zone);
            }
            var fix=fixes[i]=new Button {Text="Fix drift",Location=new Point(462,y+50),Size=new Size(118,34),
                BackColor=colors.Accent,ForeColor=colors.OnAccent,FlatStyle=FlatStyle.Flat,
                AccessibleName=$"Fix controller {i+1} drift"};
            fix.FlatAppearance.BorderSize=0;
            fix.Click+=(_,_)=>StartFix(slot);
            fix.EnabledChanged+=(_,_)=>fix.BackColor=fix.Enabled?colors.Accent:colors.Hover;
            Controls.Add(fix);
        }
        loading=false;
        note=Line(saved==null?"Saved settings could not be read. Changing anything here replaces them.":
            "Fix drift: push both sticks fully each way, let go, then click.",20,494,560,40,
            saved==null?colors.Warning:colors.Muted,9);
        timer.Tick+=(_,_)=>Poll();
        Shown+=(_,_)=>timer.Start();
        FormClosed+=(_,_)=>timer.Dispose();
        KeyPreview=true;
        KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Escape)Close();};
        Poll();
    }

    internal void StartFix(int slot)
    {
        samples[slot]=[];
        fixes[slot].Enabled=false;
        note.ForeColor=colors.Muted;
        note.Text=$"Measuring controller {slot+1}. Leave the sticks alone…";
    }

    internal void Poll()
    {
        // Asking Windows about an empty slot is slow, so do that once a second.
        bool all=tick++%20==0;
        for(int i=0;i<ControllerProfile.Slots;i++)
        {
            if(!all && !routes[i].Enabled)continue;
            var sticks=read(i);
            bool on=sticks!=null;
            routes[i].Enabled=on;
            for(int a=0;a<4;a++)zones[i,a].Enabled=on;
            if(samples[i]==null)fixes[i].Enabled=on;
            string text=on?$"Connected · L {Percent(sticks![0])},{Percent(sticks[1])}  R {Percent(sticks[2])},{Percent(sticks[3])}":"Not connected";
            if(status[i].Text!=text)status[i].Text=text;
            status[i].ForeColor=on?colors.Ink:colors.Muted;
            if(samples[i] is not {} rest)continue;
            if(sticks==null){samples[i]=null;note.Text=$"Controller {i+1} disconnected. Drift was not changed.";continue;}
            rest.Add(sticks);
            if(rest.Count<30)continue;
            samples[i]=null;fixes[i].Enabled=true;
            var measured=ControllerProfile.Measure(rest);
            loading=true;
            for(int a=0;a<4;a++)zones[i,a].Value=measured[a];
            loading=false;
            if(Store(i))note.Text=$"Controller {i+1} set. Check that every stick direction still reaches its end.";
        }
    }

    static int Percent(int value)=>(int)Math.Round(value*100/32767.0);

    bool Store(int slot)
    {
        if(loading)return false;
        pads[slot]=new(routes[slot].SelectedIndex==0,[.. Enumerable.Range(0,4).Select(a=>(int)zones[slot,a].Value)]);
        try { ControllerProfile.Save(path,pads); }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        {
            note.ForeColor=colors.Warning;
            note.Text="Settings could not be saved: "+ex.Message;
            return false;
        }
        note.ForeColor=colors.Muted;
        note.Text=$"Controller {slot+1} saved.";
        return true;
    }
}
