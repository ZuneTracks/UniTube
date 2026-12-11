using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using YouTube.Uwp.Models;
using YouTube.Uwp.Services;

namespace YouTube.Uwp.Views
{
    // Shows either the signed-in subscriptions feed ("subscriptions") or a playlist ("playlist:<id>").
    public sealed partial class VideoCollectionPage : Page
    {
        private const string PlaylistPrefix = "playlist:";
        private readonly YouTubeDataApiClient client;
        private readonly ObservableCollection<VideoSummary> videos = new ObservableCollection<VideoSummary>();
        private string playlistId;
        private bool isFeed;
        private bool useAuthentication;
        private string nextPage;
        private bool busy;

        public VideoCollectionPage()
        {
            InitializeComponent();
            var oauth = new OAuthDeviceAuthorizationService(App.Configuration);
            client = new YouTubeDataApiClient(App.Configuration.GetApiKey, oauth.GetValidAccessTokenAsync);
            ItemsList.ItemsSource = videos;
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            string parameter = e.Parameter as string ?? string.Empty;
            if (parameter == "subscriptions")
            {
                isFeed = true;
                HeaderText.Text = Localizer.Get("V2.FeedHeader");
                ExplanationText.Text = Localizer.Get("V2.FeedExplanation");
                ExplanationText.Visibility = Visibility.Visible;
            }
            else if (parameter.StartsWith(PlaylistPrefix, StringComparison.Ordinal) && parameter.Length > PlaylistPrefix.Length)
            {
                playlistId = parameter.Substring(PlaylistPrefix.Length);
                HeaderText.Text = Localizer.Get("V2.PlaylistHeader");
            }
            else
            {
                StatusText.Text = Localizer.Get("DataApi.PlaylistIdRequired");
                return;
            }

            await RunAsync(() => LoadAsync(null));
        }

        private async Task LoadAsync(string token)
        {
            StatusText.Text = Localizer.Get("V2.Loading");
            DataPage<VideoSummary> page = isFeed
                ? await client.GetSubscriptionFeedAsync(token)
                : await GetPlaylistPageAsync(token);

            if (token == null) { videos.Clear(); }
            if (isFeed)
            {
                // Each batch covers different channels, so merge and re-sort the whole feed newest first.
                List<VideoSummary> merged = videos.Concat(page.Items)
                    .GroupBy(video => video.Id).Select(group => group.First())
                    .OrderByDescending(video => video.PublishedAt ?? DateTimeOffset.MinValue).ToList();
                videos.Clear();
                foreach (VideoSummary video in merged) { videos.Add(video); }
            }
            else
            {
                foreach (VideoSummary video in page.Items)
                {
                    if (!videos.Any(existing => existing.Id == video.Id)) { videos.Add(video); }
                }
            }

            nextPage = page.NextPageToken;
            StatusText.Text = videos.Count == 0 ? Localizer.Get("V2.CollectionEmpty") : Localizer.Format("V2.CollectionCount", videos.Count);
        }

        private async Task<DataPage<VideoSummary>> GetPlaylistPageAsync(string token)
        {
            if (useAuthentication) { return await client.GetPlaylistVideosAsync(playlistId, token, 25, true); }
            try
            {
                return await client.GetPlaylistVideosAsync(playlistId, token, 25, false);
            }
            catch (YouTubeApiException publicFailure)
            {
                // Private or unlisted playlists can only be read with the owner's sign-in.
                try
                {
                    DataPage<VideoSummary> page = await client.GetPlaylistVideosAsync(playlistId, token, 25, true);
                    useAuthentication = true;
                    return page;
                }
                catch (OAuthException)
                {
                    throw publicFailure;
                }
            }
        }

        private async Task RunAsync(Func<Task> action)
        {
            if (busy) { return; }
            busy = true;
            MoreButton.IsEnabled = false;
            try { await UiOperation.RunAsync(StatusText, action); }
            finally
            {
                busy = false;
                MoreButton.IsEnabled = !string.IsNullOrEmpty(nextPage);
            }
        }

        private async void More_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(nextPage)) { await RunAsync(() => LoadAsync(nextPage)); }
        }

        private void ItemsList_ItemClick(object sender, ItemClickEventArgs e)
        {
            VideoSummary video = e.ClickedItem as VideoSummary;
            if (video != null) { Frame.Navigate(typeof(VideoDetailsPage), video.Id); }
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (Frame.CanGoBack) { Frame.GoBack(); }
        }
    }
}
