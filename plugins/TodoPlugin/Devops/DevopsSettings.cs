using TodoPlugin.Core;

namespace TodoPlugin.Devops;

/// <summary>一次 Azure DevOps 请求需要的参数。</summary>
public sealed record DevopsSettings(
    string Org,
    string Project,
    string Pat,
    int Days,
    int MaxItems = 100)
{
    public static DevopsSettings From(TodoOptions options, int maxItems = 100) => new(
        string.IsNullOrWhiteSpace(options.DevopsOrg) ? TodoOptions.DefaultDevopsOrg : options.DevopsOrg.Trim(),
        string.IsNullOrWhiteSpace(options.DevopsProject) ? TodoOptions.DefaultDevopsProject : options.DevopsProject.Trim(),
        (options.DevopsPat ?? "").Trim(),
        Math.Clamp(options.DevopsDays, 1, 90),
        maxItems);

    public string BaseUrl => "https://dev.azure.com/" + Uri.EscapeDataString(Org);

    public string ProjectUrl => BaseUrl + "/" + Uri.EscapeDataString(Project);

    public string TicketUrl(int id) => ProjectUrl + "/_workitems/edit/" + id;

    public string SafeDescription => $"{Org}/{Project}（最近 {Days} 天）";
}
