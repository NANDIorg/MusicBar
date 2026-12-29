using System;
using System.Windows.Forms;
using System.Reflection;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Accessibility;
namespace MusicBar {
    class MediaState { public string Title="Песня", Artist="Один, Два"; public bool Available=true; }
    class MusicMixer {
        internal static bool IsMusic(uint id) { return id==Process.GetCurrentProcess().Id; }
    }
    static class LikeAction {
        internal static void RequestPlayer(IntPtr h,uint owner) { }
        internal static bool Apply(IntPtr h,uint owner,Func<IAccessible> verify,Func<bool> confirmed){
            var control=verify();
            if(control==null || !MusicMixer.IsMusic(owner))return false;
            control.accDoDefaultAction(0);
            return confirmed();
        }
    }
    sealed class Sample:AccessibleObject
    {
        public readonly List<Sample> Items=new List<Sample>();
        private readonly AccessibleRole role;
        public int PressCount;
        public AccessibleStates Flags=AccessibleStates.Focusable;
        private string text;
        public Sample(string title, int r, params Sample[] items) {
            text=title;role=(AccessibleRole)r;Items.AddRange(items);
        }
        public override string Name { get {return text;} set {text=value;} }
        public override AccessibleRole Role { get {return role;} }
        public override AccessibleStates State { get {return Flags;} }
        public override int GetChildCount(){return Items.Count;}
        public override AccessibleObject GetChild(int i) {return Items[i];}
        public override string DefaultAction {get{return "toggle";}}
        public override void DoDefaultAction(){ PressCount++; Flags^=AccessibleStates.Pressed; }
        public override AccessibleObject HitTest(int x,int y){return this;}
    }
    // Only the simulated heart belonging to this process can receive an action.
    static class LikeTests {
        static void Set(LikeBridge bridge,string name,object value){
            typeof(LikeBridge).GetField(name,BindingFlags.NonPublic|BindingFlags.Instance).SetValue(bridge,value);
        }
        static void Require(bool good,string name){
            if(!good)throw new Exception(name);
            Console.WriteLine("OK "+name);
        }
        [STAThread] public static void Main(){
            using(var form=new Form()){
                var b=new LikeBridge();
                var heart=new Sample("Нравится",43);
                var dislike=new Sample("Не нравится",43);
                var title=new Sample("Песня",41);
                var outside=new Sample("Нравится",43);
                var song=new MediaState();
                var player=new Sample("Плеер",16,new Sample("",20,dislike,title,heart),
                    new Sample("Предыдущая песня",43),new Sample("Следующая песня",43));
                var artists=new Sample("",20,new Sample("Один",41),new Sample("Два",41));
                var panel=new Sample("",20,outside,artists,player);
                Set(b,"window",form.Handle);
                Set(b,"owner",(uint)Process.GetCurrentProcess().Id);
                Set(b,"panel",panel);
                var start=b.Read(song);
                Require(start==false,"unliked in MSAA");
                heart.Flags=AccessibleStates.Offscreen|AccessibleStates.Focusable;
                Require(b.Read(song)==false,"offscreen heart remains readable");
                heart.Flags|=AccessibleStates.Pressed;
                Require(b.Read(song)==true,"offscreen liked state remains readable");
                heart.Flags=AccessibleStates.Focusable;
                title.Name="Песня (feat. Гость)";
                Require(b.Read(song)==false,"Windows omits featured artist credit");
                title.Name="Песня (prod. by Автор)";
                Require(b.Read(song)==false,"producer credit is not a different track");
                Require(!LikeBridge.TitleMatches("песня (remix)","Песня") &&
                    !LikeBridge.TitleMatches("песня (live)","Песня") &&
                    !LikeBridge.TitleMatches("песня 2 (feat. автор)","Песня"),
                    "different editions and longer titles remain distinct");
                title.Name="Песня";
                Require(!b.CanReconnect && b.Reconnect(song,()=>true)==null,"no reconnect on a healthy player");
                Set(b,"canReconnect",true);
                Require(!b.Reconnect(song,()=>false).HasValue && heart.PressCount==0,"expired reconnect ignored");
                Require(b.Reconnect(song,()=>true)==false && heart.PressCount==0,"reconnect only reads the recovered heart");
                Set(b,"canReconnect",false);
                Require(b.TrySet(song,true,()=>true) && heart.PressCount==1 && b.Read(song)==true,"press and read back like");
                Require(b.TrySet(song,true,()=>true) && heart.PressCount==1,"already liked skips action");
                Require(!b.TrySet(song,false,()=>false) && heart.PressCount==1,"expired request ignored");
                Require(b.TrySet(song,false,()=>true) && heart.PressCount==2 && b.Read(song)==false,"press and read back unlike");
                heart.Flags=AccessibleStates.Focused|AccessibleStates.Focusable;
                Require(b.Read(song)==false,"focus does not imply liked");
                heart.Flags=AccessibleStates.Mixed;
                Require(!b.TrySet(song,true,()=>true),"mixed ignored");
                heart.Flags=AccessibleStates.Focusable;
                title.Name="Песня 2";
                Require(!b.TrySet(song,true,()=>true),"wrong title blocked");
                title.Name="Песня";
                Set(b,"panel",panel);
                artists.Items[0].Name="Другой";
                Require(!b.TrySet(song,true,()=>true),"wrong artist blocked");
                artists.Items[0].Name="Один";
                Set(b,"panel",panel);
                panel.Items.Remove(artists);
                player.Items.Insert(0,new Sample("Один, Два —",41));
                Require(b.Read(song)==false,"compact player with artist prefix");
                player.Items[0].Name="Другой —";
                Require(!b.TrySet(song,true,()=>true),"wrong compact prefix blocked");
                player.Items.RemoveAt(0);
                panel.Items.Add(artists);
                Set(b,"panel",panel);
                player.Items.Add(new Sample("Нравится",43));
                Require(!b.TrySet(song,true,()=>true),"ambiguous buttons blocked");
                Require(heart.PressCount==2 && outside.PressCount==0 && dislike.PressCount==0,"only the two requested toggles reached the right heart");
            }
        }
    }
}
