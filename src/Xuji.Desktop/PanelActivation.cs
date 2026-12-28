using System.Windows;
using System.Windows.Threading;

namespace Xuji.Desktop;

// WPF can raise Loaded on logical children of an inactive tab. Start local
// reads once per visible visit, whichever event arrives first.
internal static class PanelActivation {
    internal static void WhenShown(FrameworkElement view,Action read){
        bool active=false;
        void Update(){
            var shown=view.IsLoaded&&view.IsVisible;
            if(active==shown)return;
            active=shown;
            if(shown)read();
        }
        view.IsVisibleChanged+=(_,_)=>Update();
        view.Loaded+=(_,_)=>Update();
        view.Unloaded+=(_,_)=>active=false;
        Update();
    }

    // A minimized WPF window can leave its selected page loaded and visible.
    // Only use this for display polling, never for worker or authorization clocks.
    // Restoring the same visit is an ordinary tick, not a reset of the user's input.
    internal static void Poll(FrameworkElement view,DispatcherTimer timer,Action<bool> refresh){
        Window? owner=null;
        bool initial=true;
        void Detach(){
            timer.Stop();
            initial=true;
            if(owner==null)return;
            owner.StateChanged-=StateChanged;
            owner.Closed-=Closed;
            owner=null;
        }
        void Closed(object? sender,EventArgs args)=>Detach();
        void StateChanged(object? sender,EventArgs args)=>Update();
        void Update(){
            if(!view.IsLoaded||!view.IsVisible||Window.GetWindow(view) is not {} host){
                Detach();return;
            }
            if(owner!=host){
                Detach();
                owner=host;
                owner.StateChanged+=StateChanged;
                owner.Closed+=Closed;
            }
            if(host.WindowState==WindowState.Minimized){timer.Stop();return;}
            if(timer.IsEnabled)return;
            timer.Start();
            var entering=initial;
            initial=false;
            refresh(entering);
        }
        timer.Tick+=(_,_)=>refresh(false);
        view.Loaded+=(_,_)=>Update();
        view.IsVisibleChanged+=(_,_)=>Update();
        view.Unloaded+=(_,_)=>Detach();
        Update();
    }
}
