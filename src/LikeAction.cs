using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Automation.Provider;
using Accessibility;

namespace MusicBar
{
    internal static class LikeAction
    {
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h,out uint id);
        [DllImport("oleacc.dll")] private static extern int WindowFromAccessibleObject(IAccessible obj,out IntPtr h);

        private static bool SameOwner(IntPtr h,uint owner)
        {
            uint id;
            return GetWindowThreadProcessId(h,out id)!=0 && id==owner && MusicMixer.IsMusic(id);
        }

        // Explicit reconnect can request the accessibility tree, but never
        // changes window placement or keyboard focus if the document is asleep.
        internal static void RequestPlayer(IntPtr h,uint owner)
        {
            if(!SameOwner(h,owner))return;
            try
            {
                var root=AutomationElement.FromHandle(h);
                if(root!=null)TreeWalker.RawViewWalker.GetLastChild(root);
            }
            catch(Exception) { /* The provider can disappear; retry via MSAA. */ }
        }

        // A client-side InvokePattern can foreground even a minimized player.
        // Query Chromium's own toggle on the exact MSAA button matched by
        // LikeBridge. There is deliberately no focus-taking fallback.
        private static IRawElementProviderSimple Provider(IntPtr h,IAccessible heart)
        {
            IntPtr target;
            var service=heart as LikeBridge.IServiceProvider;
            if(service==null || WindowFromAccessibleObject(heart,out target)!=0 || target!=h)return null;
            var sid=typeof(IAccessible).GUID;
            var iid=typeof(IRawElementProviderSimple).GUID;
            IntPtr ptr;
            if(service.QueryService(ref sid,ref iid,out ptr)!=0 || ptr==IntPtr.Zero)return null;
            try {return Marshal.GetObjectForIUnknown(ptr) as IRawElementProviderSimple;}
            finally {Marshal.Release(ptr);}
        }

        internal static IToggleProvider MatchToggle(IRawElementProviderSimple raw,IAccessible heart,Func<IAccessible> verify)
        {
            if(raw==null || !"Нравится".Equals(raw.GetPropertyValue(AutomationElement.NameProperty.Id)) ||
                !Object.Equals(true,raw.GetPropertyValue(AutomationElement.IsEnabledProperty.Id)) ||
                !ControlType.Button.Id.Equals(raw.GetPropertyValue(AutomationElement.ControlTypeProperty.Id)))return null;
            var toggle=raw.GetPatternProvider(TogglePattern.Pattern.Id) as IToggleProvider;
            if(toggle==null)return null;
            var state=toggle.ToggleState;
            if(state!=ToggleState.On && state!=ToggleState.Off)return null;
            var fresh=verify();
            if(fresh==null)return null;
            var flags=fresh.get_accState(0);
            if(flags==null || LikeBridge.Decode(Convert.ToInt32(flags))!=(state==ToggleState.On))return null;
            // Geometry is an identity check only. No mouse input is sent.
            int x,y,w,height,x2,y2,w2,height2;
            heart.accLocation(out x,out y,out w,out height,0);
            fresh.accLocation(out x2,out y2,out w2,out height2,0);
            if(w<=0 || height<=0 || x!=x2 || y!=y2 || w!=w2 || height!=height2)return null;
            return toggle;
        }

        internal static IToggleProvider Locate(IntPtr h,Func<IAccessible> verify)
        {
            var heart=verify();
            return heart==null ? null : MatchToggle(Provider(h,heart),heart,verify);
        }

        internal static bool Apply(IntPtr h,uint owner,Func<IAccessible> verify,Func<bool> confirmed)
        {
            if(!SameOwner(h,owner))return false;
            var toggle=Locate(h,verify);
            if(toggle==null || !SameOwner(h,owner))return false;
            toggle.Toggle();
            // The desktop and phone share a lock while the state propagates.
            // A second toggle could undo the first. Only retry reads.
            foreach(int delay in new[]{160,190,250})
            {
                Thread.Sleep(delay);
                if(confirmed())break;
            }
            return true;
        }
    }
}
