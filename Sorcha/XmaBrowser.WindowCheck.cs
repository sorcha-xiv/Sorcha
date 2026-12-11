using Microsoft.Web.WebView2.Core;

namespace Sorcha;

// Live test only (SorchaWindow.XmaTest): shows the browser's window the way a sign-in does, on XMA's home page, and
// reports whether the page inside it is drawn. A window whose engine does not follow it stays the bare form's grey
// (240,240,240) while its page runs hidden (BrowserWindow.OnVisibleChanged). The page's own visibility is the
// measure: a screen capture of the window reads the grey as drawn.
internal sealed partial class XmaBrowser
{
    // Loaded: the page finished loading. Visibility: the page's own document.visibilityState ("visible" when the engine
    // draws it and runs its timers at full speed).
    internal readonly record struct WindowDrawing(bool Loaded, string Visibility);

    public Task<WindowDrawing> CheckWindowDrawsAsync(CancellationToken cancellation)
        => RunAsync(window => window.CheckDrawingAsync(cancellation), cancellation);

    private sealed partial class BrowserWindow
    {
        private static readonly TimeSpan DrawingLoadLimit = TimeSpan.FromSeconds(30);
        // Time for the shown page to paint after it loaded.
        private static readonly TimeSpan DrawingSettle = TimeSpan.FromSeconds(2);

        public async Task<WindowDrawing> CheckDrawingAsync(CancellationToken cancellation)
        {
            var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnLoaded(object? sender, CoreWebView2NavigationCompletedEventArgs args) => loaded.TrySetResult(args.IsSuccess);
            Core.NavigationCompleted += OnLoaded;
            try
            {
                // SignInAsync's way: navigate, then show once the page starts loading.
                Text = SignInTitle;
                ClientSize = Scaled(SignInSize);
                Core.Navigate($"https://{Host}/");
                ShowOnNextPage();
                await Task.WhenAny(loaded.Task, Task.Delay(DrawingLoadLimit, cancellation)).ConfigureAwait(true);
                await Task.Delay(DrawingSettle, cancellation).ConfigureAwait(true);
                // A browser state, not the page's content: the one script Sorcha runs on an XMA page, and only in this test.
                var visibility = (await Core.ExecuteScriptAsync("document.visibilityState").ConfigureAwait(true)).Trim('"');
                return new WindowDrawing(loaded.Task.IsCompleted && loaded.Task.Result, visibility);
            }
            finally
            {
                Core.NavigationCompleted -= OnLoaded;
                showOnNextPage = false;
                Hide();
                Text = CheckTitle;
                ClientSize = Scaled(CheckSize);
                Quietly(() => Core.Stop());
            }
        }
    }
}
