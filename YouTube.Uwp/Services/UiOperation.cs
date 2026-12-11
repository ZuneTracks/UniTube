using System;
using System.Net.Http;
using System.Threading.Tasks;
using Windows.UI.Xaml.Controls;

namespace YouTube.Uwp.Services
{
    internal static class UiOperation
    {
        public static async Task RunAsync(TextBlock status, Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (Exception exception)
            {
                DiagnosticLog.WriteException("V2.Operation", exception);
                status.Text = exception is TaskCanceledException ? Localizer.Get("Common.ApiTimedOut")
                    : exception is HttpRequestException ? Localizer.Get("Common.ApiNetworkFailure")
                    : exception is OAuthException || exception is YouTubeApiException
                        || exception is YouTubeApiResponseException || exception is ArgumentException
                        || exception is InvalidOperationException ? exception.Message
                    : Localizer.Format("V2.OperationFailed", exception.HResult.ToString("X8"));
            }
        }
    }
}
