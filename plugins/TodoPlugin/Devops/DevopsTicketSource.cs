using TodoPlugin.Core;
using TodoPlugin.Sources;

namespace TodoPlugin.Devops;

/// <summary>
/// Azure DevOps 数据源：拉取项目里「最近更新」的工作项作为票据。
/// 同时提供 <see cref="FetchTicketsAsync"/> 给工作区同步复用，避免重复请求。
/// </summary>
public sealed class DevopsTicketSource : ITodoSource
{
    private readonly IDevopsClient _client;

    public DevopsTicketSource() : this(new DevopsClient())
    {
    }

    public DevopsTicketSource(IDevopsClient client)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public string Id => "azure-devops";

    public string Name => "Azure DevOps";

    public async Task<DevopsFetchResult> FetchTicketsAsync(
        TodoSourceContext context,
        CancellationToken cancellationToken)
    {
        var settings = DevopsSettings.From(context.Options);
        var result = await _client.FetchRecentlyUpdatedAsync(settings, cancellationToken);

        if (!string.IsNullOrWhiteSpace(context.Options.MyEmail))
            result.MyEmail = context.Options.MyEmail.Trim();

        return result;
    }

    public async Task<TodoSourceResult> CollectAsync(TodoSourceContext context, CancellationToken cancellationToken)
    {
        var result = new TodoSourceResult();
        if (!context.Options.DevopsEnabled) return result;

        try
        {
            var fetch = await FetchTicketsAsync(context, cancellationToken);
            foreach (var ticket in fetch.Tickets)
                result.Drafts.Add(DevopsTicketDraftFactory.FromTicket(ticket));
            result.Note = fetch.Note;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            result.Unavailable = true;
            result.Note = ex.Message;
        }

        return result;
    }
}
