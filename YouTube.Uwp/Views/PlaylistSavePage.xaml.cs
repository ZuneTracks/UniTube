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
    public sealed partial class PlaylistSavePage : Page
    {
        private readonly YouTubeDataApiClient client;
        private readonly ObservableCollection<PlaylistSummary> playlists = new ObservableCollection<PlaylistSummary>();
        private readonly HashSet<string> savedTo = new HashSet<string>();
        private string videoId;
        private string nextPage;
        private bool busy;

        public PlaylistSavePage()
        {
            InitializeComponent();
            var oauth = new OAuthDeviceAuthorizationService(App.Configuration);
            client = new YouTubeDataApiClient(App.Configuration.GetApiKey, oauth.GetValidAccessTokenAsync);
            PlaylistsList.ItemsSource = playlists;
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            videoId = e.Parameter as string;
            if (string.IsNullOrWhiteSpace(videoId))
            {
                StatusText.Text = Localizer.Get("VideoDetails.VideoIdRequired");
                CreateButton.IsEnabled = false;
                return;
            }
            await RunAsync(() => LoadAsync(null));
        }

        private async Task LoadAsync(string token)
        {
            DataPage<PlaylistSummary> page = await client.GetPlaylistsAsync(token, 25);
            if (token == null) { playlists.Clear(); }
            foreach (PlaylistSummary playlist in page.Items)
            {
                if (!playlists.Any(existing => existing.Id == playlist.Id)) { playlists.Add(playlist); }
            }
            nextPage = page.NextPageToken;
        }

        private async Task RunAsync(Func<Task> action)
        {
            if (busy) { return; }
            busy = true;
            MoreButton.IsEnabled = false;
            CreateButton.IsEnabled = false;
            try { await UiOperation.RunAsync(StatusText, action); }
            finally
            {
                busy = false;
                MoreButton.IsEnabled = !string.IsNullOrEmpty(nextPage);
                CreateButton.IsEnabled = true;
            }
        }

        private async void CreatePlaylist_Click(object sender, RoutedEventArgs e)
        {
            await RunAsync(async () =>
            {
                string title = NewTitleBox.Text.Trim();
                string id = await client.CreatePlaylistAsync(title);
                playlists.Insert(0, new PlaylistSummary { Id = id, Title = title });
                NewTitleBox.Text = string.Empty;
                StatusText.Text = Localizer.Get("V2.PlaylistCreated");
                await client.AddToPlaylistAsync(id, videoId);
                savedTo.Add(id);
                StatusText.Text = Localizer.Format("V2.PlaylistSaved", title);
            });
        }

        private async void Save_Click(object sender, RoutedEventArgs e)
        {
            PlaylistSummary playlist = (PlaylistSummary)((FrameworkElement)sender).DataContext;
            if (savedTo.Contains(playlist.Id))
            {
                StatusText.Text = Localizer.Format("V2.PlaylistAlreadySaved", playlist.Title);
                return;
            }
            await RunAsync(async () =>
            {
                await client.AddToPlaylistAsync(playlist.Id, videoId);
                savedTo.Add(playlist.Id);
                StatusText.Text = Localizer.Format("V2.PlaylistSaved", playlist.Title);
            });
        }

        private async void More_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(nextPage)) { await RunAsync(() => LoadAsync(nextPage)); }
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (Frame.CanGoBack) { Frame.GoBack(); }
        }
    }
}
