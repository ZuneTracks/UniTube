using System;
using System.Globalization;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using Windows.Web.Http;
using YouTube.Uwp.Services;

namespace YouTube.Uwp.Views
{
    // Plays through YouTube's official embedded player and falls back to the mobile site when embedding is refused.
    public sealed partial class VideoPlayerPage : Page
    {
        private const string QueuePrefix = "queue:";
        private const double MinimumResumeSeconds = 5;
        private const double EndThresholdSeconds = 10;

        // Reads the page's own <video> element; returns "error", "none" or "time,duration,ended,paused".
        private const string PollScript =
            "(function(){var e=document.querySelector('.ytp-error');" +
            "if(e&&window.getComputedStyle(e).display!=='none'&&e.offsetHeight>0){return 'error';}" +
            "var v=document.querySelector('video');if(!v){return 'none';}" +
            "return [v.currentTime,v.duration,v.ended?1:0,v.paused?1:0].join(',');})()";

        private readonly DispatcherTimer pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        private string videoId;
        private bool queueMode;
        private bool usingFallback;
        private bool advancing;
        private bool libraryAvailable;
        private double lastSavedSeconds = -1;

        public VideoPlayerPage()
        {
            InitializeComponent();
            pollTimer.Tick += PollTimer_Tick;
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            string parameter = e.Parameter as string ?? string.Empty;
            queueMode = parameter.StartsWith(QueuePrefix, StringComparison.Ordinal);
            videoId = queueMode ? parameter.Substring(QueuePrefix.Length) : parameter;
            if (string.IsNullOrWhiteSpace(videoId))
            {
                StatusText.Text = Localizer.Get("Player.VideoIdRequired");
                return;
            }

            NextButton.Visibility = queueMode ? Visibility.Visible : Visibility.Collapsed;
            Application.Current.Suspending += App_Suspending;
            try
            {
                await VideoLibrary.Current.LoadAsync();
                libraryAvailable = true;
            }
            catch (Exception exception)
            {
                // Playback still works without the local library; resume and queue progress are skipped.
                DiagnosticLog.WriteException("V2.Player", exception);
            }
            PlayCurrent();
        }

        protected override async void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            Application.Current.Suspending -= App_Suspending;
            pollTimer.Stop();
            await PollAsync(false);
            // Unload the page so audio stops when leaving the player.
            PlayerWebView.NavigateToString(string.Empty);
        }

        private void PlayCurrent()
        {
            pollTimer.Stop();
            lastSavedSeconds = -1;
            usingFallback = false;
            int resume = libraryAvailable ? (int)VideoLibrary.Current.GetResumeSeconds(videoId) : 0;
            StatusText.Text = resume > 0
                ? Localizer.Format("V2.Resuming", FormatTime(resume))
                : Localizer.Get("Player.Loading");

            Uri embed = new Uri("https://www.youtube.com/embed/" + Uri.EscapeDataString(videoId)
                + "?autoplay=1&playsinline=1&rel=0" + (resume > 0 ? "&start=" + resume.ToString(CultureInfo.InvariantCulture) : string.Empty));
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, embed);
            // YouTube requires embedded-player clients to identify themselves; for apps this is https://<app id>.
            request.Headers.Referer = new Uri("https://" + Package.Current.Id.Name.ToLowerInvariant());
            PlayerWebView.NavigateWithHttpRequestMessage(request);
        }

        private void PlayFallback()
        {
            if (usingFallback) { return; }
            usingFallback = true;
            int resume = libraryAvailable ? (int)VideoLibrary.Current.GetResumeSeconds(videoId) : 0;
            StatusText.Text = Localizer.Get("V2.PlayerFallback");
            PlayerWebView.Navigate(new Uri("https://m.youtube.com/watch?v=" + Uri.EscapeDataString(videoId)
                + (resume > 0 ? "&t=" + resume.ToString(CultureInfo.InvariantCulture) + "s" : string.Empty)));
        }

        private async void PollTimer_Tick(object sender, object e)
        {
            await PollAsync(true);
        }

        private async Task PollAsync(bool allowActions)
        {
            if (string.IsNullOrWhiteSpace(videoId)) { return; }
            string result;
            try
            {
                result = await PlayerWebView.InvokeScriptAsync("eval", new[] { PollScript });
            }
            catch (Exception)
            {
                // The page may still be loading or may block scripts; try again on the next tick.
                return;
            }

            if (result == "error")
            {
                if (allowActions && !usingFallback) { PlayFallback(); }
                return;
            }

            string[] parts = (result ?? string.Empty).Split(',');
            double seconds, duration;
            if (parts.Length != 4
                || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out seconds)
                || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out duration)
                || double.IsNaN(seconds) || double.IsNaN(duration) || double.IsInfinity(duration) || duration <= 0)
            {
                return;
            }

            bool ended = parts[2] == "1" || seconds >= duration - EndThresholdSeconds;
            await SavePositionAsync(seconds, ended);
            if (allowActions && parts[2] == "1" && queueMode) { await AdvanceQueueAsync(); }
        }

        private async Task SavePositionAsync(double seconds, bool ended)
        {
            if (!libraryAvailable) { return; }
            if (!ended && (seconds < MinimumResumeSeconds || Math.Abs(seconds - lastSavedSeconds) < MinimumResumeSeconds)) { return; }
            if (ended && lastSavedSeconds == double.MaxValue) { return; }
            try
            {
                await VideoLibrary.Current.SavePositionAsync(videoId, seconds, ended);
                lastSavedSeconds = ended ? double.MaxValue : seconds;
            }
            catch (Exception exception)
            {
                DiagnosticLog.WriteException("V2.Player", exception);
            }
        }

        private async Task AdvanceQueueAsync()
        {
            if (advancing || !libraryAvailable) { return; }
            advancing = true;
            try
            {
                await UiOperation.RunAsync(StatusText, async () =>
                {
                    await VideoLibrary.Current.RemoveFromQueueAsync(videoId);
                    if (VideoLibrary.Current.QueueIds.Count == 0)
                    {
                        pollTimer.Stop();
                        StatusText.Text = Localizer.Get("V2.QueueFinished");
                        return;
                    }
                    videoId = VideoLibrary.Current.QueueIds[0];
                    PlayCurrent();
                });
            }
            finally { advancing = false; }
        }

        private async void App_Suspending(object sender, SuspendingEventArgs e)
        {
            SuspendingDeferral deferral = e.SuspendingOperation.GetDeferral();
            try { await PollAsync(false); }
            finally { deferral.Complete(); }
        }

        private void PlayerWebView_NavigationCompleted(WebView sender, WebViewNavigationCompletedEventArgs args)
        {
            if (!args.IsSuccess)
            {
                if (!usingFallback) { PlayFallback(); }
                else { StatusText.Text = Localizer.Get("Player.LoadFailed"); }
                return;
            }
            if (StatusText.Text == Localizer.Get("Player.Loading")) { StatusText.Text = string.Empty; }
            pollTimer.Start();
        }

        private void PlayerWebView_NavigationFailed(object sender, WebViewNavigationFailedEventArgs e)
        {
            if (!usingFallback) { PlayFallback(); }
            else { StatusText.Text = Localizer.Get("Player.LoadFailed"); }
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (Frame.CanGoBack)
            {
                Frame.GoBack();
            }
        }

        private async void NextButton_Click(object sender, RoutedEventArgs e)
        {
            await PollAsync(false);
            await AdvanceQueueAsync();
        }

        private void MobileSiteButton_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(videoId))
            {
                pollTimer.Stop();
                PlayFallback();
            }
        }

        private async void OpenInBrowserButton_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(videoId))
            {
                await Launcher.LaunchUriAsync(new Uri("https://www.youtube.com/watch?v=" + Uri.EscapeDataString(videoId)));
            }
        }

        private static string FormatTime(int seconds)
        {
            return TimeSpan.FromSeconds(seconds).ToString(seconds >= 3600 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture);
        }
    }
}
