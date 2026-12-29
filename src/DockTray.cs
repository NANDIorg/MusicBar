using System;
using System.ComponentModel;
using System.Drawing;
using System.Reflection;
using System.Threading;
using System.Windows;
using Forms = System.Windows.Forms;

namespace MusicBar
{
    // The WPF application owns the server. Hiding or restoring its settings
    // window must never replace the server, its session key or the USB tunnel.
    internal sealed class DockTray : IDisposable
    {
        private readonly Application app;
        private readonly Window window;
        private readonly Forms.NotifyIcon tray;
        private readonly Forms.ContextMenu menu;
        private readonly Icon icon;
        private readonly RegisteredWaitHandle activation;
        private bool exiting;

        internal DockTray(Application app, Window window, EventWaitHandle reopen)
        {
            this.app=app;
            this.window=window;
            app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
            icon=Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location);
            var open=new Forms.MenuItem("Открыть", delegate { Show(); }) { DefaultItem=true };
            menu=new Forms.ContextMenu(new[] {
                open, new Forms.MenuItem("-"), new Forms.MenuItem("Выйти", delegate { Exit(); })
            });
            tray=new Forms.NotifyIcon {
                Text="MusicBar", Icon=icon ?? SystemIcons.Application, ContextMenu=menu
            };
            tray.MouseClick+=delegate(object sender, Forms.MouseEventArgs e) {
                if(e.Button==Forms.MouseButtons.Left) Show();
            };
            tray.Visible=true;
            window.Closing+=OnClosing;
            app.SessionEnding+=OnSessionEnding;
            activation=ThreadPool.RegisterWaitForSingleObject(reopen, delegate {
                if(!window.Dispatcher.HasShutdownStarted)
                    window.Dispatcher.BeginInvoke(new Action(Show));
            },null,Timeout.Infinite,false);
        }

        private void OnClosing(object sender, CancelEventArgs e)
        {
            if(exiting) return;
            e.Cancel=true;
            window.Hide();
        }

        private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
        {
            // Windows sign-out and shutdown must still finish normally.
            exiting=true;
        }

        internal void Show()
        {
            if(exiting) return;
            foreach(Window child in window.OwnedWindows)
                if(child.IsVisible && child is PageEditor) {
                    if(child.WindowState==WindowState.Minimized)child.WindowState=WindowState.Normal;
                    child.Activate();
                    return;
                }
            if(window.WindowState==WindowState.Minimized) window.WindowState=WindowState.Normal;
            if(!window.IsVisible) window.Show();
            if(window.ShowActivated) window.Activate();
        }

        internal void Exit()
        {
            if(exiting) return;
            exiting=true;
            app.Shutdown();
        }

        public void Dispose()
        {
            exiting=true;
            activation.Unregister(null);
            window.Closing-=OnClosing;
            app.SessionEnding-=OnSessionEnding;
            tray.Visible=false;
            tray.Dispose();
            menu.Dispose();
            if(icon!=null) icon.Dispose();
        }
    }
}
