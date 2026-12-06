using FL.LigArchivar.Api.Models;

namespace FL.LigArchivar.Api.Services;

public sealed class VideoOverviewJobs(YearOverviewService overview, ILogger<VideoOverviewJobs> logger) : BackgroundService
{
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ResultLifetime = TimeSpan.FromMinutes(5);
    private readonly object _gate = new();
    private readonly Dictionary<Guid, Job> _jobs = new();
    private readonly Dictionary<(Guid Id, string Account), DateTimeOffset> _earlyCancellations = new();
    private bool _stopping;

    public bool TryStart(Guid id, string account, string year)
    {
        lock (_gate)
        {
            if (_stopping || _jobs.ContainsKey(id) || _earlyCancellations.ContainsKey((id, account)))
                return false;

            var job = new Job(account);
            _jobs.Add(id, job);
            job.Work = Task.Run(() => RunAsync(job, year));
            return true;
        }
    }

    public VideoOverviewStatusDto? Get(Guid id, string account)
    {
        lock (_gate)
        {
            var now = DateTimeOffset.UtcNow;
            if (!_jobs.TryGetValue(id, out var job) || job.Account != account || job.ExpiresAt <= now)
                return null;
            if (job.IsActive)
                job.ExpiresAt = now + IdleTimeout;
            return job.Status;
        }
    }

    public bool Cancel(Guid id, string account)
    {
        lock (_gate)
        {
            if (_jobs.TryGetValue(id, out var job))
            {
                if (job.Account != account)
                    return false;

                if (job.IsActive)
                    CancelActive(job, DateTimeOffset.UtcNow + ResultLifetime);
            }
            else if (!_stopping)
            {
                // Navigation can send the cancellation before the start request arrives.
                _earlyCancellations[(id, account)] = DateTimeOffset.UtcNow + IdleTimeout;
            }
            return true;
        }
    }

    private async Task RunAsync(Job job, string year)
    {
        try
        {
            var result = await overview.GetVideosAsync(year,
                total => UpdateActive(job, status => status with { State = "probing", TotalFiles = total }),
                () => UpdateActive(job, status => status with { CheckedFiles = status.CheckedFiles + 1 }),
                job.Cancellation.Token);

            lock (_gate)
            {
                if (!CanPublish(job))
                    return;
                SetFinalStatus(job, result is null
                    ? job.Status with { State = "failed", Message = "Das Archivjahr wurde nicht gefunden." }
                    : job.Status with { State = "completed", Overview = result });
            }
        }
        catch (OperationCanceledException) when (job.Cancellation.IsCancellationRequested)
        {
            // Cancel and expiry publish the terminal state before cancelling the worker.
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not create the video overview for archive year {Year}.", year);
            lock (_gate)
            {
                if (CanPublish(job))
                    SetFinalStatus(job, job.Status with
                    {
                        State = "failed",
                        Message = "Die Videoübersicht konnte nicht erstellt werden.",
                        Detail = ex.Message,
                    });
            }
        }
    }

    private void UpdateActive(Job job, Func<VideoOverviewStatusDto, VideoOverviewStatusDto> update)
    {
        lock (_gate)
        {
            if (job.IsActive)
                job.Status = update(job.Status);
        }
    }

    private static void SetFinalStatus(Job job, VideoOverviewStatusDto status)
    {
        job.Status = status;
        job.ExpiresAt = DateTimeOffset.UtcNow + ResultLifetime;
    }

    private static bool CanPublish(Job job) => job.IsActive && job.ExpiresAt > DateTimeOffset.UtcNow;

    private static void CancelActive(Job job, DateTimeOffset expiresAt)
    {
        job.Status = job.Status with { State = "cancelled" };
        job.ExpiresAt = expiresAt;
        job.Cancellation.Cancel();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                RemoveExpired();
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Drain the cancelled workers before their process limiter is disposed.
        }
        finally
        {
            Job[] jobs;
            lock (_gate)
            {
                _stopping = true;
                jobs = _jobs.Values.ToArray();
                foreach (var job in jobs)
                {
                    if (job.IsActive)
                        CancelActive(job, DateTimeOffset.UtcNow);
                }
                _jobs.Clear();
                _earlyCancellations.Clear();
            }
            await Task.WhenAll(jobs.Select(job => job.Work));
            foreach (var job in jobs)
                job.Cancellation.Dispose();
        }
    }

    private void RemoveExpired()
    {
        lock (_gate)
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var (id, job) in _jobs)
            {
                if (job.ExpiresAt > now)
                    continue;
                if (job.IsActive)
                    CancelActive(job, job.ExpiresAt);
                if (job.Work.IsCompleted)
                {
                    _jobs.Remove(id);
                    job.Cancellation.Dispose();
                }
            }
            foreach (var (key, expiresAt) in _earlyCancellations)
            {
                if (expiresAt <= now)
                    _earlyCancellations.Remove(key);
            }
        }
    }

    private sealed class Job(string account)
    {
        public string Account { get; } = account;
        public VideoOverviewStatusDto Status { get; set; } = new("scanning");
        public DateTimeOffset ExpiresAt { get; set; } = DateTimeOffset.UtcNow + IdleTimeout;
        public CancellationTokenSource Cancellation { get; } = new();
        public Task Work { get; set; } = Task.CompletedTask;
        public bool IsActive => Status.State is "scanning" or "probing";
    }
}
