using System.IO.MemoryMappedFiles;
using System.Text;
using DragonTray;

internal static class Checks
{
    static int count;
    static void Expect(bool result,string message)
    {
        if (!result) throw new Exception(message);
        count++;
    }

    [STAThread]
    public static void Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        string channel="DragonFixture"+Guid.NewGuid().ToString("N");
        var s=new Settings("192.0.2.1", @"C:\fixture\identity", @"C:\fixture\hosts",channel,
            ["book"], ["lg"], ["old-tv"],@"C:\fixture\absent");
        var borders=Edge.Parse(["section: links","desktop:"," left(0,22) = old-tv(55,100)",
            "left(22,100) = book","up(3,53) = lg","book:","right = desktop","end"],s,"Desktop");
        Expect(borders.Length==3,"no reverse routes");
        var screen=new Rectangle(-1000,0,1000,1000);
        Expect(borders[0].Device=="legacy","legacy classification");
        Expect(!borders[0].Contains(-1000,220,screen),"end exclusive");
        Expect(borders[1].Contains(-1000,220,screen),"begin inclusive");
        Expect(!borders[1].Contains(-999,500,screen),"interior");
        Expect(borders[2].Contains(-970,0,screen),"top entry");
        Expect(!borders[2].Contains(-471,1,screen),"top interior");
        Expect(!borders[2].Contains(-470,0,screen),"top boundary");
        try
        {
            Edge.Parse(["section: links","desktop:","down(75,25) = lg"],s,"desktop");
            throw new Exception("inverted range accepted");
        }
        catch (InvalidDataException) { count++; }
        var command=Receiver.Command(s);
        Expect(command.ArgumentList.Contains("-oStrictHostKeyChecking=yes"),"SSH trust");
        Expect(command.ArgumentList.Contains("-oBatchMode=yes"),"no credential prompt");
        Expect(command.ArgumentList.Last().Contains("MixerCapture") &&
            command.ArgumentList.Last().Contains("hw:LGSIC,2 "),"mixer only");
        byte[] samples=[0,0,0,128,0,0,255,127], output=new byte[4];
        Expect(Receiver.ConvertBlock(samples,output,100)==32768,"peak");
        Expect(BitConverter.ToInt16(output)==-32768 && BitConverter.ToInt16(output,2)==32767,"stereo extremes");
        Receiver.ConvertBlock(samples,output,40);
        Expect(BitConverter.ToInt16(output)==-13107 && BitConverter.ToInt16(output,2)==13106,"gain");
        Receiver.ConvertBlock(samples,output,0);
        Expect(output.All(v=>v==0),"silence");
        var audio=new Audio(s);
        Expect(!audio.Read().Exists,"no listener");
        var prefix=@"Local\"+channel;
        using var status=MemoryMappedFile.CreateNew(prefix+"status",4096);
        using var writer=status.CreateViewAccessor();
        using var gain=MemoryMappedFile.CreateNew(prefix+"gain",4);
        using var level=gain.CreateViewAccessor();
        using var changed=new EventWaitHandle(false,EventResetMode.AutoReset,prefix+"apply-gain");
        using var stop=new EventWaitHandle(false,EventResetMode.AutoReset,prefix+"stop");
        void Publish(long time)
        {
            var b=Encoding.UTF8.GetBytes("{\"stream\":\"playing\",\"gain_control\":true,\"blocks\":123,\"volume\":40,\"updated\":"+time+"}\0");
            writer.WriteArray(0,b,0,b.Length);
        }
        Publish(1000);
        Expect(!audio.Read().Playing,"stale status");
        Publish(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        Expect(audio.Read()==new Audio.Status("playing",40,123,true),"live status");
        audio.Gain(119);
        Expect(changed.WaitOne(50) && level.ReadInt32(0)==100,"gain IPC");
        audio.Signal("stop");
        Expect(stop.WaitOne(50),"isolated Stop");
        if (args.Length==1)
        {
            // Render to an offscreen bitmap only. No window is shown or activated.
            using var ctrl=new Controller(s);
            using var flyout=new Flyout(ctrl);
            flyout.Apply(new("Dragon controls","This PC  ·  Dragon running",new(true,true,"Live · 48 kHz stereo"),
                new(false,true,"Block all mapped edges"),new(false,true,"Pointer entry paused"),
                new(true,true,"Pointer entry allowed"),"Windows default output",40,""));
            // Keep the local laptop label out of the public example.
            var laptop=flyout.Controls.OfType<CheckBox>().Single(row=>row.AccessibleDescription=="Pointer entry paused");
            laptop.Text=laptop.AccessibleName="Laptop";
            using var pixels=new Bitmap(flyout.Width,flyout.Height);
            flyout.DrawToBitmap(pixels,new Rectangle(Point.Empty,pixels.Size));
            // Hidden parents don't send WM_PRINT to their child HWNDs.
            foreach (Control child in flyout.Controls)
            {
                Expect(flyout.ClientRectangle.Contains(child.Bounds),"control outside panel");
                child.DrawToBitmap(pixels,child.Bounds);
            }
            pixels.Save(args[0],System.Drawing.Imaging.ImageFormat.Png);
        }
        Console.WriteLine($"PASS {count} checks");
    }
}
