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
        if(cmd=="shell -n getprop ro.product.model")
        {
            string model=cols.FirstOrDefault(c=>c.StartsWith("model:"));
            if(model==null)return Error("unknown model");
            Console.WriteLine(model.Substring(6).Replace('_',' ')); return 0;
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
            string data=Console.In.ReadToEnd().Trim();
            if(!data.Contains("am start")||!data.Contains("android.intent.action.VIEW")
                ||!data.Contains("http://127.0.0.1:55331/#"+key))return Invalid("Incorrect browser intent");
            if(!listing.Contains(own))return Invalid("Opened browser before reverse "+id);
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
