using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using YouTube.Uwp.Models;
using YouTube.Uwp.Services;

namespace YouTube.Uwp.Views
{
    public sealed partial class ChannelDetailsPage : Page
    {
        private readonly YouTubeDataApiClient client;
        private readonly ObservableCollection<VideoSummary> videos = new ObservableCollection<VideoSummary>();
        private readonly ObservableCollection<PlaylistSummary> playlists = new ObservableCollection<PlaylistSummary>();
        private ChannelDetails channel;
        private string nextVideosPage;
        private string nextPlaylistsPage;
        private bool videosLoaded;
        private bool playlistsLoaded;
        private bool busy;

        public ChannelDetailsPage()
        {
            InitializeComponent();
            client = new YouTubeDataApiClient(App.Configuration.GetApiKey);
            VideosList.ItemsSource = videos;
            PlaylistsList.ItemsSource = playlists;
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            string channelId = e.Parameter as string;
            if (string.IsNullOrWhiteSpace(channelId))
            {
                StatusText.Text = Localizer.Get("ChannelDetails.ChannelIdRequired");
                return;
            }

            try
            {
                StatusText.Text = Localizer.Get("ChannelDetails.Loading");
                channel = await client.GetChannelAsync(channelId);
                if (channel == null)
                {
                    StatusText.Text = Localizer.Get("ChannelDetails.Unavailable");
                    return;
                }

                TitleText.Text = channel.Title;
                MetadataText.Text = Localizer.Format(
                    "ChannelDetails.Metadata",
                    channel.SubscriberCount,
                    channel.VideoCount,
                    channel.ViewCount);
                DescriptionText.Text = channel.Description;
                if (!string.IsNullOrWhiteSpace(channel.ThumbnailUrl))
                {
                    ThumbnailImage.Source = new BitmapImage(new Uri(channel.ThumbnailUrl));
                }

                StatusText.Text = string.Empty;
            }
            catch (InvalidOperationException exception)
            {
                StatusText.Text = exception.Message;
                return;
            }
            catch (YouTubeApiException exception)
            {
                StatusText.Text = exception.Message;
                return;
            }
            catch (HttpRequestException)
            {
                StatusText.Text = Localizer.Get("Common.ApiNetworkFailure");
                return;
            }

            // The user may have switched tabs while the channel was loading.
            await LoadSelectedTabAsync();
        }

        private async void ChannelPivot_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            await LoadSelectedTabAsync();
        }

        private async Task LoadSelectedTabAsync()
        {
            if (channel == null) { return; }
            if (ChannelPivot.SelectedIndex == 1 && !videosLoaded) { await RunAsync(() => LoadVideosAsync(null)); }
            else if (ChannelPivot.SelectedIndex == 2 && !playlistsLoaded) { await RunAsync(() => LoadPlaylistsAsync(null)); }
        }

        private async Task LoadVideosAsync(string token)
        {
            if (string.IsNullOrWhiteSpace(channel.UploadsPlaylistId))
            {
                videosLoaded = true;
                StatusText.Text = Localizer.Get("V2.CollectionEmpty");
                return;
            }

            StatusText.Text = Localizer.Get("V2.Loading");
            DataPage<VideoSummary> page = await client.GetPlaylistVideosAsync(channel.UploadsPlaylistId, token, 20, false);
            foreach (VideoSummary video in page.Items)
            {
                if (!videos.Any(existing => existing.Id == video.Id)) { videos.Add(video); }
            }
            videosLoaded = true;
            nextVideosPage = page.NextPageToken;
            StatusText.Text = videos.Count == 0 ? Localizer.Get("V2.CollectionEmpty") : string.Empty;
        }

        private async Task LoadPlaylistsAsync(string token)
        {
            StatusText.Text = Localizer.Get("V2.Loading");
            DataPage<PlaylistSummary> page = await client.GetPlaylistsAsync(channel.Id, token, 20);
            foreach (PlaylistSummary playlist in page.Items)
            {
                if (!playlists.Any(existing => existing.Id == playlist.Id)) { playlists.Add(playlist); }
            }
            playlistsLoaded = true;
            nextPlaylistsPage = page.NextPageToken;
            StatusText.Text = playlists.Count == 0 ? Localizer.Get("V2.CollectionEmpty") : string.Empty;
        }

        private async Task RunAsync(Func<Task> action)
        {
            if (busy) { return; }
            busy = true;
            MoreVideosButton.IsEnabled = false;
            MorePlaylistsButton.IsEnabled = false;
            try { await UiOperation.RunAsync(StatusText, action); }
            finally
            {
                busy = false;
                MoreVideosButton.IsEnabled = !string.IsNullOrEmpty(nextVideosPage);
                MorePlaylistsButton.IsEnabled = !string.IsNullOrEmpty(nextPlaylistsPage);
            }
            // A tab selected while another tab was loading is loaded now.
            if (channel != null
                && ((ChannelPivot.SelectedIndex == 1 && !videosLoaded) || (ChannelPivot.SelectedIndex == 2 && !playlistsLoaded))
                && StatusText.Text.Length == 0)
            {
                await LoadSelectedTabAsync();
            }
        }

        private async void MoreVideos_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(nextVideosPage)) { await RunAsync(() => LoadVideosAsync(nextVideosPage)); }
        }

        private async void MorePlaylists_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(nextPlaylistsPage)) { await RunAsync(() => LoadPlaylistsAsync(nextPlaylistsPage)); }
        }

        private void VideosList_ItemClick(object sender, ItemClickEventArgs e)
        {
            VideoSummary video = e.ClickedItem as VideoSummary;
            if (video != null) { Frame.Navigate(typeof(VideoDetailsPage), video.Id); }
        }

        private void PlaylistsList_ItemClick(object sender, ItemClickEventArgs e)
        {
            PlaylistSummary playlist = e.ClickedItem as PlaylistSummary;
            if (playlist != null) { Frame.Navigate(typeof(VideoCollectionPage), "playlist:" + playlist.Id); }
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (Frame.CanGoBack)
            {
                Frame.GoBack();
            }
        }
    }
}
