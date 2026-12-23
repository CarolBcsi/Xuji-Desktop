using System.Windows;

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
}
