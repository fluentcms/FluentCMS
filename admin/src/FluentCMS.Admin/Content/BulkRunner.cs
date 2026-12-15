using System.Net;
using FluentCMS.Admin.Actions;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Localization;
using Microsoft.Extensions.Localization;

namespace FluentCMS.Admin.Content;

// Sends the list's own bulk actions (spec 4.13). A bulk call answers only when it ends, so the ids go in chunks, one after
// another, each with a key of its own that a resend of it carries again, and each answer is reported as it comes. A chunk
// that fails as a whole, unanswered or with a 5xx, a 429 or a key still held, is sent again a few times, then the user
// chooses to try again, with the same key, or to stop; the user's cancel stops before the next chunk and cuts a wait short,
// never a request in flight. An entry that another write held past the lock timeout is sent once more after the other chunks,
// and is told as it ends then.
internal sealed class BulkRunner(ManagementClient client, TimeProvider time, IStringLocalizer<AdminResources> localizer)
{
    public const int ChunkSize = 50;

    // The most ids a selection of all that match is read for, the server's limit of one bulk request.
    public const int MaxEntries = 1000;

    public const int MaxAttempts = 3;

    // Doubled for each attempt after the second, unless the answer's Retry-After asks for longer; the pipeline has already
    // waited a 429's Retry-After once.
    public static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);

    // A wait longer than this is not waited out: the user is asked instead.
    public static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(30);

    private const string KeyInProgress = "FCMS3142";

    // An entry that is gone, or out of the caller's reach, when its item ran.
    private const string EntryGone = "FCMS2412";

    // An entry another write held for longer than the server's lock timeout.
    private const string EntryBusy = "FCMS2411";

    private const string SentenceEnds = ".!?\u2026\u3002\uFF01\uFF1F\u061F";

    public async Task RunAsync(string type, BulkOperation operation, IReadOnlyList<Guid> ids, string? site, string? locale, BulkProgress progress)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(progress);
        var sent = 0;
        var goesOn = true;
        List<BulkItemResult> busy = [];
        foreach (var chunk in ids.Chunk(ChunkSize))
        {
            if (progress.Stopping)
            {
                goesOn = false;
                break;
            }

            goesOn = await SendAsync(type, operation, chunk, new UserAction(ApiRequest.NewIdempotencyKey(), site, locale), progress, sent, busy);
            sent += chunk.Length;
            progress.ChunkDone();
            if (!goesOn)
            {
                break;
            }
        }

        foreach (var id in ids.Skip(sent))
        {
            progress.Report(new BulkItemResult { Id = id, Status = BulkStatuses.NotRun });
        }

        // One pass only: what is still busy then is told as failed. Each of them ran and failed, so a new key runs it anew.
        var retried = 0;
        if (busy.Count > 0 && goesOn && await PauseAsync(progress.Cancelled))
        {
            foreach (var chunk in busy.Select(result => result.Id).Chunk(ChunkSize))
            {
                if (progress.Stopping)
                {
                    break;
                }

                goesOn = await SendAsync(type, operation, chunk, new UserAction(ApiRequest.NewIdempotencyKey(), site, locale), progress, null, null);
                retried += chunk.Length;
                progress.ChunkDone();
                if (!goesOn)
                {
                    break;
                }
            }
        }

        foreach (var result in busy.Skip(retried))
        {
            progress.Report(result);
        }
    }

    // Whether the run goes on after the pause before the busy entries are sent again.
    private async Task<bool> PauseAsync(CancellationToken cancelled)
    {
        try
        {
            await Task.Delay(RetryDelay, time, cancelled);
            return !cancelled.IsCancellationRequested;
        }
        catch (OperationCanceledException) when (cancelled.IsCancellationRequested)
        {
            return false;
        }
    }

    // Whether the run goes on after the chunk. Sent is the number of ids before the chunk, or null for the busy entries sent
    // again; the items that fail as busy go to busy, when given, instead of being told.
    private async Task<bool> SendAsync(string type, BulkOperation operation, Guid[] chunk, UserAction action, BulkProgress progress, int? sent, List<BulkItemResult>? busy)
    {
        // An earlier round that went unanswered may have committed, whatever the later rounds of the same key answer.
        var unconfirmed = false;
        while (true)
        {
            var outcome = await AttemptsAsync(type, operation, chunk, action, progress.Cancelled);
            unconfirmed |= outcome.Unconfirmed;
            if (outcome.Answer is { } answer)
            {
                foreach (var item in answer.Items)
                {
                    var result = Result(operation, item, chunk);
                    if (busy is not null && result.Status == BulkStatuses.Failed && result.Problem?.Code == EntryBusy)
                    {
                        busy.Add(result);
                    }
                    else
                    {
                        progress.Report(result);
                    }
                }

                // The server stopped the run before its end, which then ends as a stopped one.
                if (answer.Cancelled)
                {
                    progress.Cancel();
                    return false;
                }

                return true;
            }

            var reason = Sentence(outcome.Problem?.Detail ?? outcome.Problem?.Title ?? localizer["Content.Bulk.Unreachable"]);
            var range = sent is { } before
                ? localizer["Content.Bulk.ChunkOfIds", before + 1, before + chunk.Length].Value
                : localizer["Content.Bulk.BusyIds", chunk.Length].Value;
            var question = new BulkQuestion(localizer["Content.Bulk.ChunkFailed.Title", range], localizer["Content.Bulk.ChunkFailed.Text", reason]);
            if (!outcome.Final && await progress.AskToContinueAsync(question))
            {
                continue;
            }

            // A chunk that went unanswered may have committed, so its entries are not called failed; one refused before it
            // ran, by a 429 or a refusal of the whole request, is failed or did not run.
            var status = unconfirmed ? BulkStatuses.NotConfirmed : outcome.Final ? BulkStatuses.Failed : BulkStatuses.NotRun;
            var failure = outcome.Problem ?? new ApiProblem { Title = reason };
            foreach (var id in chunk)
            {
                progress.Report(new BulkItemResult { Id = id, Status = status, Problem = status == BulkStatuses.NotRun ? null : failure });
            }

            progress.Fail(localizer["Content.Bulk.RunStopped", range, reason]);
            return false;
        }
    }

    private sealed record Outcome(BulkAnswer? Answer, ApiProblem? Problem, bool Final, bool Unconfirmed);

    // The answer, or the problem of the last attempt, whether sending the same chunk again could answer otherwise, and whether
    // the server may have run it: no answer, a 5xx or a key still held, as against a 429, refused before the endpoint ran.
    private async Task<Outcome> AttemptsAsync(string type, BulkOperation operation, Guid[] chunk, UserAction action, CancellationToken cancelled)
    {
        ApiProblem? problem = null;
        var unconfirmed = false;
        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            if (attempt > 1)
            {
                var backoff = RetryDelay * (attempt - 1);
                var wait = problem?.RetryAfter is { } asked && asked > backoff ? asked : backoff;
                if (wait > MaxRetryDelay)
                {
                    break;
                }

                try
                {
                    await Task.Delay(wait, time, cancelled);
                }
                catch (OperationCanceledException) when (cancelled.IsCancellationRequested)
                {
                    break;
                }
            }

            try
            {
                return new(await client.BulkAsync(type, operation, chunk, action, CancellationToken.None), null, false, false);
            }
            catch (ApiProblemException failure) when (Retryable(failure.Problem))
            {
                problem = failure.Problem;
                unconfirmed |= failure.Problem.Status != (int)HttpStatusCode.TooManyRequests;
            }
            catch (ApiProblemException failure)
            {
                // A refusal after an attempt that went unanswered may still hide that attempt's commit.
                return new(null, failure.Problem, true, unconfirmed);
            }
            catch (Exception failure) when (failure is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                problem = null;
                unconfirmed = true;
            }
        }

        return new(null, problem, false, unconfirmed);
    }

    // A problem's detail or title goes before a question of its own, so one that does not end a sentence gets a full stop.
    private static string Sentence(string text)
    {
        text = text.TrimEnd();
        return text.Length == 0 || SentenceEnds.Contains(text[^1]) ? text : text + ".";
    }

    private static bool Retryable(ApiProblem problem) =>
        problem.Status is (int)HttpStatusCode.TooManyRequests or >= 500 || (problem.Status == (int)HttpStatusCode.Conflict && problem.Code == KeyInProgress);

    private static BulkItemResult Result(BulkOperation operation, BulkAnswerItem item, Guid[] chunk)
    {
        var id = item.Id ?? (item.Index >= 0 && item.Index < chunk.Length ? chunk[item.Index] : Guid.Empty);
        var status = item.Status switch
        {
            "succeeded" => operation switch
            {
                BulkOperation.Publish => BulkStatuses.Published,
                BulkOperation.Unpublish => BulkStatuses.Unpublished,
                _ => BulkStatuses.Deleted,
            },
            "failed" when item.Problem?.Code == EntryGone => BulkStatuses.Gone,
            "failed" when item.Problem?.Status == (int)HttpStatusCode.Forbidden => BulkStatuses.Refused,
            "failed" => BulkStatuses.Failed,
            "duplicate" => BulkStatuses.Duplicate,
            _ => BulkStatuses.NotRun,
        };
        return new BulkItemResult
        {
            Id = id,
            Status = status,
            Warnings = [.. item.Warnings.Select(warning => warning.Message)],
            Problem = status is BulkStatuses.Failed or BulkStatuses.Refused ? item.Problem ?? new ApiProblem() : null,
        };
    }
}
