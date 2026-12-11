using System;
using System.Collections.Generic;
using System.Globalization;

namespace YouTube.Uwp.Models
{
    public sealed class VideoSearchOptions
    {
        public string ContentType { get; set; } = "video";
        public string Duration { get; set; } = "any";
        public string EventType { get; set; } = "any";
        public string Order { get; set; } = "relevance";
        public DateTimeOffset? PublishedAfter { get; set; }

        public void AddParameters(IDictionary<string, string> parameters)
        {
            Validate(ContentType, "video", "channel", "playlist");
            Validate(Duration, "any", "short", "medium", "long");
            Validate(EventType, "any", "live", "upcoming");
            Validate(Order, "relevance", "date", "viewCount", "rating");
            parameters.Add("type", ContentType);
            parameters.Add("order", Order);
            if (PublishedAfter.HasValue)
            {
                parameters.Add("publishedAfter", PublishedAfter.Value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
            }

            if (ContentType == "video")
            {
                parameters.Add("videoDuration", Duration);
                if (EventType != "any")
                {
                    parameters.Add("eventType", EventType);
                }
            }
        }

        private static void Validate(string value, params string[] allowed)
        {
            if (Array.IndexOf(allowed, value) < 0)
            {
                throw new ArgumentOutOfRangeException("value", value, "Unsupported YouTube search filter.");
            }
        }
    }
}
