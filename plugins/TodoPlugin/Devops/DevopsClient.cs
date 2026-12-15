using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using TodoPlugin.Core;

namespace TodoPlugin.Devops;

public interface IDevopsClient
{
    Task<DevopsFetchResult> FetchRecentlyUpdatedAsync(
        DevopsSettings settings,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Azure DevOps REST 客户端：
/// WIQL 取「最近更新」的工作项 → 批量取字段 → 并发取评论区，映射成 <see cref="DevopsTicket"/>。
/// 只读，任何写操作都不在这里做。
/// </summary>
public sealed class DevopsClient : IDevopsClient
{
    private const string ApiVersion = "7.0";
    private const int CommentLimit = 20;
    private const int MaxCommentConcurrency = 6;

    private readonly HttpClient _http;
    private readonly Func<DevopsSettings, CancellationToken, Task<string>> _authHeader;

    public DevopsClient(
        HttpClient? http = null,
        Func<DevopsSettings, CancellationToken, Task<string>>? authHeader = null)
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(40) };
        _authHeader = authHeader ?? DevopsAuth.GetAuthorizationHeaderAsync;
    }

    public async Task<DevopsFetchResult> FetchRecentlyUpdatedAsync(
        DevopsSettings settings,
        CancellationToken cancellationToken = default)
    {
        var result = new DevopsFetchResult();
        var auth = await _authHeader(settings, cancellationToken);

        var since = DateTimeOffset.UtcNow.AddDays(-settings.Days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var wiql = "SELECT [System.Id] FROM WorkItems WHERE [System.TeamProject] = @project "
                   + "AND [System.ChangedDate] >= '" + since + "T00:00:00Z' "
                   + "ORDER BY [System.ChangedDate] DESC";

        var query = await RequestAsync(
            settings,
            auth,
            HttpMethod.Post,
            settings.ProjectUrl + "/_apis/wit/wiql?api-version=" + ApiVersion + "&$top=" + Math.Max(1, settings.MaxItems),
            new { query = wiql },
            cancellationToken);

        var ids = new List<int>();
        if (query.RootElement.TryGetProperty("workItems", out var workItems) && workItems.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in workItems.EnumerateArray())
            {
                if (item.TryGetProperty("id", out var idElement) && idElement.TryGetInt32(out var id))
                    ids.Add(id);
                if (ids.Count >= settings.MaxItems) break;
            }
        }

        if (ids.Count == 0)
        {
            result.Note = "Azure DevOps 最近 " + settings.Days + " 天没有更新的工作项";
            return result;
        }

        var tickets = new List<DevopsTicket>();
        for (var offset = 0; offset < ids.Count; offset += 200)
        {
            var chunk = ids.Skip(offset).Take(200).ToList();
            var detail = await RequestAsync(
                settings,
                auth,
                HttpMethod.Get,
                settings.ProjectUrl + "/_apis/wit/workitems?ids=" + string.Join(",", chunk)
                + "&$expand=relations&api-version=" + ApiVersion,
                null,
                cancellationToken);

            if (!detail.RootElement.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var element in value.EnumerateArray())
            {
                var ticket = ParseWorkItem(element, settings);
                if (ticket is not null) tickets.Add(ticket);
            }
        }

        // 按请求顺序（ChangedDate 倒序）排列；批量接口不保证顺序
        var order = ids.Select((id, index) => (id, index)).ToDictionary(pair => pair.id, pair => pair.index);
        tickets.Sort((a, b) =>
        {
            var hasA = order.TryGetValue(a.Id, out var indexA);
            var hasB = order.TryGetValue(b.Id, out var indexB);
            if (hasA && hasB) return indexA.CompareTo(indexB);
            return 0;
        });

        await AttachCommentsAsync(settings, auth, tickets, cancellationToken);

        result.Tickets.AddRange(tickets);
        result.Note = "Azure DevOps：" + tickets.Count + " 条工作项（最近 " + settings.Days + " 天更新）";
        return result;
    }

    private async Task AttachCommentsAsync(
        DevopsSettings settings,
        string auth,
        List<DevopsTicket> tickets,
        CancellationToken cancellationToken)
    {
        if (tickets.Count == 0) return;

        using var gate = new SemaphoreSlim(MaxCommentConcurrency);
        var tasks = tickets.Select(async ticket =>
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                // 评论获取失败不影响主流程
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                var comments = await FetchCommentsAsync(settings, auth, ticket.Id, timeout.Token);
                if (comments.Count > 0) ticket.Comments = comments;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // ignore
            }
            finally
            {
                gate.Release();
            }
        });

        await Task.WhenAll(tasks);
    }

    private async Task<List<DevopsComment>> FetchCommentsAsync(
        DevopsSettings settings,
        string auth,
        int workItemId,
        CancellationToken cancellationToken)
    {
        var list = new List<DevopsComment>();
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            settings.ProjectUrl + "/_apis/wit/workItems/" + workItemId + "/comments?api-version=7.0-preview.3&$top=" + CommentLimit);
        request.Headers.TryAddWithoutValidation("Authorization", auth);
        request.Headers.TryAddWithoutValidation("Accept", "application/json");

        using var response = await _http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode) return list;

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        try
        {
            using var document = JsonDocument.Parse(body);
            if (!document.RootElement.TryGetProperty("comments", out var comments) || comments.ValueKind != JsonValueKind.Array)
                return list;

            foreach (var element in comments.EnumerateArray())
            {
                var text = HtmlText.Clean(GetString(element, "text"));
                if (text.Length == 0) continue;

                var author = "";
                if (element.TryGetProperty("createdBy", out var createdBy) && createdBy.ValueKind == JsonValueKind.Object)
                    author = FirstNonEmpty(GetString(createdBy, "displayName"), GetString(createdBy, "uniqueName"));

                list.Add(new DevopsComment
                {
                    Author = author,
                    Date = ParseDate(GetString(element, "createdDate")),
                    Text = text,
                });
            }
        }
        catch (JsonException)
        {
            // ignore malformed comment payload
        }

        return list;
    }

    private async Task<JsonDocument> RequestAsync(
        DevopsSettings settings,
        string auth,
        HttpMethod method,
        string url,
        object? body,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.TryAddWithoutValidation("Authorization", auth);
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        if (body is not null)
        {
            var json = JsonSerializer.Serialize(body);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new DevopsException("无法连接 Azure DevOps：" + ex.Message, ex);
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            var status = (int)response.StatusCode;

            if (status is 301 or 302 or 303 or 307 or 308 or 203)
            {
                throw new DevopsException(
                    "Azure DevOps 要求重新登录（HTTP " + status + "）：请执行 az login，或检查 PAT / 组织与项目名是否正确。",
                    status);
            }

            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                throw new DevopsException(
                    "Azure DevOps 鉴权失败（HTTP " + status + "）：请执行 az login，或确认 PAT 具有 Work Items (Read) 权限。",
                    status);
            }

            if (!response.IsSuccessStatusCode)
            {
                var message = string.IsNullOrWhiteSpace(text) ? response.ReasonPhrase ?? "" : text;
                if (message.Length > 240) message = message[..240] + "…";
                throw new DevopsException("Azure DevOps API 返回 HTTP " + status + "：" + message, status);
            }

            var contentType = response.Content.Headers.ContentType?.MediaType ?? "";
            if (!contentType.Contains("json", StringComparison.OrdinalIgnoreCase))
            {
                throw new DevopsException("Azure DevOps 返回了非 JSON 响应（HTTP " + status + "），请检查组织名和项目名。", status);
            }

            try
            {
                return JsonDocument.Parse(text);
            }
            catch (JsonException ex)
            {
                throw new DevopsException("Azure DevOps 返回内容无法解析：" + ex.Message, ex);
            }
        }
    }

    private static DevopsTicket? ParseWorkItem(JsonElement element, DevopsSettings settings)
    {
        if (!element.TryGetProperty("fields", out var fields) || fields.ValueKind != JsonValueKind.Object)
            return null;

        if (!TryGetInt(fields, "System.Id", out var id))
        {
            if (!element.TryGetProperty("id", out var idElement) || !idElement.TryGetInt32(out id)) return null;
        }

        var ticket = new DevopsTicket
        {
            Id = id,
            Org = settings.Org,
            Project = settings.Project,
            Title = GetString(fields, "System.Title").Trim(),
            WorkItemType = GetString(fields, "System.WorkItemType").Trim(),
            State = GetString(fields, "System.State").Trim(),
            Reason = GetString(fields, "System.Reason").Trim(),
            AssignedTo = GetIdentityName(fields, "System.AssignedTo"),
            AssignedEmail = GetIdentityEmail(fields, "System.AssignedTo"),
            CreatedBy = GetIdentityName(fields, "System.CreatedBy"),
            ChangedBy = GetIdentityName(fields, "System.ChangedBy"),
            Priority = TryGetInt(fields, "Microsoft.VSTS.Common.Priority", out var priority) ? priority : null,
            Severity = GetString(fields, "Microsoft.VSTS.Common.Severity").Trim(),
            AreaPath = GetString(fields, "System.AreaPath").Trim(),
            IterationPath = GetString(fields, "System.IterationPath").Trim(),
            CreatedAt = ParseDate(GetString(fields, "System.CreatedDate")),
            ChangedAt = ParseDate(GetString(fields, "System.ChangedDate")),
            DueAt = ParseDate(FirstNonEmpty(
                GetString(fields, "Microsoft.VSTS.Scheduling.DueDate"),
                GetString(fields, "Microsoft.VSTS.Scheduling.TargetDate"))),
            ResolvedAt = ParseDate(GetString(fields, "Microsoft.VSTS.Common.ResolvedDate")),
            Description = HtmlText.Clean(GetString(fields, "System.Description")),
            ReproSteps = HtmlText.Clean(GetString(fields, "Microsoft.VSTS.TCM.ReproSteps")),
            AcceptanceCriteria = HtmlText.Clean(GetString(fields, "Microsoft.VSTS.Common.AcceptanceCriteria")),
            History = HtmlText.Clean(GetString(fields, "System.History")),
            Url = settings.TicketUrl(id),
        };

        var tags = GetString(fields, "System.Tags");
        if (tags.Length > 0)
        {
            ticket.Tags = tags
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(12)
                .ToList();
        }

        if (ticket.Title.Length == 0) ticket.Title = "(无标题)";
        return ticket;
    }

    // ── JSON helpers ──

    private static string GetString(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object) return "";
        if (!obj.TryGetProperty(name, out var value)) return "";
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? "",
            JsonValueKind.Number => value.ToString(),
            _ => "",
        };
    }

    private static bool TryGetInt(JsonElement obj, string name, out int value)
    {
        value = 0;
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var element)) return false;
        if (element.ValueKind == JsonValueKind.Number) return element.TryGetInt32(out value);
        return element.ValueKind == JsonValueKind.String && int.TryParse(element.GetString(), out value);
    }

    private static string GetIdentityName(JsonElement fields, string property)
    {
        if (!fields.TryGetProperty(property, out var identity)) return "";
        if (identity.ValueKind == JsonValueKind.String) return identity.GetString() ?? "";
        if (identity.ValueKind == JsonValueKind.Object)
            return FirstNonEmpty(GetString(identity, "displayName"), GetString(identity, "uniqueName"));
        return "";
    }

    private static string GetIdentityEmail(JsonElement fields, string property)
    {
        if (!fields.TryGetProperty(property, out var identity) || identity.ValueKind != JsonValueKind.Object) return "";
        return GetString(identity, "uniqueName");
    }

    private static DateTimeOffset? ParseDate(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var value)
            ? value
            : null;
    }

    private static string FirstNonEmpty(params string[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? "";
}
