using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using YouTube.Uwp.Models;
using YouTube.Uwp.Services;

namespace YouTube.Uwp.Views
{
    public sealed partial class LibraryPage : Page
    {
        // Titles are cached for the app session so local edits never need the network.
        private static readonly Dictionary<string, VideoSummary> MetadataCache = new Dictionary<string, VideoSummary>();
        private readonly YouTubeDataApiClient client = new YouTubeDataApiClient(App.Configuration.GetApiKey);
        private bool busy;

        public LibraryPage() { InitializeComponent(); }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            await RunAsync(async () =>
            {
                await VideoLibrary.Current.LoadAsync();
                Render();
                await FetchMissingMetadataAsync();
            });
        }

        private void Render()
        {
            IReadOnlyList<string> saved = VideoLibrary.Current.SavedIds;
            IReadOnlyList<string> queue = VideoLibrary.Current.QueueIds;
            SavedList.ItemsSource = saved.Select(Resolve).ToList();
            QueueList.ItemsSource = queue.Select(Resolve).ToList();
            PlayQueueButton.IsEnabled = queue.Count > 0;
            StatusText.Text = Localizer.Format("V2.LocalLibraryStatus", saved.Count, queue.Count);
        }

        private async Task FetchMissingMetadataAsync()
        {
            List<string> missing = VideoLibrary.Current.SavedIds.Concat(VideoLibrary.Current.QueueIds)
                .Distinct().Where(id => !MetadataCache.ContainsKey(id)).ToList();
            if (missing.Count == 0) { return; }

            IReadOnlyList<VideoSummary> videos = await client.GetVideosAsync(missing);
            foreach (VideoSummary video in videos) { MetadataCache[video.Id] = video; }
            Render();
        }

        private static VideoSummary Resolve(string id)
        {
            VideoSummary video;
            return MetadataCache.TryGetValue(id, out video)
                ? video
                : new VideoSummary { Id = id, Title = Localizer.Format("V2.VideoPlaceholder", id) };
        }

        private async Task RunAsync(Func<Task> action)
        {
            if (busy) { return; }
            busy = true;
            try { await UiOperation.RunAsync(StatusText, action); }
            finally { busy = false; }
        }

        private Task ChangeAsync(Func<Task> change)
        {
            return RunAsync(async () =>
            {
                await change();
                Render();
            });
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (Frame.CanGoBack) { Frame.GoBack(); }
        }

        private void OpenVideo_Click(object sender, RoutedEventArgs e)
        {
            if (!busy) { Frame.Navigate(typeof(VideoDetailsPage), (string)((Button)sender).Tag); }
        }

        private async void RemoveSaved_Click(object sender, RoutedEventArgs e)
        {
            string id = (string)((Button)sender).Tag;
            await ChangeAsync(() => VideoLibrary.Current.RemoveSavedAsync(id));
        }

        private async void RemoveQueue_Click(object sender, RoutedEventArgs e)
        {
            string id = (string)((Button)sender).Tag;
            await ChangeAsync(() => VideoLibrary.Current.RemoveFromQueueAsync(id));
        }

        private async void MoveEarlier_Click(object sender, RoutedEventArgs e)
        {
            string id = (string)((Button)sender).Tag;
            await ChangeAsync(() => VideoLibrary.Current.MoveEarlierAsync(id));
        }

        private void PlayQueue_Click(object sender, RoutedEventArgs e)
        {
            if (!busy && VideoLibrary.Current.IsLoaded && VideoLibrary.Current.QueueIds.Count > 0)
            {
                Frame.Navigate(typeof(VideoPlayerPage), "queue:" + VideoLibrary.Current.QueueIds[0]);
            }
        }

        private async void ClearLibrary_Click(object sender, RoutedEventArgs e)
        {
            await RunAsync(async () =>
            {
                ContentDialog dialog = new ContentDialog
                {
                    Content = Localizer.Get("V2.ClearLibraryConfirm"),
                    PrimaryButtonText = Localizer.Get("V2.Remove"),
                    SecondaryButtonText = Localizer.Get("V2.Cancel")
                };
                if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                {
                    await VideoLibrary.Current.ClearAsync();
                    Render();
                }
            });
        }
    }
}
