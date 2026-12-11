using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Storage;
using Windows.Storage.Streams;

namespace YouTube.Uwp.Services
{
    // Device-local saved videos, playback queue and resume positions. Only video IDs and positions are stored.
    public sealed class VideoLibrary
    {
        private const string FileName = "video-library.json";
        private const int ResumeRetentionDays = 30;
        private readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);
        private JsonObject state;

        public static VideoLibrary Current { get; } = new VideoLibrary();

        public bool IsLoaded { get { return state != null; } }

        public async Task LoadAsync()
        {
            await gate.WaitAsync();
            try
            {
                await LoadCoreAsync();
            }
            finally { gate.Release(); }
        }

        public IReadOnlyList<string> SavedIds { get { return ReadIds(Loaded.GetNamedArray("saved")); } }

        public IReadOnlyList<string> QueueIds { get { return ReadIds(Loaded.GetNamedArray("queue")); } }

        public bool IsSaved(string id)
        {
            return Find(Loaded.GetNamedArray("saved"), id) >= 0;
        }

        public Task ToggleSavedAsync(string id)
        {
            return ChangeAsync(copy =>
            {
                JsonArray saved = copy.GetNamedArray("saved");
                int index = Find(saved, id);
                if (index >= 0) { saved.RemoveAt(index); }
                else { saved.Add(JsonValue.CreateStringValue(id)); }
            });
        }

        public Task RemoveSavedAsync(string id)
        {
            return ChangeAsync(copy =>
            {
                JsonArray saved = copy.GetNamedArray("saved");
                int index = Find(saved, id);
                if (index >= 0) { saved.RemoveAt(index); }
            });
        }

        public Task EnqueueAsync(string id)
        {
            return ChangeAsync(copy =>
            {
                JsonArray queue = copy.GetNamedArray("queue");
                if (Find(queue, id) < 0) { queue.Add(JsonValue.CreateStringValue(id)); }
            });
        }

        public Task RemoveFromQueueAsync(string id)
        {
            return ChangeAsync(copy =>
            {
                JsonArray queue = copy.GetNamedArray("queue");
                int index = Find(queue, id);
                if (index >= 0) { queue.RemoveAt(index); }
            });
        }

        public Task MoveEarlierAsync(string id)
        {
            return ChangeAsync(copy =>
            {
                JsonArray queue = copy.GetNamedArray("queue");
                int index = Find(queue, id);
                if (index > 0)
                {
                    queue.RemoveAt(index);
                    queue.Insert(index - 1, JsonValue.CreateStringValue(id));
                }
            });
        }

        public double GetResumeSeconds(string id)
        {
            JsonObject resumes = Loaded.GetNamedObject("resume");
            if (string.IsNullOrWhiteSpace(id) || !resumes.ContainsKey(id)) { return 0; }
            JsonObject entry = resumes.GetNamedObject(id);
            return IsExpired(entry) ? 0 : entry.GetNamedNumber("seconds");
        }

        public Task SavePositionAsync(string id, double seconds, bool ended)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new ArgumentException("A video ID is required.", "id");
            }
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0)
            {
                throw new ArgumentOutOfRangeException("seconds");
            }
            return ChangeAsync(copy =>
            {
                JsonObject resumes = copy.GetNamedObject("resume");
                List<string> expired = new List<string>();
                foreach (KeyValuePair<string, IJsonValue> entry in resumes)
                {
                    if (IsExpired(entry.Value.GetObject())) { expired.Add(entry.Key); }
                }
                foreach (string key in expired) { resumes.Remove(key); }
                if (ended) { resumes.Remove(id); }
                else
                {
                    resumes[id] = new JsonObject
                    {
                        { "seconds", JsonValue.CreateNumberValue(Math.Floor(seconds)) },
                        { "updated", JsonValue.CreateNumberValue(DateTimeOffset.UtcNow.ToUnixTimeSeconds()) }
                    };
                }
            });
        }

        // Clearing deliberately skips loading so a damaged file can always be replaced.
        public async Task ClearAsync()
        {
            await gate.WaitAsync();
            try
            {
                JsonObject empty = CreateEmpty();
                await WriteAsync(empty);
                state = empty;
            }
            finally { gate.Release(); }
        }

        private JsonObject Loaded
        {
            get
            {
                if (state == null)
                {
                    throw new InvalidOperationException(Localizer.Get("V2.LibraryNotLoaded"));
                }
                return state;
            }
        }

        private async Task LoadCoreAsync()
        {
            if (state != null) { return; }
            IStorageItem item = await ApplicationData.Current.LocalFolder.TryGetItemAsync(FileName);
            if (item == null)
            {
                state = CreateEmpty();
                return;
            }

            string text = await FileIO.ReadTextAsync((StorageFile)item);
            JsonObject parsed;
            if (!JsonObject.TryParse(text, out parsed) || !IsValid(parsed))
            {
                throw new InvalidOperationException(Localizer.Get("V2.LibraryDamaged"));
            }
            state = parsed;
        }

        private async Task ChangeAsync(Action<JsonObject> change)
        {
            await gate.WaitAsync();
            try
            {
                await LoadCoreAsync();
                JsonObject copy = JsonObject.Parse(state.Stringify());
                change(copy);
                await WriteAsync(copy);
                state = copy;
            }
            finally { gate.Release(); }
        }

        private static async Task WriteAsync(JsonObject value)
        {
            StorageFile file = await ApplicationData.Current.LocalFolder.CreateFileAsync(FileName, CreationCollisionOption.OpenIfExists);
            using (StorageStreamTransaction transaction = await file.OpenTransactedWriteAsync())
            {
                using (DataWriter writer = new DataWriter(transaction.Stream))
                {
                    writer.UnicodeEncoding = UnicodeEncoding.Utf8;
                    writer.WriteString(value.Stringify());
                    transaction.Stream.Size = writer.UnstoredBufferLength;
                    await writer.StoreAsync();
                    await transaction.CommitAsync();
                    writer.DetachStream();
                }
            }
        }

        private static JsonObject CreateEmpty()
        {
            return new JsonObject { { "saved", new JsonArray() }, { "queue", new JsonArray() }, { "resume", new JsonObject() } };
        }

        private static bool IsValid(JsonObject value)
        {
            IJsonValue saved, queue, resume;
            if (!value.TryGetValue("saved", out saved) || saved.ValueType != JsonValueType.Array
                || !value.TryGetValue("queue", out queue) || queue.ValueType != JsonValueType.Array
                || !value.TryGetValue("resume", out resume) || resume.ValueType != JsonValueType.Object)
            {
                return false;
            }
            if (!AllStrings(saved.GetArray()) || !AllStrings(queue.GetArray())) { return false; }
            foreach (KeyValuePair<string, IJsonValue> entry in resume.GetObject())
            {
                if (entry.Value.ValueType != JsonValueType.Object) { return false; }
                JsonObject position = entry.Value.GetObject();
                IJsonValue seconds, updated;
                if (!position.TryGetValue("seconds", out seconds) || seconds.ValueType != JsonValueType.Number
                    || !position.TryGetValue("updated", out updated) || updated.ValueType != JsonValueType.Number)
                {
                    return false;
                }
            }
            return true;
        }

        private static bool AllStrings(JsonArray array)
        {
            foreach (IJsonValue item in array)
            {
                if (item.ValueType != JsonValueType.String || string.IsNullOrWhiteSpace(item.GetString())) { return false; }
            }
            return true;
        }

        private static bool IsExpired(JsonObject entry)
        {
            return entry.GetNamedNumber("updated") < DateTimeOffset.UtcNow.AddDays(-ResumeRetentionDays).ToUnixTimeSeconds();
        }

        private static IReadOnlyList<string> ReadIds(JsonArray array)
        {
            List<string> ids = new List<string>();
            foreach (IJsonValue item in array) { ids.Add(item.GetString()); }
            return ids;
        }

        private static int Find(JsonArray array, string id)
        {
            if (string.IsNullOrWhiteSpace(id)) { throw new ArgumentException("A video ID is required.", "id"); }
            for (int i = 0; i < array.Count; i++)
            {
                if (array.GetStringAt((uint)i) == id) { return i; }
            }
            return -1;
        }
    }
}
