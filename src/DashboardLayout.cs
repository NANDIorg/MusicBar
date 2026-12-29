using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace MusicBar
{
    internal sealed class DashboardPage
    {
        public string name {get;set;}
        public List<string> widgets {get;set;}
    }

    // The active page belongs to the viewer. Only page definitions are shared.
    internal sealed class DashboardLayout
    {
        public int version {get;set;}
        public int revision {get;set;}
        public List<DashboardPage> pages {get;set;}

        internal const int MaxBytes = 16384;
        internal static readonly UTF8Encoding Utf8 = new UTF8Encoding(false,true);
        private static readonly HashSet<string> Catalog = new HashSet<string>(StringComparer.Ordinal) {
            "player","cpu","gpu","memory","clock","track","controls","volume","temp","cover"
        };

        internal static DashboardLayout Defaults()
        {
            return new DashboardLayout {version=1, pages=new List<DashboardPage>{
                new DashboardPage {name="Обзор",widgets=new List<string>{"player","cpu","gpu","memory"}},
                new DashboardPage {name="Музыка",widgets=new List<string>{"player"}},
                new DashboardPage {name="Нагрузка",widgets=new List<string>{"cpu","gpu","temp","memory"}},
                new DashboardPage {name="Часы",widgets=new List<string>{"clock"}}
            }};
        }

        internal DashboardLayout Copy()
        {
            return new DashboardLayout {version=version,revision=revision,pages=pages.Select(p=>
                new DashboardPage {name=p.name,widgets=new List<string>(p.widgets)}).ToList()};
        }

        internal bool Valid()
        {
            if(version!=1 || revision<0 || pages==null || pages.Count<1 || pages.Count>12)return false;
            foreach(var p in pages){
                if(p==null || String.IsNullOrWhiteSpace(p.name) || p.name.Length>24 ||
                    p.name.Any(Char.IsControl) || p.widgets==null || p.widgets.Count<1 ||
                    p.widgets.Count>Catalog.Count || !p.widgets.All(Catalog.Contains) ||
                    p.widgets.Distinct(StringComparer.Ordinal).Count()!=p.widgets.Count) return false;
                try { Utf8.GetByteCount(p.name); }
                catch(EncoderFallbackException) { return false; }
            }
            return true;
        }

        // Parse plain JSON values first. Reject unexpected properties and
        // coercions such as a widget ID supplied as a number.
        internal static DashboardLayout Parse(byte[] data)
        {
            if(data==null || data.Length<2 || data.Length>MaxBytes)return null;
            try {
                var json=new JavaScriptSerializer {MaxJsonLength=MaxBytes,RecursionLimit=10};
                var obj=json.DeserializeObject(Utf8.GetString(data)) as Dictionary<string,object>;
                object schema,rev,rows;
                if(obj==null || obj.Count!=3 || !obj.TryGetValue("version",out schema) || !(schema is int) ||
                    !obj.TryGetValue("revision",out rev) || !(rev is int) ||
                    !obj.TryGetValue("pages",out rows) || !(rows is object[]))return null;
                var result=new DashboardLayout {version=(int)schema,revision=(int)rev,pages=new List<DashboardPage>()};
                foreach(var row in (object[])rows){
                    object name,widgets;
                    var fields=row as Dictionary<string,object>;
                    if(fields==null || fields.Count!=2 || !fields.TryGetValue("name",out name) ||
                        !(name is string) || !fields.TryGetValue("widgets",out widgets) || !(widgets is object[]))return null;
                    result.pages.Add(new DashboardPage {name=(string)name,
                        widgets=((object[])widgets).Select(x=>x as string).ToList()});
                }
                return result.Valid()?result:null;
            }
            catch(ArgumentException) { return null; }
            catch(InvalidOperationException) { return null; }
            catch(FormatException) { return null; }
            catch(OverflowException) { return null; }
        }
    }
}
