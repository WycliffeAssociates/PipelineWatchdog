using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Core;
using Microsoft.Extensions.Logging;
using Telemetry;

namespace Implementation;

public class GiteaRepoSource: IRepoSource
{
    private static readonly ActivitySource _activitySource = new(nameof(GiteaRepoSource));
    private readonly IHttpClientFactory _clientFactory;
    private readonly ILogger<GiteaRepoSource> _logger;
    private readonly WatchdogMetrics? _metrics;
    public GiteaRepoSource(IHttpClientFactory clientFactory, ILogger<GiteaRepoSource> logger, WatchdogMetrics? metrics = null)
    {
        _clientFactory = clientFactory;
        _logger = logger;
        _metrics = metrics;
    }
    public async Task<List<Repo>> GetAllRepos()
    {
        using var activity = _activitySource.StartActivity();
        var client = _clientFactory.CreateClient(nameof(GiteaRepoSource));
        // Gitea pages start at 1; page 0 is treated as page 1 and would fetch the first page twice
        var currentPage = 1;
        var perPage = 100;
        var output = new List<Repo>();
        while (true)
        {
            // Transient failures are retried with backoff by the resilience handler. If a page still fails we let
            // the exception propagate: returning a partial list would make reconcile send deletes for every repo
            // on the pages we didn't get.
            _metrics?.WacsRequestsSent(1);
            var tmp = await client.GetFromJsonAsync<RepoSearchResult>(
                $"repos/search?page={currentPage}&limit={perPage}");

            // A response without a data array isn't a valid search result (wrong URL, proxy page, API change).
            // Treat it as a failure, not as "no more repos", or we'd reconcile against an empty/partial list.
            if (tmp?.data is null)
            {
                throw new InvalidOperationException($"WACS repo search page {currentPage} returned no data array");
            }

            if (tmp.data.Count == 0)
            {
                break;
            }

            foreach (var repo in tmp.data)
            {
                output.Add(repo);
            }
            currentPage++;
        }
        return output;
    }
}

internal class RepoSearchResult
{
    public List<WACSRepo> data { get; set; }
}
public class WACSRepo
{
    public int id { get; set; }
    public string name { get; set; }
    [JsonPropertyName("default_branch")]
    public string DefaultBranch { get; set; }
    [JsonPropertyName("html_url")]
    public string HtmlUrl { get; set; }
    public WACSUser owner { get; set; }
    public string[]? topics { get; set; }

    public static implicit operator Repo(WACSRepo wacsRepo)
    {
        return new Repo()
        {
            RepoId = wacsRepo.id,
            RepoName = wacsRepo.name,
            User = wacsRepo.owner.username,
            DefaultBranch = wacsRepo.DefaultBranch,
            RepoHtmlUrl = wacsRepo.HtmlUrl,
            Topics = wacsRepo.topics,
        };
    }
}

public class WACSUser
{
    public string username { get; set; }
}