// Offline substitute. No USB, ADB, network or shell APIs are used.
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

internal class Stub
{
    const string socket = "tcp:55331";
    static int Error(string msg)
    {
        Console.Error.WriteLine("error: "+msg);
        return 1;
    }

    static void Note(string file,string msg)
    {
        File.AppendAllText(file+".txt",msg+Environment.NewLine);
    }

    static int Invalid(string reason)
    {
        Note("invalid",reason);
        return Error(reason);
    }

    static int Main(string[] argv)
    {
        Directory.SetCurrentDirectory(AppDomain.CurrentDomain.BaseDirectory);
        var args=String.Join(" ",argv);
        if(args=="--offline-picker-server")
        {
            // Some production versions compare local server process start times.
            Console.WriteLine("mock ready"); Console.Out.Flush();
            Console.ReadLine();
            return 0;
        }
        string key=new string('b',48);
        if(args.Contains(key))return Invalid("Key on command line");
        Note("calls",args);
        var rows=File.ReadAllLines("devices.txt");
        if(args=="devices -l")
        {
            Console.WriteLine("List of devices attached");
            foreach(var row in rows)Console.WriteLine(row);
            Console.WriteLine();
            return 0;
        }
        if(args=="track-devices --proto-text")
        {
            var data=File.ReadAllBytes("snapshots.bin");
            if(data.Length==0)return Error("unknown option --proto-text");
            var output=Console.OpenStandardOutput();
            output.Write(data,0,2);output.Flush();
            System.Threading.Thread.Sleep(35);
            output.Write(data,2,data.Length-2);output.Flush();
            // Stay connected until the test requests Refresh or StopWatch.
            System.Threading.Thread.Sleep(9000);
            return 0;
        }
        var m=Regex.Match(args,@"^-t ([1-9]\d*) (.+)$");
        if(!m.Success)return Invalid("Non-targeted command "+args);
        string id=m.Groups[1].Value, cmd=m.Groups[2].Value;
        var line=rows.FirstOrDefault(x=>x.TrimEnd().EndsWith("transport_id:"+id,StringComparison.Ordinal));
        if(line==null)return Error("transport not found");
        var cols=Regex.Split(line,@"\s+");
        if(cmd=="get-state")
        {
            if(cols[1]!="device")return Error("device "+cols[1]);
            Console.WriteLine(cols[1]);return 0;
        }
        if(cmd=="get-devpath")
        {
            string path=cols.FirstOrDefault(c=>c.StartsWith("usb:"));
            Console.WriteLine(path??"unknown");return 0;
        }
        if(cols[1]!="device")return Invalid("Action on unavailable device "+id);
        if(cmd=="shell input keyevent KEYCODE_WAKEUP")
        {
            Note("events","wake "+id);
            switch(File.ReadAllText("wake.txt"))
            {
                case "unsupported": return Error("unsupported command");
                case "denied":
                    Console.Error.WriteLine("java.lang.SecurityException: permission denied");
                    return 0;
                case "replaced":
                    File.WriteAllLines("devices.txt",rows.Select(row=>
                        row==line ? row.Replace(cols[0],"TEST_REPLACEMENT") : row));
                    break;
            }
            return 0;
        }
        if(cmd=="shell dumpsys window policy")
        {
            string guard=File.ReadAllText("guard.txt");
            Console.WriteLine("    unused=DO_NOT_LOG");
            if(guard=="unknown")return 0;
            Console.WriteLine(guard=="hidden"?"    showing=false":"    showing=true");
            if(guard=="secure"||guard=="ambiguous")Console.WriteLine("    secure=true");
            if(guard=="secure"||guard=="missing")return 0;
            Console.WriteLine(guard=="partial"?"    mLabel=secure=false":"    secure=false");
            if(guard=="conflict")Console.WriteLine("    showing=false");
            if(guard=="error")return Error("invalid policy");
            if(guard=="replacement")
                File.WriteAllLines("devices.txt",rows.Select(row=>
                    row==line ? row.Replace(cols[0],"TEST_REPLACEMENT") : row));
            return 0;
        }
        if(cmd=="shell wm dismiss-keyguard")
        {
            string guard=File.ReadAllText("guard.txt");
            Note("events","dismiss "+id);
            if(guard=="refused")return Error("not allowed");
            if(guard=="stays")return 0;
            if(guard!="swipe")return Invalid("Dismiss without confirmed swipe screen");
            File.WriteAllText("guard.txt","hidden");
            return 0;
        }
        if(cmd=="shell -n getprop ro.product.model")
        {
            string model=cols.FirstOrDefault(c=>c.StartsWith("model:"));
            if(model==null)return Error("unknown model");
            Console.WriteLine(model.Substring(6).Replace('_',' ')); return 0;
        }
        string packageFile="app-"+id+".txt";
        string app=File.Exists(packageFile)?File.ReadAllText(packageFile):"absent";
        if(cmd=="shell pm path --user current org.nandiorg.musicbar")
        {
            if(app=="absent")return 1;
            if(app=="unsupported")return Error("unknown option");
            if(app=="unknown"){Console.WriteLine("Package manager unavailable");return 0;}
            if(app=="replace-probe")
                File.WriteAllLines("devices.txt",rows.Select(row=>
                    row==line ? row.Replace(cols[0],"TEST_REPLACEMENT") : row));
            Console.WriteLine("package:/data/app/org.nandiorg.musicbar-abc/base.apk");
            Console.WriteLine("package:/data/app/org.nandiorg.musicbar-abc/split_config.apk");
            return 0;
        }
        string rules="rules-"+id+".txt";
        string listing=File.Exists(rules)?File.ReadAllText(rules):"";
        if(cmd=="reverse --list")
        {
            Console.WriteLine(listing); return 0;
        }
        string own="UsbFfs "+socket+" "+socket;
        if(cmd=="reverse --no-rebind "+socket+" "+socket)
        {
            if(listing.Contains(" "+socket+" "))return Error("cannot rebind existing socket");
            File.AppendAllText(rules,own+Environment.NewLine);
            Note("events","create "+id);return 0;
        }
        if(cmd=="reverse --remove "+socket)
        {
            if(!listing.Contains(own))return Invalid("Removal of unowned rule "+id);
            File.WriteAllText(rules,listing.Replace(own+Environment.NewLine,""));
            Note("events","remove "+id);return 0;
        }
        if(cmd=="shell -T sh")
        {
            // Inspect the actual bytes delivered to the Android shell. Console.In
            // may consume a UTF-8 BOM, hiding an invalid prefix on the command.
            string data;
            using(var bytes=new MemoryStream())
            {
                Console.OpenStandardInput().CopyTo(bytes);
                data=System.Text.Encoding.ASCII.GetString(bytes.ToArray());
            }
            const string start="exec am start -a android.intent.action.VIEW ";
            string url=" -d 'http://127.0.0.1:55331/#"+key+"'\n";
            if(!listing.Contains(own))return Invalid("Opened panel before reverse "+id);
            if(data==start+"-n org.nandiorg.musicbar/.MainActivity"+url)
            {
                if(app=="absent"||app=="unsupported"||app=="unknown")return Invalid("App launch without package "+id);
                Note("events","app "+id);
                Console.Write("Starting: Intent "+url);
                if(app=="replace-launch")
                    File.WriteAllLines("devices.txt",rows.Select(row=>
                        row==line ? row.Replace(cols[0],"TEST_REPLACEMENT") : row));
                if(app=="replace-launch"||app=="missing-activity"){Console.Error.WriteLine("Error type 3");return 0;}
                if(app=="denied"){Console.WriteLine("Permission Denial: "+url);return 0;}
                if(app=="failed")return Error("Activity not found");
                if(app=="running")Console.Error.WriteLine("Warning: Activity not started, intent has been delivered to currently running top-most instance.");
                return 0;
            }
            if(data!=start+"-c android.intent.category.BROWSABLE"+url)return Invalid("Incorrect browser intent");
            if(File.ReadAllText("badbrowser.txt")=="on")
            {
                Console.Error.WriteLine("Error: unable to resolve intent");
                Note("events","failed "+id);return 0;
            }
            Note("events","open "+id);Console.WriteLine("Starting: Intent ...");return 0;
        }
        return Invalid("Unexpected command "+cmd);
    }
}
