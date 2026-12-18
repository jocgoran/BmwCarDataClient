using System;
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using BmwCarDataClient.Localization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BmwCarDataClient
{
    /// <summary>
    /// Counts the BMW CarData REST calls made today (limit: 50 per day) and persists
    /// the count, so it survives app restarts. The day is the UTC calendar day.
    /// Bindable from XAML through <see cref="Instance"/>.
    /// </summary>
    public sealed class ApiCallCounter : ObservableObject
    {
        public const int DailyLimit = 50;

        public static ApiCallCounter Instance { get; } = new ApiCallCounter();

        private readonly object _lock = new();
        private readonly string _filePath;
        private readonly Timer _dayRolloverTimer;
        private DateOnly _day;
        private int _count;

        private ApiCallCounter()
        {
            var dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Log");
            Directory.CreateDirectory(dir);
            _filePath = Path.Combine(dir, "api_calls.json");
            Load();

            // Language switch: refresh the translated texts.
            TranslationSource.Instance.PropertyChanged += (_, _) => NotifyAll();

            // Reset the display at UTC midnight even if no call is made.
            _dayRolloverTimer = new Timer(_ => RolloverIfNewDay(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
        }

        public int Count { get { lock (_lock) return _count; } }
        public int Limit => DailyLimit;
        public int Remaining => Math.Max(0, DailyLimit - Count);
        public string CountText => $"{Count} / {DailyLimit}";
        public string RemainingText => string.Format(TranslationSource.Instance["ApiQuota_Remaining"], Remaining);

        /// <summary>Green below 70%, amber up to 90%, red above.</summary>
        public string StatusColor => Count >= DailyLimit * 0.9 ? "#D13438"
                                   : Count >= DailyLimit * 0.7 ? "#F7A600"
                                   : "#107C10";

        public void Increment()
        {
            lock (_lock)
            {
                ResetIfNewDayLocked();
                _count++;
                SaveLocked();
            }
            NotifyAll();
        }

        /// <summary>BMW answered CU-429 / HTTP 429: the real quota is used up.</summary>
        public void MarkExhausted()
        {
            lock (_lock)
            {
                ResetIfNewDayLocked();
                if (_count >= DailyLimit) return;
                _count = DailyLimit;
                SaveLocked();
            }
            NotifyAll();
        }

        private void RolloverIfNewDay()
        {
            bool changed;
            lock (_lock) changed = ResetIfNewDayLocked();
            if (changed) NotifyAll();
        }

        private bool ResetIfNewDayLocked()
        {
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            if (_day == today) return false;
            _day = today;
            _count = 0;
            SaveLocked();
            return true;
        }

        private void Load()
        {
            lock (_lock)
            {
                _day = DateOnly.FromDateTime(DateTime.UtcNow);
                _count = 0;
                try
                {
                    if (!File.Exists(_filePath)) return;
                    var state = JsonSerializer.Deserialize<State>(File.ReadAllText(_filePath));
                    if (state != null && DateOnly.TryParse(state.Day, out var day) && day == _day)
                        _count = Math.Max(0, state.Count);
                }
                catch { /* corrupt file: start from 0 */ }
            }
        }

        private void SaveLocked()
        {
            try
            {
                var json = JsonSerializer.Serialize(new State { Day = _day.ToString("yyyy-MM-dd"), Count = _count });
                File.WriteAllText(_filePath, json);
            }
            catch { /* counter is best-effort, never break an API call */ }
        }

        private void NotifyAll() => OnPropertyChanged(new PropertyChangedEventArgs(string.Empty));

        private sealed class State
        {
            public string Day { get; set; } = string.Empty;
            public int Count { get; set; }
        }
    }

    /// <summary>
    /// HttpClient handler for the CarData REST client: counts every request sent
    /// and detects the BMW rate-limit answer (HTTP 429 or CU-429).
    /// </summary>
    public sealed class ApiCallCountingHandler : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            ApiCallCounter.Instance.Increment();
            var response = await base.SendAsync(request, cancellationToken);

            if (response.StatusCode == (HttpStatusCode)429)
            {
                ApiCallCounter.Instance.MarkExhausted();
            }
            else if (!response.IsSuccessStatusCode && response.Content != null)
            {
                // Buffer so the caller can still read the body afterwards.
                await response.Content.LoadIntoBufferAsync();
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                if (body.Contains("CU-429")) ApiCallCounter.Instance.MarkExhausted();
            }

            return response;
        }
    }
}
