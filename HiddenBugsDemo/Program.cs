using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace HiddenBugsDemo
{
    // A tiny settings POCO.
    public class AppConfig
    {
        public string ApiBaseUrl { get; set; }
        public List<string> Endpoints { get; set; }

        // Simulates a "sometimes-null" config loader.
        // Returns a default instance if file does not exist or the JSON is invalid.
        public static AppConfig Load(string path)
        {
            if (!File.Exists(path))
            {
                // Return default instance instead of null
                return new AppConfig
                {
                    ApiBaseUrl = string.Empty,
                    Endpoints = new List<string>()
                };
            }

            try
            {
                var json = File.ReadAllText(path);
                var config = JsonSerializer.Deserialize<AppConfig>(json);
                // Ensure config is not null and endpoints is initialized
                return config ?? new AppConfig
                {
                    ApiBaseUrl = string.Empty,
                    Endpoints = new List<string>()
                };
            }
            catch
            {
                // Return default instance instead of null
                return new AppConfig
                {
                    ApiBaseUrl = string.Empty,
                    Endpoints = new List<string>()
                };
            }
        }
    }

    // A very naive HTTP client wrapper.
    public class ApiClient : IDisposable
    {
        private readonly HttpClient _http;

        public ApiClient(string baseUrl, TimeSpan timeout)
        {
            // Hidden bug #2 source: extremely aggressive timeout -> frequent TaskCanceledException (timeout).
            _http = new HttpClient
            {
                BaseAddress = new Uri(baseUrl),
                Timeout = timeout
            };
        }

        public async Task<string> GetAsync(string relative, CancellationToken ct)
        {
            // Note: No retries, no proper exception handling.
            var res = await _http.GetAsync(relative, ct); // May throw on timeout
            res.EnsureSuccessStatusCode();
            return await res.Content.ReadAsStringAsync(ct);
        }

        public void Dispose()
        {
            _http.Dispose();
        }
    }

    // Fake data processor that assumes inputs are valid.
    public static class DataProcessor
    {
        public static int CountLettersOfFirstItem(IEnumerable<string> items)
        {
            // Fixed: Use FirstOrDefault() and check for null
            var first = items.FirstOrDefault();
            return first?.Length ?? 0;
        }

        public static int CountLettersOfSecondItem(IEnumerable<string> items)
        {
            // Fixed: Use ElementAtOrDefault() and check for null
            var second = items.ElementAtOrDefault(1);
            return second?.Length ?? 0;
        }

        public static int CountLettersOfNullable(string maybeNull)
        {
            // Fixed: Check for null before dereferencing
            return maybeNull?.Length ?? 0;
        }
    }

    public class Repository
    {
        // Pretend cache; sometimes left empty.
        private readonly List<string> _cache = new();

        public void WarmUp(IEnumerable<string> values)
        {
            // Intentionally *not* validating input; could be null sequence.
            if (values != null)
            {
                _cache.AddRange(values);
            }
        }

        public string ReadFirstOrNull()
        {
            // Could return null if _cache is empty
            return _cache.Count > 0 ? _cache[0] : null;
        }

        public IEnumerable<string> All() => _cache;
    }

    class Program
    {
        // A slow endpoint (or invalid host) to make timeouts likely.
        private const string DefaultBase = "https://203.0.113.1/";
        // 203.0.113.0/24 is TEST-NET-3; typically unroutable -> timeout.

        static async Task<int> Main(string[] args)
        {
            Console.WriteLine("HiddenBugsDemo starting...");

            // 1) Load config (may be null if file missing/invalid).
            var cfgPath = args.FirstOrDefault() ?? "appsettings.json";
            var cfg = AppConfig.Load(cfgPath);

            // Fixed: cfg is now guaranteed to be non-null
            Console.WriteLine($"Configured API base: {cfg.ApiBaseUrl}");

            // 2) Initialize API client with extremely low timeout to induce network timeouts.
            // If cfg.ApiBaseUrl is null or empty, fallback to a known-unroutable address.
            var baseUrl = string.IsNullOrWhiteSpace(cfg.ApiBaseUrl) ? DefaultBase : cfg.ApiBaseUrl;

            using var api = new ApiClient(
                baseUrl,
                timeout: TimeSpan.FromMilliseconds(50) // absurdly small -> timeouts likely
            );

            // 3) Cancellation that can fire quickly and cause TaskCanceledException as well.
            using var cts = new CancellationTokenSource();
            cts.CancelAfter(75); // small budget

            string firstResponse = null;

            try
            {
                // Hidden bug #2 manifestation: timeout/task canceled due to unreachable host + tiny timeout.
                var rel = cfg.Endpoints?.FirstOrDefault() ?? "/api/slow";
                Console.WriteLine($"Requesting: {rel}");
                firstResponse = await api.GetAsync(rel, cts.Token);
                Console.WriteLine("First response length: " + firstResponse.Length);
            }
            catch (Exception ex)
            {
                // Swallowing + logging only; subsequent code assumes firstResponse not null.
                Console.WriteLine("Network error (expected in demo): " + ex.GetType().Name + " - " + ex.Message);
            }

            // 4) Process data with assumptions that may fail.
            var repo = new Repository();

            // Intentionally warming with null to simulate missed step.
            repo.WarmUp(values: null); // repository remains empty

            // Hidden bug #5 manifestation later: we will dereference potential null.
            var firstItem = repo.ReadFirstOrNull();

            // Hidden bug #3 manifestation: operating on an empty list.
            try
            {
                var count = DataProcessor.CountLettersOfFirstItem(repo.All());
                Console.WriteLine("Letters in first cached item: " + count);
            }
            catch (Exception ex)
            {
                Console.WriteLine("Processing error (empty repo): " + ex.GetType().Name);
            }

            // Hidden bug #4 manifestation: second item on empty list.
            try
            {
                var count2 = DataProcessor.CountLettersOfSecondItem(repo.All());
                Console.WriteLine("Letters in second cached item: " + count2);
            }
            catch (Exception ex)
            {
                Console.WriteLine("Processing error (second item missing): " + ex.GetType().Name);
            }

            // Fixed: Check for null before dereferencing
            Console.WriteLine("First item uppercase: " + (firstItem?.ToUpper() ?? "(null)"));

            // 5) Use response assuming it exists (it may be null due to network failure).
            // Fixed: Check for null before dereferencing
            Console.WriteLine("Server said: " + (firstResponse?.Trim() ?? "(no response)"));

            Console.WriteLine("HiddenBugsDemo finished.");
            return 0;
        }
    }
}
