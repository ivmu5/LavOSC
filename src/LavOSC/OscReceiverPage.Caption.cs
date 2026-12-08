using Laveyana.Maui.UI.Windows.Windowing;
using Microsoft.Maui.Controls;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using NativeWindow = Microsoft.UI.Xaml.Window;
using NativeElement = Microsoft.UI.Xaml.FrameworkElement;

namespace Laveyana.LavOSC;

internal sealed partial class OscReceiverPage
{
    private NativeWindow? captionWindow;
    private NativeElement? captionRoot;
    private bool captionRefreshQueued;

    // MAUI and WinUI can finish their own title-bar configuration after Created.
    // Reconcile the shared chrome once the native root has completed layout.
    private void AttachCaptionReconciliation(Window window)
    {
        if (window.Handler?.PlatformView is not NativeWindow native) return;
        captionWindow = native;
        captionRoot = native.Content as NativeElement;
        if (captionRoot is not null) captionRoot.Loaded += OnCaptionRootLoaded;
        native.Activated += OnCaptionActivated;
        native.AppWindow.Changed += OnCaptionWindowChanged;
        QueueCaptionReconciliation();
    }

    private void OnCaptionRootLoaded(object sender, Microsoft.UI.Xaml.RoutedEventArgs args) =>
        QueueCaptionReconciliation();

    private void OnCaptionActivated(object sender, Microsoft.UI.Xaml.WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != Microsoft.UI.Xaml.WindowActivationState.Deactivated)
            QueueCaptionReconciliation();
    }

    private void OnCaptionWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidPresenterChange) QueueCaptionReconciliation();
    }

    private void QueueCaptionReconciliation()
    {
        if (captionRefreshQueued || closed || captionWindow is not { } native) return;
        captionRefreshQueued = native.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            captionRefreshQueued = false;
            if (closed || !ReferenceEquals(captionWindow, native) ||
                chrome is not { IsFullscreen: false } ||
                native.AppWindow.Presenter is not OverlappedPresenter ||
                !AppWindowTitleBar.IsCustomizationSupported()) return;

            // Use the existing library mechanism, not a second title bar.
            if (!native.ExtendsContentIntoTitleBar ||
                native.AppWindow.TitleBar.PreferredHeightOption != TitleBarHeightOption.Collapsed)
                UiWindowsChrome.Prepare(native);
        });
    }

    private void DetachCaptionReconciliation()
    {
        if (captionRoot is not null) captionRoot.Loaded -= OnCaptionRootLoaded;
        if (captionWindow is { } native)
        {
            native.Activated -= OnCaptionActivated;
            native.AppWindow.Changed -= OnCaptionWindowChanged;
        }
        captionRoot = null;
        captionWindow = null;
        captionRefreshQueued = false;
    }
}
