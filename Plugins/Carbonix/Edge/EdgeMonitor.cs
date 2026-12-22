using System;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using log4net;
using Newtonsoft.Json;

namespace Carbonix.Edge
{
    public enum EdgeLink
    {
        /// <summary>No poll has finished yet.</summary>
        Unknown,
        Online,
        /// <summary>Missed <see cref="EdgeMonitor.MissedPollsUnreachable"/> polls in a row.</summary>
        Unreachable,
        /// <summary>Shutdown sent, still answering.</summary>
        ShuttingDown,
        /// <summary>Stopped answering after a shutdown from here.</summary>
        Off,
    }

    /// <summary>
    /// What CX Edge looked like at one poll. Immutable, so it can be handed to the UI thread.
    /// </summary>
    public class EdgeStatus
    {
        public EdgeLink Link { get; }

        /// <summary>The last OS snapshot received; null before the first one, or while the edge has none.</summary>
        public EdgeOsInfo Os { get; }

        public DateTime? LastReplyUtc { get; }
        public int MissedPolls { get; }
        public int ConsecutiveReplies { get; }

        /// <summary>Whether it has answered since Mission Planner started.</summary>
        public bool SeenOnline { get; }

        /// <summary>Rises with every change, so a late-delivered older status can be told apart.</summary>
        public long Sequence { get; }

        public EdgeStatus(EdgeLink link, EdgeOsInfo os, DateTime? lastReplyUtc, int missedPolls,
            int consecutiveReplies = 0, bool seenOnline = false, long sequence = 0)
        {
            Link = link;
            Os = os;
            LastReplyUtc = lastReplyUtc;
            MissedPolls = missedPolls;
            ConsecutiveReplies = consecutiveReplies;
            SeenOnline = seenOnline;
            Sequence = sequence;
        }

        /// <summary>Whether <see cref="Os"/> describes CX Edge as it is now.</summary>
        public bool IsLive => Link == EdgeLink.Online || Link == EdgeLink.ShuttingDown;
    }

    /// <summary>
    /// Polls the carbonix-edge API on CX Edge one request at a time, and shuts it down on request.
    /// </summary>
    /// <remarks>
    /// The RPi is easily starved by bursts of requests, so there is one sequential poll of
    /// <c>/v1/os</c>; its success doubles as the reachability check.
    /// </remarks>
    public class EdgeMonitor : IDisposable
    {
        static readonly ILog log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        public static readonly TimeSpan PollPeriod = TimeSpan.FromSeconds(5);
        public const int MissedPollsUnreachable = 2;

        // Long enough for the response to get back before the RPi goes down
        const int ShutdownDelaySeconds = 2;

        // Still answering this long after a shutdown was accepted means it did not happen
        static readonly TimeSpan ShutdownGrace = TimeSpan.FromSeconds(60);

        readonly string _baseUrl;
        readonly HttpClient _http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };

        // A shutdown that times out may still have been carried out, so it gets longer
        readonly HttpClient _shutdownHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

        readonly CancellationTokenSource _cts = new CancellationTokenSource();
        readonly object _lock = new object();

        EdgeLink _link = EdgeLink.Unknown;
        EdgeOsInfo _os;
        DateTime? _lastReplyUtc;
        DateTime _shutdownSentUtc;
        int _missed;
        int _replies;
        bool _seenOnline;
        long _sequence;

        /// <summary>Raised after every poll and state change, on a background thread.</summary>
        public event Action<EdgeStatus> StatusChanged;

        /// <summary>Raised when CX Edge accepted a shutdown but is still answering after the grace period.</summary>
        public event Action ShutdownNotCarriedOut;

        public EdgeMonitor(string baseUrl)
        {
            _baseUrl = baseUrl.TrimEnd('/');
        }

        public string BaseUrl => _baseUrl;

        public EdgeStatus Status
        {
            get { lock (_lock) return Snapshot(); }
        }

        // Callers hold _lock
        EdgeStatus Snapshot()
        {
            return new EdgeStatus(_link, _os, _lastReplyUtc, _missed, _replies, _seenOnline, _sequence);
        }

        public void Start()
        {
            Task.Run(() => PollLoop(_cts.Token));
        }

        async Task PollLoop(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await PollOnce(token).ConfigureAwait(false);
                    await Task.Delay(PollPeriod, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    // Keep polling: a dead loop would leave the light showing its last state
                    log.Error("CX Edge poll loop", ex);
                }
                catch (Exception)
                {
                    // Disposed while a request was in flight
                    return;
                }
            }
        }

        async Task PollOnce(CancellationToken token)
        {
            EdgeOsInfo os = null;
            bool ok;
            try
            {
                using (var response = await _http.GetAsync(_baseUrl + "/v1/os", token).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    // The edge answers null until its first snapshot after boot
                    os = JsonConvert.DeserializeObject<EdgeOsInfo>(json);
                    ok = true;
                }
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                log.Debug("CX Edge poll failed: " + ex.Message);
                ok = false;
            }

            EdgeStatus status;
            bool shutdownNotCarriedOut = false;
            lock (_lock)
            {
                if (ok)
                {
                    _missed = 0;
                    _replies++;
                    _lastReplyUtc = DateTime.UtcNow;
                    _seenOnline = true;
                    // Null after a reboot: the previous boot's readings no longer apply
                    _os = os;
                    if (_link == EdgeLink.ShuttingDown)
                    {
                        if (DateTime.UtcNow - _shutdownSentUtc > ShutdownGrace)
                        {
                            _link = EdgeLink.Online;
                            shutdownNotCarriedOut = true;
                        }
                    }
                    else
                    {
                        _link = EdgeLink.Online;
                    }
                }
                else
                {
                    _missed++;
                    _replies = 0;
                    if (_link == EdgeLink.ShuttingDown)
                    {
                        if (_missed >= MissedPollsUnreachable) _link = EdgeLink.Off;
                    }
                    else if (_link != EdgeLink.Off && _missed >= MissedPollsUnreachable)
                    {
                        _link = EdgeLink.Unreachable;
                    }
                }
                _sequence++;
                status = Snapshot();
            }

            if (shutdownNotCarriedOut)
            {
                log.Warn("CX Edge still answering after a shutdown");
                Raise(() => ShutdownNotCarriedOut?.Invoke());
            }
            Raise(() => StatusChanged?.Invoke(status));
        }

        static void Raise(Action raise)
        {
            try
            {
                raise();
            }
            catch (Exception ex)
            {
                log.Error("CX Edge status handler", ex);
            }
        }

        /// <summary>
        /// Asks CX Edge to power off.
        /// </summary>
        /// <returns>Null when it was accepted, otherwise what the operator should be told.</returns>
        public async Task<string> ShutdownAsync()
        {
            try
            {
                var url = $"{_baseUrl}/v1/system/shutdown?delay_s={ShutdownDelaySeconds}";
                using (var response = await _shutdownHttp.PostAsync(url, null).ConfigureAwait(false))
                {
                    if (response.StatusCode == HttpStatusCode.NotFound)
                        return "CX Edge has no shutdown at this address (404). Check edge_api_url, or update carbonix-edge.";
                    if (!response.IsSuccessStatusCode)
                        return $"CX Edge refused the shutdown ({(int)response.StatusCode} {response.ReasonPhrase}).";
                }
                log.Info("CX Edge shutdown accepted");
            }
            catch (TaskCanceledException)
            {
                // It may never have arrived, so carry on as if it did not: if CX Edge does go
                // down, that shows as not responding rather than hiding a real loss as "off"
                log.Warn("CX Edge shutdown request timed out");
                return "CX Edge did not reply to the shutdown in time. It may still be shutting down, " +
                    "in which case it will show as not responding.";
            }
            catch (Exception ex)
            {
                log.Warn("CX Edge shutdown request failed", ex);
                return "Could not reach CX Edge: " + ex.Message;
            }

            EdgeStatus status;
            lock (_lock)
            {
                _link = EdgeLink.ShuttingDown;
                _shutdownSentUtc = DateTime.UtcNow;
                _missed = 0;
                _sequence++;
                status = Snapshot();
            }
            Raise(() => StatusChanged?.Invoke(status));
            return null;
        }

        public void Dispose()
        {
            _cts.Cancel();
            _http.Dispose();
            _shutdownHttp.Dispose();
        }
    }
}
